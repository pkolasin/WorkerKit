using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Ipc;

/// <summary>
/// Local IPC client connecting to <see cref="IpcServer"/> for live worker status and runtime control actions.
/// </summary>
public sealed class IpcClient
{
    private readonly IInstanceContext _instance;
    private readonly IOptionsMonitor<IpcOptions> _options;

    /// <summary>Creates an IPC client targeting <paramref name="instance"/>.</summary>
    public IpcClient(IInstanceContext instance, IOptionsMonitor<IpcOptions> options)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(options);
        _instance = instance;
        _options = options;
    }

    /// <summary>Attempts to read a live <see cref="WorkerStatusDocument"/> over IPC. Returns <see langword="null"/> when IPC is disabled or unreachable.</summary>
    /// <param name="cancellationToken">Token the caller can use to cancel the request.</param>
    /// <returns>The live status document, or <see langword="null"/> if unavailable.</returns>
    public async Task<WorkerStatusDocument?> TryGetStatusAsync(CancellationToken cancellationToken = default)
    {
        var response = await TrySendAsync(
            new IpcRequest(IpcFraming.ProtocolVersion, Guid.NewGuid().ToString("N"), "status"),
            cancellationToken).ConfigureAwait(false);
        return response is { Ok: true, Status: not null } ? response.Status : null;
    }

    /// <summary>Sends a runtime control command over IPC. Returns <see cref="WorkerControlOutcome.Unavailable"/> when the service cannot be reached.</summary>
    /// <param name="workerName">Target worker name.</param>
    /// <param name="action">Control action to issue.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the request.</param>
    /// <returns>The control result returned by the host, or an <see cref="WorkerControlOutcome.Unavailable"/> result.</returns>
    public async Task<WorkerControlResult> ControlAsync(
        string workerName,
        WorkerControlAction action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        if (!_options.CurrentValue.Enabled)
        {
            return new WorkerControlResult(
                workerName,
                action,
                WorkerControlOutcome.Unavailable,
                WorkerState.Stopped,
                "Local IPC is disabled (Ipc:Enabled = false).");
        }

        var response = await TrySendAsync(
            new IpcRequest(
                IpcFraming.ProtocolVersion,
                Guid.NewGuid().ToString("N"),
                "control",
                workerName.Trim(),
                action.ToString()),
            cancellationToken).ConfigureAwait(false);

        if (response is null)
        {
            return new WorkerControlResult(
                workerName,
                action,
                WorkerControlOutcome.Unavailable,
                WorkerState.Stopped,
                "Service is not reachable over local IPC.");
        }

        if (response.Control is { } control)
        {
            return control;
        }

        return new WorkerControlResult(
            workerName,
            action,
            WorkerControlOutcome.Unavailable,
            WorkerState.Stopped,
            response.Error ?? "IPC server returned an unexpected response.");
    }

    internal async Task<IpcResponse?> TrySendAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        var opts = _options.CurrentValue;
        if (!opts.Enabled)
        {
            return null;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return await SendOverNamedPipeAsync(request, opts, cancellationToken).ConfigureAwait(false);
            }

            return await SendOverUnixSocketAsync(request, opts, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<IpcResponse?> SendOverNamedPipeAsync(
        IpcRequest request,
        IpcOptions opts,
        CancellationToken cancellationToken)
    {
        var pipeName = IpcEndpoint.GetWindowsPipeName(_instance);
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(opts.ConnectTimeout);
        await client.ConnectAsync(connectCts.Token).ConfigureAwait(false);

        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        reqCts.CancelAfter(opts.RequestTimeout);
        var json = JsonSerializer.Serialize(request, IpcJsonContext.Default.IpcRequest);
        await IpcFraming.WriteLineAsync(client, json, reqCts.Token).ConfigureAwait(false);
        var line = await IpcFraming.ReadLineBoundedAsync(client, reqCts.Token).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(line)
            ? null
            : JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcResponse);
    }

    private async Task<IpcResponse?> SendOverUnixSocketAsync(
        IpcRequest request,
        IpcOptions opts,
        CancellationToken cancellationToken)
    {
        var socketPath = IpcEndpoint.GetUnixSocketPath(_instance);
        if (!File.Exists(socketPath))
        {
            return null;
        }

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(opts.ConnectTimeout);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), connectCts.Token).ConfigureAwait(false);

        await using var stream = new NetworkStream(socket, ownsSocket: false);
        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        reqCts.CancelAfter(opts.RequestTimeout);
        var json = JsonSerializer.Serialize(request, IpcJsonContext.Default.IpcRequest);
        await IpcFraming.WriteLineAsync(stream, json, reqCts.Token).ConfigureAwait(false);
        var line = await IpcFraming.ReadLineBoundedAsync(stream, reqCts.Token).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(line)
            ? null
            : JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcResponse);
    }
}

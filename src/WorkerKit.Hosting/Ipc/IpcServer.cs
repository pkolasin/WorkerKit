using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Security;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Ipc;

/// <summary>
/// Local IPC server accepting NDJSON status and runtime worker control requests over a Named Pipe (Windows)
/// or Unix domain socket (<c>&lt;instance&gt;/control.sock</c> on Linux/macOS).
/// Startup failures are logged as warnings and never crash the host.
/// </summary>
public sealed class IpcServer : BackgroundService
{
    private const int MaxConcurrentConnections = 16;

    private readonly IInstanceContext _instance;
    private readonly IOptionsMonitor<IpcOptions> _options;
    private readonly IOptionsMonitor<HealthOptions> _healthOptions;
    private readonly IWorkerStatusRegistry _statusRegistry;
    private readonly IWorkerController _controller;
    private readonly IRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly WorkerAppIdentity _identity;
    private readonly ILogger<IpcServer> _logger;
    private readonly SemaphoreSlim _connectionLimit = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private string? _boundSocketPath;

    /// <summary>Creates a new local IPC server.</summary>
    public IpcServer(
        IInstanceContext instance,
        IOptionsMonitor<IpcOptions> options,
        IOptionsMonitor<HealthOptions> healthOptions,
        IWorkerStatusRegistry statusRegistry,
        IWorkerController controller,
        IRedactor redactor,
        TimeProvider time,
        WorkerAppIdentity identity,
        ILogger<IpcServer> logger)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(healthOptions);
        ArgumentNullException.ThrowIfNull(statusRegistry);
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(redactor);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(logger);

        _instance = instance;
        _options = options;
        _healthOptions = healthOptions;
        _statusRegistry = statusRegistry;
        _controller = controller;
        _redactor = redactor;
        _time = time;
        _identity = identity;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.CurrentValue.Enabled)
        {
            _logger.LogDebug("Local IPC server is disabled (Ipc:Enabled = false)");
            return;
        }

        await Task.Yield();
        if (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                await RunWindowsNamedPipeAsync(stoppingToken).ConfigureAwait(false);
            }
            else
            {
                await RunUnixDomainSocketAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (ObjectDisposedException) when (stoppingToken.IsCancellationRequested)
        {
            // Host disposed during failed or rapid shutdown.
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Local IPC server stopped due to an error; host continues without IPC");
        }
        finally
        {
            CleanupUnixSocket();
        }
    }

    private async Task RunWindowsNamedPipeAsync(CancellationToken stoppingToken)
    {
        var pipeName = IpcEndpoint.GetWindowsPipeName(_instance);
        _logger.LogInformation("Local IPC server listening on named pipe {PipeName}", pipeName);

        while (!stoppingToken.IsCancellationRequested)
        {
            await _connectionLimit.WaitAsync(stoppingToken).ConfigureAwait(false);
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                var connected = pipe;
                pipe = null;
                _ = HandlePipeConnectionAsync(connected, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                pipe?.Dispose();
                _connectionLimit.Release();
                return;
            }
            catch (Exception exception)
            {
                pipe?.Dispose();
                _connectionLimit.Release();
                _logger.LogWarning(exception, "Local IPC named pipe accept failed");
                await Task.Delay(TimeSpan.FromMilliseconds(200), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task HandlePipeConnectionAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                await HandleStreamAsync(pipe, stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _connectionLimit.Release();
        }
    }

    private async Task RunUnixDomainSocketAsync(CancellationToken stoppingToken)
    {
        var socketPath = IpcEndpoint.GetUnixSocketPath(_instance);
        if (Encoding.UTF8.GetByteCount(socketPath) > IpcEndpoint.MaxUnixSocketPathBytes)
        {
            _logger.LogWarning(
                "Local IPC disabled: Unix domain socket path '{SocketPath}' exceeds {MaxBytes} bytes",
                socketPath,
                IpcEndpoint.MaxUnixSocketPathBytes);
            return;
        }

        var directory = Path.GetDirectoryName(socketPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(socketPath))
        {
            if (await IsUnixSocketAliveAsync(socketPath, stoppingToken).ConfigureAwait(false))
            {
                _logger.LogWarning("Local IPC disabled: another process is already listening on '{SocketPath}'", socketPath);
                return;
            }

            try
            {
                File.Delete(socketPath);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Local IPC disabled: failed to remove stale socket '{SocketPath}'", socketPath);
                return;
            }
        }

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        _boundSocketPath = socketPath;

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to restrict permissions on IPC socket '{SocketPath}'", socketPath);
            }
        }

        listener.Listen(MaxConcurrentConnections);
        _logger.LogInformation("Local IPC server listening on Unix domain socket {SocketPath}", socketPath);

        while (!stoppingToken.IsCancellationRequested)
        {
            await _connectionLimit.WaitAsync(stoppingToken).ConfigureAwait(false);
            Socket? client = null;
            try
            {
                client = await listener.AcceptAsync(stoppingToken).ConfigureAwait(false);
                var accepted = client;
                client = null;
                _ = HandleUnixConnectionAsync(accepted, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                client?.Dispose();
                _connectionLimit.Release();
                return;
            }
            catch (Exception exception)
            {
                client?.Dispose();
                _connectionLimit.Release();
                _logger.LogWarning(exception, "Local IPC socket accept failed");
            }
        }
    }

    private async Task HandleUnixConnectionAsync(Socket client, CancellationToken stoppingToken)
    {
        try
        {
            using (client)
            await using (var stream = new NetworkStream(client, ownsSocket: false))
            {
                await HandleStreamAsync(stream, stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _connectionLimit.Release();
        }
    }

    private async Task HandleStreamAsync(Stream stream, CancellationToken stoppingToken)
    {
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        requestCts.CancelAfter(_options.CurrentValue.RequestTimeout);
        var ct = requestCts.Token;

        IpcResponse response;
        try
        {
            var line = await IpcFraming.ReadLineBoundedAsync(stream, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            var request = JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcRequest);
            if (request is null || request.V != IpcFraming.ProtocolVersion || string.IsNullOrWhiteSpace(request.Op))
            {
                response = new IpcResponse(
                    IpcFraming.ProtocolVersion,
                    request?.Id ?? string.Empty,
                    Ok: false,
                    Error: "Invalid IPC request.");
            }
            else
            {
                response = await DispatchAsync(request, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            var msg = _redactor.Redact(exception.Message);
            response = new IpcResponse(IpcFraming.ProtocolVersion, string.Empty, Ok: false, Error: msg);
        }

        try
        {
            var json = JsonSerializer.Serialize(response, IpcJsonContext.Default.IpcResponse);
            await IpcFraming.WriteLineAsync(stream, json, ct).ConfigureAwait(false);
        }
        catch
        {
            // Client disconnected before reading response.
        }
    }

    private async Task<IpcResponse> DispatchAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        if (request.Op.Equals("status", StringComparison.OrdinalIgnoreCase)
            || request.Op.Equals("health", StringComparison.OrdinalIgnoreCase))
        {
            var doc = WorkerStatusFile.Create(
                _statusRegistry.Snapshot(),
                _instance.InstanceName,
                _identity.Version,
                _time.GetUtcNow(),
                _healthOptions.CurrentValue.PublisherPeriodSeconds,
                _redactor);
            return new IpcResponse(IpcFraming.ProtocolVersion, request.Id, Ok: true, Status: doc);
        }

        if (request.Op.Equals("control", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(request.Worker)
                || string.IsNullOrWhiteSpace(request.Action)
                || !Enum.TryParse<WorkerControlAction>(request.Action, ignoreCase: true, out var action))
            {
                return new IpcResponse(
                    IpcFraming.ProtocolVersion,
                    request.Id,
                    Ok: false,
                    Error: "Control request requires a valid 'worker' and 'action'.");
            }

            var result = action switch
            {
                WorkerControlAction.Restart => await _controller.RestartAsync(request.Worker, cancellationToken).ConfigureAwait(false),
                WorkerControlAction.Pause => await _controller.PauseAsync(request.Worker, cancellationToken).ConfigureAwait(false),
                WorkerControlAction.Resume => await _controller.ResumeAsync(request.Worker, cancellationToken).ConfigureAwait(false),
                WorkerControlAction.Stop => await _controller.StopAsync(request.Worker, cancellationToken).ConfigureAwait(false),
                WorkerControlAction.Start => await _controller.StartAsync(request.Worker, cancellationToken).ConfigureAwait(false),
                _ => new WorkerControlResult(request.Worker, action, WorkerControlOutcome.NotSupported, WorkerState.Stopped, "Unsupported action."),
            };

            if (!string.IsNullOrWhiteSpace(result.Reason))
            {
                result = result with { Reason = _redactor.Redact(result.Reason) };
            }

            return new IpcResponse(IpcFraming.ProtocolVersion, request.Id, Ok: true, Control: result);
        }

        return new IpcResponse(
            IpcFraming.ProtocolVersion,
            request.Id,
            Ok: false,
            Error: $"Unknown IPC operation '{request.Op}'.");
    }

    private static async Task<bool> IsUnixSocketAliveAsync(string socketPath, CancellationToken cancellationToken)
    {
        try
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromMilliseconds(200));
            await probe.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void CleanupUnixSocket()
    {
        var path = Interlocked.Exchange(ref _boundSocketPath, null);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors during shutdown.
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        CleanupUnixSocket();
        _connectionLimit.Dispose();
        base.Dispose();
    }
}

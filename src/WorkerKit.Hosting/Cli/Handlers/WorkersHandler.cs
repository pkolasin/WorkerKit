using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;
using WorkerKit.Hosting.Ipc;

namespace WorkerKit.Hosting.Cli.Handlers;

/// <summary>Reads worker status via <see cref="IWorkerStatusReader"/> and issues runtime control commands via <see cref="IpcClient"/>.</summary>
public sealed class WorkersHandler
{
    private readonly ICommandOutput _output;
    private readonly IWorkerStatusReader _reader;
    private readonly IpcClient? _ipcClient;

    /// <summary>Stores the command output and worker status reader.</summary>
    public WorkersHandler(ICommandOutput output, IWorkerStatusReader reader)
        : this(output, reader, ipcClient: null)
    {
    }

    /// <summary>Stores the command output, worker status reader, and optional local IPC client.</summary>
    public WorkersHandler(ICommandOutput output, IWorkerStatusReader reader, IpcClient? ipcClient)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(reader);
        _output = output;
        _reader = reader;
        _ipcClient = ipcClient;
    }

    /// <summary>
    /// Reads worker status and writes the formatted output or JSON payload.
    /// Exit codes match <see cref="HealthExitCodes"/>: 0 when Healthy or Degraded, 1 when Unhealthy,
    /// 2 when missing, 3 when stale, and 4 when unreadable.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read operation.</param>
    /// <returns>A <see cref="HealthExitCodes"/> value.</returns>
    public async Task<int> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var evaluation = await _reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (evaluation.ExitCode == HealthExitCodes.Ok && evaluation.Document is { } document)
        {
            _output.WriteResult(
                document,
                CommandJsonContext.Default.WorkerStatusDocument,
                WorkerStatusFile.Format);
            return HealthExitCodes.Ok;
        }

        _output.WriteError(evaluation.Message);
        if (evaluation.Document is { } failed)
        {
            _output.WriteError(WorkerStatusFile.Format(failed));
        }

        return evaluation.ExitCode;
    }

    /// <summary>
    /// Issues a runtime control command over local IPC and writes the formatted or JSON result.
    /// Exit 0 for Applied/Accepted, 2 when unreachable over IPC, 1 for all other failures.
    /// </summary>
    /// <param name="workerName">Target worker name.</param>
    /// <param name="action">Control action to execute.</param>
    /// <param name="cancellationToken">Cancels the IPC request.</param>
    /// <returns>Process exit code.</returns>
    public async Task<int> ExecuteControlAsync(
        string workerName,
        WorkerControlAction action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);

        WorkerControlResult result;
        if (_ipcClient is null)
        {
            result = new WorkerControlResult(
                workerName,
                action,
                WorkerControlOutcome.Unavailable,
                WorkerState.Stopped,
                "Local IPC client is not available.");
        }
        else
        {
            result = await _ipcClient.ControlAsync(workerName, action, cancellationToken).ConfigureAwait(false);
        }

        _output.WriteResult(
            result,
            CommandJsonContext.Default.WorkerControlResult,
            FormatControlResult);

        if (result.Succeeded)
        {
            return ExitCodes.Success;
        }

        return result.Outcome == WorkerControlOutcome.Unavailable
            ? HealthExitCodes.Missing
            : ExitCodes.Error;
    }

    private static string FormatControlResult(WorkerControlResult result)
    {
        var baseLine = $"{result.WorkerName}: {result.Action} -> {result.Outcome} (state: {result.State})";
        return string.IsNullOrWhiteSpace(result.Reason) ? baseLine : $"{baseLine} — {result.Reason}";
    }
}

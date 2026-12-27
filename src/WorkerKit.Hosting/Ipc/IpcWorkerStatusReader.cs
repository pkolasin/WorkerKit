using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Ipc;

/// <summary>
/// <see cref="IWorkerStatusReader"/> that queries live worker status over local IPC first
/// and falls back to <see cref="FileWorkerStatusReader"/> (<c>workers.json</c>) when the service is stopped or IPC is unavailable.
/// </summary>
public sealed class IpcWorkerStatusReader : IWorkerStatusReader
{
    private readonly IpcClient _ipcClient;
    private readonly FileWorkerStatusReader _fileFallback;

    /// <summary>Creates a new IPC-first worker status reader with file fallback.</summary>
    public IpcWorkerStatusReader(IpcClient ipcClient, FileWorkerStatusReader fileFallback)
    {
        ArgumentNullException.ThrowIfNull(ipcClient);
        ArgumentNullException.ThrowIfNull(fileFallback);
        _ipcClient = ipcClient;
        _fileFallback = fileFallback;
    }

    /// <inheritdoc />
    public async Task<WorkerStatusReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        var live = await _ipcClient.TryGetStatusAsync(cancellationToken).ConfigureAwait(false);
        if (live is not null)
        {
            var isUnhealthy = string.Equals(live.Status, "Unhealthy", StringComparison.OrdinalIgnoreCase);
            return new WorkerStatusReadResult(
                WorkerStatusReadKind.Fresh,
                live,
                TimeSpan.Zero,
                TimeSpan.Zero,
                isUnhealthy ? "One or more workers are faulted." : string.Empty,
                isUnhealthy ? HealthExitCodes.Unhealthy : HealthExitCodes.Ok);
        }

        return await _fileFallback.ReadAsync(cancellationToken).ConfigureAwait(false);
    }
}

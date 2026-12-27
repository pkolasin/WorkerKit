using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Default <see cref="IWorkerStatusReader"/> implementation that reads <c>workers.json</c> from the instance directory.
/// </summary>
public sealed class FileWorkerStatusReader : IWorkerStatusReader
{
    private readonly IInstanceContext _instance;
    private readonly IOptionsMonitor<HealthOptions> _options;
    private readonly TimeProvider _time;

    /// <summary>Stores the instance directory, health options, and clock.</summary>
    public FileWorkerStatusReader(
        IInstanceContext instance,
        IOptionsMonitor<HealthOptions> options,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _instance = instance;
        _options = options;
        _time = time;
    }

    /// <inheritdoc />
    public Task<WorkerStatusReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = WorkerStatusFile.Evaluate(
            WorkerStatusFile.GetPath(_instance),
            _options.CurrentValue,
            _time.GetUtcNow());
        return Task.FromResult(result);
    }
}

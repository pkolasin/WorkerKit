using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Security;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Writes <c>workers.json</c> atomically into the instance directory on each health publish cadence.
/// A failed write is logged and does not throw.
/// </summary>
public sealed class FileWorkerStatusPublisher : IHealthCheckPublisher
{
    private readonly IWorkerStatusRegistry _registry;
    private readonly IInstanceContext _instance;
    private readonly IOptionsMonitor<HealthOptions> _options;
    private readonly IRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly WorkerAppIdentity _identity;
    private readonly ILogger<FileWorkerStatusPublisher> _logger;

    /// <summary>Stores the services used to publish <c>workers.json</c>.</summary>
    public FileWorkerStatusPublisher(
        IWorkerStatusRegistry registry,
        IInstanceContext instance,
        IOptionsMonitor<HealthOptions> options,
        IRedactor redactor,
        TimeProvider time,
        WorkerAppIdentity identity,
        ILogger<FileWorkerStatusPublisher> logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(redactor);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(logger);

        _registry = registry;
        _instance = instance;
        _options = options;
        _redactor = redactor;
        _time = time;
        _identity = identity;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task PublishAsync(HealthReport report, CancellationToken cancellationToken)
    {
        _ = report;
        var path = WorkerStatusFile.GetPath(_instance);
        try
        {
            var document = WorkerStatusFile.Create(
                _registry.Snapshot(),
                _instance.InstanceName,
                _identity.Version,
                _time.GetUtcNow(),
                _options.CurrentValue.PublisherPeriodSeconds,
                _redactor);
            await WorkerStatusFile.WriteAsync(path, document, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Failed to write workers.json to {WorkersFile}", path);
        }
    }
}

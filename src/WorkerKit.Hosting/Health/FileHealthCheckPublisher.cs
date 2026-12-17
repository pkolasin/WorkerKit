using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Identity;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Writes <c>health.json</c> into the instance directory on each health publish.
/// A failed write is logged and does not throw. The optional HTTP listener is unchanged.
/// </summary>
public sealed class FileHealthCheckPublisher : IHealthCheckPublisher
{
    private readonly IInstanceContext _instance;
    private readonly IOptionsMonitor<HealthOptions> _options;
    private readonly IRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly WorkerAppIdentity _identity;
    private readonly ILogger<FileHealthCheckPublisher> _logger;

    /// <summary>Stores the services the publisher uses.</summary>
    /// <param name="instance">Instance directory that receives <c>health.json</c>.</param>
    /// <param name="options">Publisher period written into the file.</param>
    /// <param name="redactor">Removes secret values from check descriptions.</param>
    /// <param name="time">Clock used for <see cref="HealthReportFileDocument.Timestamp"/>.</param>
    /// <param name="identity">Application version written into the file.</param>
    /// <param name="logger">Receives a warning when the file cannot be written.</param>
    public FileHealthCheckPublisher(
        IInstanceContext instance,
        IOptionsMonitor<HealthOptions> options,
        IRedactor redactor,
        TimeProvider time,
        WorkerAppIdentity identity,
        ILogger<FileHealthCheckPublisher> logger)
    {
        _instance = instance;
        _options = options;
        _redactor = redactor;
        _time = time;
        _identity = identity;
        _logger = logger;
    }

    /// <summary>
    /// Writes the report to <c>health.json</c>. Descriptions are redacted. Exception details and check data are omitted.
    /// </summary>
    /// <param name="report">Report published by the health check service.</param>
    /// <param name="cancellationToken">Cancels the write. The previous file stays in place when the write is cancelled.</param>
    /// <returns>A task that completes when the file has been replaced or the failure has been logged.</returns>
    public async Task PublishAsync(HealthReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var path = HealthReportFile.GetPath(_instance);
        try
        {
            var document = HealthReportFile.Create(
                report,
                _instance.InstanceName,
                _identity.Version,
                _time.GetUtcNow(),
                _options.CurrentValue.PublisherPeriodSeconds,
                _redactor);
            await HealthReportFile.WriteAsync(path, document, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Failed to write health.json to {HealthFile}", path);
        }
    }
}

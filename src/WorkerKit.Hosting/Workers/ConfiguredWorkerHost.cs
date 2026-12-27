using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Pipeline;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// Hosted service that instantiates, starts, and gracefully stops all configured <see cref="ContinuousWorker"/> instances
/// bound from <see cref="ConfiguredWorkersOptions"/> using <see cref="WorkerTypeRegistry"/>.
/// </summary>
public sealed class ConfiguredWorkerHost : IHostedService, IAsyncDisposable, IDisposable
{
    private readonly IOptions<ConfiguredWorkersOptions> _options;
    private readonly WorkerTypeRegistry _registry;
    private readonly IConfiguration _configuration;
    private readonly IServiceProvider _services;
    private readonly IWorkerStatusReporter _status;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ConfiguredWorkerHost> _logger;
    private readonly List<ContinuousWorker> _workers = [];

    /// <summary>Creates the host for configured worker instances.</summary>
    public ConfiguredWorkerHost(
        IOptions<ConfiguredWorkersOptions> options,
        WorkerTypeRegistry registry,
        IConfiguration configuration,
        IServiceProvider services,
        IWorkerStatusReporter status,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _options = options;
        _registry = registry;
        _configuration = configuration;
        _services = services;
        _status = status;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ConfiguredWorkerHost>();
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var opts = _options.Value;
        var sectionPath = string.IsNullOrWhiteSpace(opts.BoundSectionPath)
            ? ConfiguredWorkersOptions.SectionName
            : opts.BoundSectionPath;

        var ordered = opts.Instances.Values
            .OrderBy(static i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var instance in ordered)
        {
            if (!_registry.TryGet(instance.Type, out var factory))
            {
                _logger.LogError(
                    "Configured worker {Worker} references unregistered type {Type}",
                    instance.Name,
                    instance.Type);
                _status.Register(instance.Name, WorkerKind.Continuous, instance.Type);
                _status.SetState(instance.Name, WorkerState.Faulted, $"Unregistered worker type '{instance.Type}'");
                continue;
            }

            try
            {
                var section = _configuration.GetSection($"{sectionPath}:{instance.Name}");
                var context = new ConfiguredWorkerContext(
                    instance.Name,
                    instance.Type,
                    section,
                    _services,
                    _loggerFactory);

                var worker = factory.Create(context);
                worker.ApplyConfiguredOptions(
                    instance.Type,
                    instance.Enabled,
                    instance.HasRestart ? instance.Restart.Clone() : null,
                    instance.HasWatchdog && instance.Watchdog.InactivityTimeout is not null
                        ? instance.Watchdog.Clone()
                        : null);

                _workers.Add(worker);
                await worker.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(
                    exception,
                    "Failed to create or start configured worker {Worker} of type {Type}",
                    instance.Name,
                    instance.Type);
                _status.Register(instance.Name, WorkerKind.Continuous, instance.Type);
                _status.ReportFailure(instance.Name, exception);
                _status.SetState(instance.Name, WorkerState.Faulted, exception.Message);
            }
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_workers.Count == 0)
        {
            return;
        }

        await StopPhaseAsync(WorkerPipelinePhase.Input, cancellationToken).ConfigureAwait(false);
        await StopPhaseAsync(WorkerPipelinePhase.None, cancellationToken).ConfigureAwait(false);

        if (_workers.Any(static w => w.PipelineShutdownPhase == WorkerPipelinePhase.Output)
            && _services.GetService<WorkerShutdownCoordinator>() is { } coordinator)
        {
            await coordinator.WaitForOutputsAllowedAsync(cancellationToken).ConfigureAwait(false);
        }

        await StopPhaseAsync(WorkerPipelinePhase.Output, cancellationToken).ConfigureAwait(false);
    }

    private async Task StopPhaseAsync(WorkerPipelinePhase phase, CancellationToken cancellationToken)
    {
        var matching = _workers.Where(w => w.PipelineShutdownPhase == phase).ToList();
        if (matching.Count == 0)
        {
            return;
        }

        var stopTasks = new List<Task>(matching.Count);
        foreach (var worker in matching)
        {
            stopTasks.Add(StopWorkerSafeAsync(worker, cancellationToken));
        }

        await Task.WhenAll(stopTasks).ConfigureAwait(false);
    }

    /// <summary>Disposes all created worker instances.</summary>
    public void Dispose()
    {
        foreach (var worker in _workers)
        {
            worker.Dispose();
        }

        _workers.Clear();
    }

    /// <summary>Disposes all created worker instances asynchronously.</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task StopWorkerSafeAsync(ContinuousWorker worker, CancellationToken cancellationToken)
    {
        try
        {
            await worker.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Configured worker failed while stopping");
        }
    }
}

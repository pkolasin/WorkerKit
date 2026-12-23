using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;

namespace WorkerKit.Samples.ModularHost.Modules.Ingest;

/// <summary>Self-contained ingest module registering options, worker, health check, and CLI commands.</summary>
public sealed class IngestModule : IWorkerModule
{
    /// <inheritdoc />
    public string Name => "ingest";

    /// <inheritdoc />
    public string? Description => "Batch ingest from the configured source, with replay.";

    /// <inheritdoc />
    public void Configure(WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.ConfigureHost(static builder =>
        {
            builder.Services.AddValidatedOptions<IngestOptions>(
                builder.Configuration.GetSection(IngestOptions.SectionName));
            builder.Services.AddSingleton<IngestState>();
            builder.Services.AddHostedService<IngestWorker>();
            builder.Services.AddHealthChecks().AddCheck<IngestHealthCheck>("ingest");
        });

        app.Commands.AddGroup("ingest", "Inspect and replay ingest batches.", static group =>
        {
            group.Add<IngestStatusCommand>();
            group.Add<IngestReplayCommand>();
        });
    }
}

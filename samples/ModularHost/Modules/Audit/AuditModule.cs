using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;

namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>Self-contained audit module registering options, worker, health check, and CLI commands.</summary>
public sealed class AuditModule : IWorkerModule
{
    /// <inheritdoc />
    public string Name => "audit";

    /// <inheritdoc />
    public string? Description => "Audit trail retention, summaries, and purging.";

    /// <inheritdoc />
    public void Configure(WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.ConfigureHost(static builder =>
        {
            builder.Services.AddValidatedOptions<AuditOptions>(
                builder.Configuration.GetSection(AuditOptions.SectionName));
            builder.Services.AddSingleton<AuditState>();
            builder.Services.AddHostedService<AuditWorker>();
            builder.Services.AddHealthChecks().AddCheck<AuditHealthCheck>("audit");
        });

        app.Commands.AddGroup("audit", "Inspect and purge audit entries.", static group =>
        {
            group.Add<AuditSummaryCommand>();
        });

        // Additive AddGroup (H-23): reopening the "audit" group adds to it instead of failing.
        // The first non-empty description wins, so the description above is kept.
        app.Commands.AddGroup("audit", static group =>
        {
            group.Add<AuditPurgeCommand>();
        });
    }
}

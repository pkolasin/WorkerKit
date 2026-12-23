using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;

namespace WorkerKit.Samples.ModularHost.Modules.Audit;

/// <summary>Self-contained audit module registering options, worker, health check, and CLI commands.</summary>
public sealed class AuditModule : IHostModule
{
    public void Register(WorkerAppBuilder app)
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
            group.Add<AuditPurgeCommand>();
        });
    }
}

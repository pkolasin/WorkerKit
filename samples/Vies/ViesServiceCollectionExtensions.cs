using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Telemetry;
using WorkerKit.Hosting.Workers;
using WorkerKit.Samples.Vies.Queue;
namespace WorkerKit.Samples.Vies;

public static class ViesServiceCollectionExtensions
{
    public static WorkerAppBuilder AddVies(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Commands.Add<CheckVatCommand>();
        app.ConfigureHost(static builder => builder.AddVies());
        return app;
    }

    public static IHostApplicationBuilder AddVies(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        builder.AddTelemetrySource(ViesTelemetry.SourceName);
        services.AddValidatedOptions<ViesClientOptions>(builder.Configuration.GetSection(ViesClientOptions.SectionName));
        services.AddSingleton<IValidateOptions<ViesClientOptions>, ViesClientOptionsValidator>();
        services.AddSingleton<IViesVatChecker, ViesVatChecker>();
        return builder;
    }

    public static WorkerAppBuilder AddViesQueue(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Commands.AddGroup("vies", "Enqueue VIES VAT lookups and inspect the queue.", group =>
        {
            group.Add<ViesEnqueueCommand>();
            group.Add<ViesStatsCommand>();
        });
        app.ConfigureHost(static builder => builder.AddViesQueue());
        return app;
    }

    public static IHostApplicationBuilder AddViesQueue(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;
        var services = builder.Services;
        services.AddOptions<ViesQueueOptions>()
            .Bind(configuration.GetSection(ViesQueueOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ViesQueueOptions>, ViesQueueOptionsValidator>();
        services.AddSingleton(ViesQueueRuntime.Create);
        services.AddSingleton<IWorkQueue<ViesQueuePayload>>(sp => sp.GetRequiredService<ViesQueueRuntime>().Queue);
        services.AddSingleton<IWorkQueueWriter<ViesQueuePayload>>(sp => sp.GetRequiredService<ViesQueueRuntime>().Writer);
        services.AddSingleton<IQueuePendingSource>(sp => sp.GetRequiredService<ViesQueueRuntime>().Pending);
        services.AddQueueWorker<ViesQueueWorker, ViesQueuePayload, ViesQueueHandler>(
            configuration,
            ViesQueueWorker.WorkerNameValue);
        builder.AddScheduledWorker<ViesRefreshWorker>(ViesRefreshWorker.WorkerNameValue);
        services.PostConfigure<ScheduledWorkerOptions>(
            ViesRefreshWorker.WorkerNameValue,
            options =>
            {
                if (!string.IsNullOrWhiteSpace(options.Cron))
                {
                    return;
                }

                options.Cron = ViesRefreshWorker.DefaultCron;
                options.TimeZone = ViesRefreshWorker.DefaultTimeZoneId;
                options.IncludeSeconds = false;
                options.Enabled = true;
                options.RunOnStartup = false;
            });
        return builder;
    }
}

using Serilog;
using WorkerKit.Hosting;
using WorkerKit.Logging.Serilog;

namespace WorkerKit.Samples.SerilogLogging;

/// <summary>Registers the SerilogLogging sample services, custom sink, optional Seq sink, and CLI command.</summary>
public static class SerilogSampleAppExtensions
{
    public static WorkerAppBuilder AddSerilogSample(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.ConfigureHost(builder =>
        {
            builder.Services.AddOptions<SeqOptions>()
                .BindConfiguration(SeqOptions.SectionName);
            builder.Services.AddSingleton<InMemoryEventBufferSink>();
            builder.Services.AddHostedService<HeartbeatWorker>();
        });

        app.AddWorkerSerilog((services, cfg) =>
        {
            cfg.WriteTo.Sink(services.GetRequiredService<InMemoryEventBufferSink>());

            var seq = services.GetRequiredService<IOptions<SeqOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(seq.ServerUrl))
            {
                cfg.WriteTo.Seq(
                    serverUrl: seq.ServerUrl,
                    apiKey: string.IsNullOrWhiteSpace(seq.ApiKey) ? null : seq.ApiKey);
            }
        });

        app.Commands.Add<LogDemoCommand>();
        return app;
    }
}

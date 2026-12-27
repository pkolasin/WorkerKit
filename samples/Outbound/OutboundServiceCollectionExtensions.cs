using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Http;
using WorkerKit.Samples.Outbound.Mqtt;
using WorkerKit.Samples.Outbound.Queue;
using WorkerKit.Samples.Outbound.Sms;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Samples.Outbound;

public static class OutboundServiceCollectionExtensions
{
    public static WorkerAppBuilder AddOutbound(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Commands.AddGroup("outbound", "Enqueue outbound MQTT or SMS items and inspect the queue.", group =>
        {
            group.Add<OutboundEnqueueCommand>();
            group.Add<OutboundStatsCommand>();
        });
        app.ConfigureHost(static builder => builder.AddOutbound());
        return app;
    }

    public static IHostApplicationBuilder AddOutbound(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;
        var services = builder.Services;
        services.AddValidatedOptions<MqttOptions>(configuration.GetSection(MqttOptions.SectionName));
        services.AddSingleton<IValidateOptions<MqttOptions>, MqttOptionsValidator>();
        services.AddSingleton<IMqttPublisher, MqttOutboundPublisher>();

        services.AddValidatedOptions<SmsOptions>(configuration.GetSection(SmsOptions.SectionName));
        services.AddSingleton<IValidateOptions<SmsOptions>, SmsOptionsValidator>();
        services.AddRestClient(TwilioSmsSender.HttpClientName, configuration.GetSection("Sms:Http"));
        services.AddOptions<HttpClientEndpointOptions>(TwilioSmsSender.HttpClientName)
            .PostConfigure<IOptionsMonitor<SmsOptions>>((endpoint, smsMonitor) =>
            {
                if (string.IsNullOrWhiteSpace(endpoint.BaseAddress))
                {
                    endpoint.BaseAddress = "https://api.twilio.com/";
                }

                var sms = smsMonitor.CurrentValue;
                if (endpoint.Auth.Scheme == HttpClientAuthScheme.None
                    && string.Equals(sms.Provider, SmsOptions.Twilio, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(sms.AccountSid)
                    && !string.IsNullOrWhiteSpace(sms.AuthToken))
                {
                    endpoint.Auth.Scheme = HttpClientAuthScheme.Basic;
                    endpoint.Auth.Username = sms.AccountSid.Trim();
                    endpoint.Auth.Password = sms.AuthToken;
                }
            });
        services.AddTransient<TwilioSmsSender>(serviceProvider => new TwilioSmsSender(
            serviceProvider.GetRequiredService<IWorkerRestClientFactory>().CreateClient(TwilioSmsSender.HttpClientName),
            serviceProvider.GetRequiredService<IOptionsMonitor<SmsOptions>>(),
            serviceProvider.GetRequiredService<ILogger<TwilioSmsSender>>()));
        services.AddSingleton<DryRunSmsSender>();
        services.AddSingleton<ISmsSender, RoutingSmsSender>();

        services.AddOptions<OutboundQueueOptions>().Bind(configuration.GetSection(OutboundQueueOptions.SectionName));
        var storage = configuration.GetSection(OutboundQueueOptions.SectionName)["Storage"] ?? "InMemory";
        if (storage.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            var sqlitePath = configuration.GetSection(OutboundQueueOptions.SectionName)["SqliteDatabasePath"];
            if (string.IsNullOrWhiteSpace(sqlitePath))
            {
                sqlitePath = "outbound-queue.db";
            }

            services.AddWorkerKitSqlite();
            services.AddSqlWorkQueue<OutboundMessage>(
                OutboundJsonContext.Default.OutboundMessage,
                options =>
                {
                    options.QueueName = OutboundQueueWorker.WorkerNameValue;
                    options.SqliteDatabasePath = sqlitePath;
                    options.Provider = WorkerKit.Sql.WorkerKitSqlProvider.Sqlite;
                });
            services.AddQueueWorker<OutboundQueueWorker, OutboundMessage, OutboundQueueHandler>(
                configuration,
                OutboundQueueWorker.WorkerNameValue);
        }
        else
        {
            services.AddInMemoryQueueWorker<OutboundQueueWorker, OutboundMessage, OutboundQueueHandler>(
                configuration,
                OutboundQueueWorker.WorkerNameValue);
        }

        return builder;
    }
}

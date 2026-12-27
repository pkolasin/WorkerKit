using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Samples.OpenMeteo;

public static class OpenMeteoServiceCollectionExtensions
{
    public static WorkerAppBuilder AddOpenMeteo(this WorkerAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.ConfigureHost(static builder => builder.AddOpenMeteo());
        return app;
    }

    public static IHostApplicationBuilder AddOpenMeteo(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var section = builder.Configuration.GetSection(OpenMeteoOptions.SectionName);
        builder.Services.AddValidatedOptions<OpenMeteoOptions>(section);
        builder.Services.AddRestClient<IOpenMeteoClient, OpenMeteoClient>(section, OpenMeteoJsonContext.Default);
        builder.Services.PostConfigure<HttpClientEndpointOptions>(nameof(IOpenMeteoClient), options =>
        {
            if (string.IsNullOrWhiteSpace(options.BaseAddress))
            {
                options.BaseAddress = "https://api.open-meteo.com/v1/";
            }

            if (string.Equals(options.UserAgent, "WorkerKit/0.1", StringComparison.Ordinal))
            {
                options.UserAgent = "WorkerKitExample/1.0";
            }
        });
        builder.Services.AddHostedService<ForecastWorker>();
        return builder;
    }
}

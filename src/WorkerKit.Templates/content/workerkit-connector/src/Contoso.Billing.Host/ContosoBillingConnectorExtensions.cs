namespace Contoso.Billing;

public static partial class ContosoBillingConnectorExtensions
{
    public static IHostApplicationBuilder AddContosoBillingConnector(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;
        builder.Services.AddBoundOptions<SampleWorkerOptions>(
            configuration.GetSection(SampleWorkerOptions.SectionName),
            static (options, section) => section.Bind(options));
        builder.Services.AddSingleton<IValidateOptions<SampleWorkerOptions>, SampleWorkerOptionsValidator>();
        builder.Services.AddRestClient<ISampleApiClient, SampleApiClient>(
            configuration.GetSection("SampleApi"),
            SampleApiJsonContext.Default,
            configureDefaults: static options =>
            {
                options.BaseAddress = "https://example.invalid/api/";
                options.UserAgent = "Contoso.Billing/1.0";
            },
            configure: null);
        builder.Services.AddHostedService<SamplePollingWorker>();
        builder.Services.AddScoped<SampleHandler>();
        AddSampleQueue(builder);
        return builder;
    }

    static partial void AddSampleQueue(IHostApplicationBuilder builder);
}

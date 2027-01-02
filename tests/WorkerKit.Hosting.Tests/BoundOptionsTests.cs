using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.DependencyInjection;

namespace WorkerKit.Hosting.Tests;

public sealed class BoundOptionsTests
{
    [Fact]
    public void Bound_options_use_the_delegate_and_record_the_section()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Partner:ApiVersion"] = "v2",
            ["Partner:PageSize"] = "20",
        }).Build();
        var services = new ServiceCollection();
        services.AddBoundOptions<PartnerOptions>(configuration.GetSection("Partner"), Bind);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<PartnerOptions>>().Value;

        Assert.Equal("v2", options.ApiVersion);
        Assert.Equal(20, options.PageSize);
        Assert.Contains("Partner", OptionsSectionCatalog.GetOrCreate(services).Sections);
    }

    [Fact]
    public void Bound_options_run_registered_validators_on_start()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Partner:PageSize"] = "250",
        }).Build();
        var services = new ServiceCollection();
        services.AddBoundOptions<PartnerOptions>(configuration.GetSection("Partner"), Bind);
        services.AddSingleton<IValidateOptions<PartnerOptions>, PartnerOptionsValidator>();
        using var provider = services.BuildServiceProvider();

        var failures = StartupValidation.GetFailures(provider);

        Assert.Contains(failures, failure => failure.Contains("PageSize", StringComparison.Ordinal));
    }

    [Fact]
    public void Bound_options_reload_when_configuration_changes()
    {
        var source = new ReloadableProvider();
        source.Put("Partner:PageSize", "20");
        var configuration = new ConfigurationBuilder().Add(new ReloadableSource(source)).Build();
        var services = new ServiceCollection();
        services.AddBoundOptions<PartnerOptions>(configuration.GetSection("Partner"), Bind);
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<PartnerOptions>>();

        Assert.Equal(20, monitor.CurrentValue.PageSize);

        source.Put("Partner:PageSize", "40");
        source.Reload();

        Assert.Equal(40, monitor.CurrentValue.PageSize);
    }

    [Fact]
    public void Bound_options_reject_null_arguments()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();

        Assert.Throws<ArgumentNullException>(() => OptionsRegistrationExtensions.AddBoundOptions<PartnerOptions>(null!, configuration, Bind));
        Assert.Throws<ArgumentNullException>(() => services.AddBoundOptions<PartnerOptions>(null!, Bind));
        Assert.Throws<ArgumentNullException>(() => services.AddBoundOptions<PartnerOptions>(configuration, null!));
    }

    private static void Bind(PartnerOptions options, IConfiguration section)
    {
        if (section[nameof(PartnerOptions.ApiVersion)] is { } version)
        {
            options.ApiVersion = version;
        }

        if (section[nameof(PartnerOptions.PageSize)] is { } pageSize)
        {
            options.PageSize = int.Parse(pageSize, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private sealed class PartnerOptions
    {
        public string ApiVersion { get; set; } = "v1";

        public int PageSize { get; set; } = 50;
    }

    private sealed class PartnerOptionsValidator : IValidateOptions<PartnerOptions>
    {
        public ValidateOptionsResult Validate(string? name, PartnerOptions options) =>
            options.PageSize is >= 1 and <= 100
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("PageSize must be between 1 and 100.");
    }

    private sealed class ReloadableSource(ReloadableProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }

    private sealed class ReloadableProvider : ConfigurationProvider
    {
        public void Put(string key, string value) => Data[key] = value;

        public void Reload() => OnReload();
    }
}

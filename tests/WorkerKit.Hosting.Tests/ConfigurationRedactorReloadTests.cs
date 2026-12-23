using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Security;
using Microsoft.Extensions.Configuration;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Security;

namespace WorkerKit.Hosting.Tests;

public sealed class ConfigurationRedactorReloadTests
{
    [Fact]
    public void A_secret_added_or_rotated_on_reload_is_redacted()
    {
        var provider = new ReloadableProvider();
        provider.Put("Database:Password", "first-secret");
        var configuration = new ConfigurationBuilder().Add(new ReloadableSource(provider)).Build();
        using var redactor = new ConfigurationRedactor(configuration, new OptionsSectionCatalog());

        Assert.Equal("pw ****", redactor.Redact("pw first-secret"));
        Assert.Equal("pw rotated-secret", redactor.Redact("pw rotated-secret"));

        provider.Put("Database:Password", "rotated-secret");
        provider.Put("Api:ApiKey", "added-secret");
        provider.Reload();

        Assert.Equal("pw ****", redactor.Redact("pw rotated-secret"));
        Assert.Equal("key ****", redactor.Redact("key added-secret"));
        // The previous value stays redacted as well.
        Assert.Equal("pw ****", redactor.Redact("pw first-secret"));
    }

    [Fact]
    public void A_marked_key_is_checked_again_on_reload()
    {
        var provider = new ReloadableProvider();
        var configuration = new ConfigurationBuilder().Add(new ReloadableSource(provider)).Build();
        using var redactor = new ConfigurationRedactor(configuration, new OptionsSectionCatalog());
        redactor.MarkKey("Custom:Token");

        provider.Put("Custom:Token", "marked-secret");
        provider.Reload();

        Assert.Equal("t ****", redactor.Redact("t marked-secret"));
    }

    [Fact]
    public void Dispose_unsubscribes_from_reloads_and_is_idempotent()
    {
        var provider = new ReloadableProvider();
        provider.Put("Database:Password", "first-secret");
        var configuration = new ConfigurationBuilder().Add(new ReloadableSource(provider)).Build();
        var redactor = new ConfigurationRedactor(configuration, new OptionsSectionCatalog());

        redactor.Dispose();
        redactor.Dispose();

        provider.Put("Database:Password", "after-dispose");
        provider.Reload();

        Assert.Equal("pw after-dispose", redactor.Redact("pw after-dispose"));
        Assert.Equal("pw ****", redactor.Redact("pw first-secret"));
    }

    [Fact]
    public void Reloads_after_dispose_do_not_throw_when_the_provider_fails()
    {
        var provider = new ReloadableProvider();
        var configuration = new ConfigurationBuilder().Add(new ReloadableSource(provider)).Build();
        var redactor = new ConfigurationRedactor(configuration, new OptionsSectionCatalog());
        redactor.Dispose();
        provider.FailOnRead = true;

        provider.Reload();
    }

    [Fact]
    public void The_container_disposes_the_redactor_registered_as_IRedactor()
    {
        var provider = new ReloadableProvider();
        provider.Put("Database:Password", "first-secret");
        var root = Directory.CreateTempSubdirectory("wk-redactor-dispose").FullName;
        var host = WorkerHostBuilder.Create(
            [],
            contentRoot: root,
            environmentName: "Production",
            configure: builder => ((IConfigurationBuilder)builder.Configuration).Add(new ReloadableSource(provider))).Build();
        var redactor = host.Services.GetRequiredService<IRedactor>();
        Assert.IsType<ConfigurationRedactor>(redactor);

        provider.Put("Api:ClientSecret", "live-secret");
        provider.Reload();
        Assert.Equal("x ****", redactor.Redact("x live-secret"));

        host.Dispose();

        provider.Put("Api:ClientSecret", "after-host-dispose");
        provider.Reload();
        Assert.Equal("x after-host-dispose", redactor.Redact("x after-host-dispose"));
    }

    private sealed class ReloadableSource(ReloadableProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }

    private sealed class ReloadableProvider : ConfigurationProvider
    {
        public bool FailOnRead { get; set; }

        public void Put(string key, string value) => Data[key] = value;

        public void Reload() => OnReload();

        public override bool TryGet(string key, out string? value)
        {
            if (FailOnRead)
            {
                throw new InvalidOperationException("provider failed");
            }

            return base.TryGet(key, out value);
        }

        public override IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
        {
            if (FailOnRead)
            {
                throw new InvalidOperationException("provider failed");
            }

            return base.GetChildKeys(earlierKeys, parentPath);
        }
    }
}

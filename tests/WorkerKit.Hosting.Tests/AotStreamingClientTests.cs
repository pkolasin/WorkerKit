using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class AotStreamingClientTests
{
    [Fact]
    public void Named_streaming_client_binds_options_without_a_request_timeout()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Download:BaseAddress"] = "https://example.invalid/files",
            ["Download:UserAgent"] = "register-ingestion/1",
        }).Build();
        var services = new ServiceCollection();
        services.AddStreamingClient("download", configuration.GetSection("Download"));
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("download");

        Assert.Equal(new Uri("https://example.invalid/files/"), client.BaseAddress);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.Equal("register-ingestion/1", client.DefaultRequestHeaders.UserAgent.ToString());
        Assert.Contains("Download", OptionsSectionCatalog.GetOrCreate(services).Sections);
    }

    [Fact]
    public void Named_streaming_client_accepts_an_empty_base_address_next_to_a_rest_client()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Download:BaseAddress"] = "  ",
            ["Api:BaseAddress"] = "https://example.invalid/api/",
        }).Build();
        var services = new ServiceCollection();
        services.AddRestClient("api", configuration.GetSection("Api"));
        services.AddStreamingClient("download", configuration.GetSection("Download"));
        using var provider = services.BuildServiceProvider();

        Assert.Empty(StartupValidation.GetFailures(provider));
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("download");
        Assert.Null(client.BaseAddress);
    }

    [Fact]
    public void Named_streaming_client_rejects_an_invalid_base_address()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Download:BaseAddress"] = "not-a-uri",
        }).Build();
        var services = new ServiceCollection();
        services.AddStreamingClient("download", configuration.GetSection("Download"));
        using var provider = services.BuildServiceProvider();

        var failures = StartupValidation.GetFailures(provider);

        var failure = Assert.Single(failures, item => item.Contains("BaseAddress", StringComparison.Ordinal));
        Assert.Contains("HttpClientEndpointOptions (download): BaseAddress must be an absolute http or https URI.", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Named_streaming_client_applies_callbacks()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Download:UserAgent"] = "configured/1",
        }).Build();
        var services = new ServiceCollection();
        services.AddStreamingClient(
            "download",
            configuration.GetSection("Download"),
            configureDefaults: static options =>
            {
                options.BaseAddress = "https://default.invalid/";
                options.UserAgent = "default/1";
            },
            configure: static options => options.UserAgent += " final");
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("download");

        Assert.Equal(new Uri("https://default.invalid/"), client.BaseAddress);
        Assert.Equal("configured/1 final", client.DefaultRequestHeaders.UserAgent.ToString());
    }

    [Fact]
    public void Typed_streaming_client_injects_the_named_http_client()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Download:BaseAddress"] = "https://example.invalid/files",
        }).Build();
        var services = new ServiceCollection();
        services.AddStreamingClient<IDownloadClient, DownloadClient>(configuration.GetSection("Download"));
        using var provider = services.BuildServiceProvider();

        var typed = provider.GetRequiredService<IDownloadClient>();
        var named = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IDownloadClient));

        Assert.Equal(new Uri("https://example.invalid/files/"), typed.Http.BaseAddress);
        Assert.Equal(Timeout.InfiniteTimeSpan, typed.Http.Timeout);
        Assert.Equal(named.BaseAddress, typed.Http.BaseAddress);
    }

    [Fact]
    public void Streaming_client_rejects_invalid_arguments()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddStreamingClient(" ", configuration));
        Assert.Throws<ArgumentNullException>(() => services.AddStreamingClient("download", null!));
        Assert.Throws<ArgumentNullException>(() => services.AddStreamingClient<IDownloadClient, DownloadClient>(null!));
    }

    private interface IDownloadClient
    {
        HttpClient Http { get; }
    }

    private sealed class DownloadClient(HttpClient http) : IDownloadClient
    {
        public HttpClient Http { get; } = http;
    }
}

using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerHttpClientPipelineTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static IConfiguration BaseConfig(params (string Key, string Value)[] extra) =>
        Config([("Api:BaseAddress", "https://api.example.com/"), .. extra]);

    [Fact]
    public async Task AddWorkerHttpClient_registers_pipeline_without_rest_client_or_accept_header()
    {
        string? accept = null;
        var stub = new StubHttpMessageHandler(request =>
        {
            accept = request.Headers.Accept.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient("api", BaseConfig().GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();

        using var response = await provider.GetRequiredService<IHttpClientFactory>().CreateClient("api").GetAsync("items");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(string.IsNullOrEmpty(accept));
        Assert.Null(provider.GetService<IWorkerRestClientFactory>());
    }

    [Fact]
    public async Task AddRestClient_still_adds_accept_json_and_rest_client()
    {
        string? accept = null;
        var stub = new StubHttpMessageHandler(request =>
        {
            accept = request.Headers.Accept.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRestClient("api", BaseConfig().GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();

        using var response = await provider.GetRequiredService<IHttpClientFactory>().CreateClient("api").GetAsync("items");

        Assert.Equal("application/json", accept);
        Assert.NotNull(provider.GetService<IWorkerRestClientFactory>());
    }

    [Fact]
    public void Defaults_apply_before_binding_and_configure_applies_after_binding()
    {
        var services = new ServiceCollection();
        services.AddWorkerHttpClient(
            "api",
            BaseConfig(("Api:UserAgent", "from-config")).GetSection("Api"),
            defaults =>
            {
                defaults.UserAgent = "from-defaults";
                defaults.BaseAddress = "https://default.example.com/";
            },
            options => options.Resilience.TotalRequestTimeoutSeconds = 90);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get("api");

        Assert.Equal("from-config", options.UserAgent);
        Assert.Equal("https://api.example.com/", options.BaseAddress);
        Assert.Equal(90, options.Resilience.TotalRequestTimeoutSeconds);
    }

    [Fact]
    public void Defaults_fill_values_missing_from_configuration()
    {
        var services = new ServiceCollection();
        services.AddRestClient(
            "api",
            Config(("Api:UserAgent", "x")).GetSection("Api"),
            defaults => defaults.BaseAddress = "https://default.example.com/",
            configure: null);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get("api");

        Assert.Equal("https://default.example.com/", options.BaseAddress);
    }

    [Fact]
    public void Defaults_survive_a_configuration_reload()
    {
        var source = new ReloadableConfigurationSource();
        source.Provider.Put("Api:UserAgent", "first");
        var configuration = new ConfigurationBuilder().Add(source).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        var calls = 0;
        services.AddWorkerHttpClient(
            "api",
            configuration.GetSection("Api"),
            defaults =>
            {
                calls++;
                defaults.BaseAddress = "https://default.example.com/";
            },
            configure: null);
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>();
        Assert.Equal("https://default.example.com/", monitor.Get("api").BaseAddress);

        source.Provider.Put("Api:UserAgent", "second");
        source.Provider.Reload();

        var reloaded = monitor.Get("api");
        Assert.Equal("second", reloaded.UserAgent);
        Assert.Equal("https://default.example.com/", reloaded.BaseAddress);
        Assert.True(calls >= 2);
    }

    [Fact]
    public async Task Unsafe_methods_are_not_retried_by_default_but_get_is()
    {
        var postCalls = 0;
        var getCalls = 0;
        var stub = new StubHttpMessageHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                postCalls++;
            }
            else
            {
                getCalls++;
            }

            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient("api", BaseConfig(("Api:Resilience:RetryDelaySeconds", "0")).GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("api");

        using var post = await client.PostAsync("items", new StringContent("{}"));
        using var get = await client.GetAsync("items");

        Assert.Equal(1, postCalls);
        Assert.Equal(4, getCalls);
    }

    [Fact]
    public async Task RetryUnsafeMethods_true_retries_post()
    {
        var calls = 0;
        var stub = new StubHttpMessageHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient(
            "api",
            BaseConfig(("Api:Resilience:RetryDelaySeconds", "0"), ("Api:Resilience:RetryUnsafeMethods", "true")).GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();

        using var post = await provider.GetRequiredService<IHttpClientFactory>().CreateClient("api").PostAsync("items", new StringContent("{}"));

        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task MaxRetryAttempts_zero_sends_once()
    {
        var calls = 0;
        var stub = new StubHttpMessageHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient("api", BaseConfig(("Api:Resilience:MaxRetryAttempts", "0")).GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();

        using var get = await provider.GetRequiredService<IHttpClientFactory>().CreateClient("api").GetAsync("items");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, get.StatusCode);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Disabled_resilience_validates_only_total_timeout_and_sets_client_timeout()
    {
        var calls = 0;
        var stub = new StubHttpMessageHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient(
            "api",
            BaseConfig(
                ("Api:Resilience:Enabled", "false"),
                ("Api:Resilience:TotalRequestTimeoutSeconds", "5"),
                ("Api:Resilience:AttemptTimeoutSeconds", "10"),
                ("Api:Resilience:MaxRetryAttempts", "0")).GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("api");

        using var get = await client.GetAsync("items");

        Assert.Equal(TimeSpan.FromSeconds(5), client.Timeout);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Attempt_timeout_is_reported_as_task_canceled_with_timeout_inner_exception()
    {
        var stub = new DelayedStubHandler(TimeSpan.FromSeconds(30));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient(
            "api",
            BaseConfig(
                ("Api:Resilience:AttemptTimeoutSeconds", "1"),
                ("Api:Resilience:MaxRetryAttempts", "0"),
                ("Api:Resilience:CircuitBreakerSamplingSeconds", "2")).GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();

        var exception = await Assert.ThrowsAsync<TaskCanceledException>(
            () => provider.GetRequiredService<IHttpClientFactory>().CreateClient("api").GetAsync("items"));

        var timeout = Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.IsType<TimeoutRejectedException>(timeout.InnerException);
    }

    [Fact]
    public async Task Caller_cancellation_stays_cancellation()
    {
        var stub = new DelayedStubHandler(TimeSpan.FromSeconds(30));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRestClient("api", BaseConfig().GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetRequiredService<IHttpClientFactory>().CreateClient("api").GetAsync("items", cts.Token));

        Assert.IsNotType<TimeoutException>(exception.InnerException);
    }

    private sealed class DelayedStubHandler(TimeSpan delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class ReloadableConfigurationSource : IConfigurationSource
    {
        public ReloadableConfigurationProvider Provider { get; } = new();

        public IConfigurationProvider Build(IConfigurationBuilder builder) => Provider;
    }

    private sealed class ReloadableConfigurationProvider : ConfigurationProvider
    {
        public void Put(string key, string value) => Data[key] = value;

        public void Reload() => OnReload();
    }
}

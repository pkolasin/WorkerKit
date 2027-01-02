#pragma warning disable CS0618 // These tests cover the obsolete reflection-based HTTP registrations until they are removed.

using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class ResilientJsonClientDisabledResilienceTests
{
    private static IConfigurationSection Section(params (string Key, string Value)[] values)
    {
        var data = new Dictionary<string, string?> { ["Api:BaseAddress"] = "https://api.example.com/" };
        foreach (var (key, value) in values)
        {
            data["Api:Resilience:" + key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(data).Build().GetSection("Api");
    }

    [Fact]
    public async Task Disabled_resilience_limits_requests_by_the_total_timeout()
    {
        var calls = 0;
        var handler = new AsyncHandler(async cancellationToken =>
        {
            calls++;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddResilientJsonClient<IClient, Client, ClientOptions>(
                Section(("Enabled", "false"), ("TotalRequestTimeoutSeconds", "1")))
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
        var client = provider.GetRequiredService<IClient>().Http;

        Assert.Equal(TimeSpan.FromSeconds(1), client.Timeout);

        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var exception = await Assert.ThrowsAsync<TaskCanceledException>(
            () => client.GetAsync("items", safety.Token));

        Assert.False(safety.IsCancellationRequested);
        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public void Enabled_resilience_leaves_the_client_timeout_infinite(string? enabled)
    {
        var section = enabled is null ? Section() : Section(("Enabled", enabled));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddResilientJsonClient<IClient, Client, ClientOptions>(section);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(Timeout.InfiniteTimeSpan, provider.GetRequiredService<IClient>().Http.Timeout);
    }

    [Fact]
    public async Task Disabled_resilience_sends_failed_requests_once()
    {
        var calls = 0;
        var stub = new StubHttpMessageHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddResilientJsonClient<IClient, Client, ClientOptions>(
                Section(
                    ("Enabled", "false"),
                    ("TotalRequestTimeoutSeconds", "5"),
                    ("AttemptTimeoutSeconds", "10"),
                    ("CircuitBreakerSamplingSeconds", "0"),
                    ("RetryDelaySeconds", "0")))
            .ConfigurePrimaryHttpMessageHandler(() => stub);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
        var client = provider.GetRequiredService<IClient>().Http;

        using var response = await client.GetAsync("items");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, calls);
        Assert.Equal(TimeSpan.FromSeconds(5), client.Timeout);
    }

    [Theory]
    [InlineData("TotalRequestTimeoutSeconds", "0")]
    [InlineData("TotalRequestTimeoutSeconds", "-1")]
    [InlineData("TotalRequestTimeoutSeconds", "601")]
    [InlineData("AttemptTimeoutSeconds", "0")]
    [InlineData("AttemptTimeoutSeconds", "-1")]
    [InlineData("AttemptTimeoutSeconds", "301")]
    public void Disabled_resilience_rejects_invalid_timeouts_for_every_client(string key, string value)
    {
        foreach (var kind in Kinds)
        {
            var services = new ServiceCollection();
            Register(services, kind, Section(("Enabled", "false"), (key, value)));
            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<OptionsValidationException>(() =>
            {
                if (kind == "named")
                {
                    _ = provider.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(kind);
                }
                else
                {
                    _ = provider.GetRequiredService<IOptions<ClientOptions>>().Value;
                }
            });
            Assert.Contains(key, exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Streaming_client_keeps_its_connect_timeout_and_infinite_request_timeout(bool enabled)
    {
        var services = new ServiceCollection();
        services.AddStreamingClient<IClient, Client, ClientOptions>(
            Section(
                ("Enabled", enabled ? "true" : "false"),
                ("AttemptTimeoutSeconds", "7"),
                ("TotalRequestTimeoutSeconds", enabled ? "60" : "5"),
                ("CircuitBreakerSamplingSeconds", enabled ? "30" : "0")));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();

        var client = provider.GetRequiredService<IClient>().Http;
        HttpMessageHandler handler = provider.GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(nameof(IClient));
        while (handler is DelegatingHandler delegating && delegating.InnerHandler is not null)
        {
            handler = delegating.InnerHandler;
        }

        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(7), Assert.IsType<SocketsHttpHandler>(handler).ConnectTimeout);
    }

    [Fact]
    public async Task Enabled_resilience_keeps_the_original_Polly_timeout_exception()
    {
        var handler = new AsyncHandler(async cancellationToken =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddResilientJsonClient<IClient, Client, ClientOptions>(
                Section(
                    ("AttemptTimeoutSeconds", "1"),
                    ("TotalRequestTimeoutSeconds", "10"),
                    ("CircuitBreakerSamplingSeconds", "2"),
                    ("MaxRetryAttempts", "0")))
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider();
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<TimeoutRejectedException>(
            () => provider.GetRequiredService<IClient>().Http.GetAsync("items", safety.Token));
    }

    private static readonly string[] Kinds = ["json", "streaming", "named"];

    private static void Register(IServiceCollection services, string kind, IConfigurationSection section)
    {
        switch (kind)
        {
            case "json":
                services.AddResilientJsonClient<IClient, Client, ClientOptions>(section);
                break;
            case "streaming":
                services.AddStreamingClient<IClient, Client, ClientOptions>(section);
                break;
            default:
                services.AddWorkerHttpClient(kind, section);
                break;
        }
    }

    private sealed class ClientOptions : HttpClientEndpointOptions;

    private interface IClient
    {
        HttpClient Http { get; }
    }

    private sealed class Client(HttpClient http) : IClient
    {
        public HttpClient Http { get; } = http;
    }

    private sealed class AsyncHandler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(cancellationToken);
    }
}

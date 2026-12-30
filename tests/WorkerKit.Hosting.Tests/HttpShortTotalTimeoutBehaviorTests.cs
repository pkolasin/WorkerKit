using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class HttpShortTotalTimeoutBehaviorTests
{
    [Fact]
    public async Task Total_of_one_second_is_applied_when_retries_are_disabled_and_attempt_is_left_at_default()
    {
        var handler = new StallHandler();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:BaseAddress"] = "http://short-timeout.test/",
            ["Api:Resilience:MaxRetryAttempts"] = "0",
            ["Api:Resilience:TotalRequestTimeoutSeconds"] = "1",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient("api", configuration.GetSection("Api"))
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("api");

        var started = DateTime.UtcNow;
        var exception = await Assert.ThrowsAsync<TaskCanceledException>(() => client.GetAsync("/"));
        var elapsed = DateTime.UtcNow - started;

        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.InRange(elapsed, TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(4));
        Assert.Equal(1, handler.Hits);
    }

    [Fact]
    public void Defaults_with_retries_keep_an_infinite_http_client_timeout()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:BaseAddress"] = "http://short-timeout.test/",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerHttpClient("api", configuration.GetSection("Api"));
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("api");

        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<WorkerKit.Abstractions.Options.HttpClientEndpointOptions>>().Get("api");
        Assert.Equal(3, options.Resilience.MaxRetryAttempts);
        Assert.Equal(10, options.Resilience.AttemptTimeoutSeconds);
        Assert.Equal(60, options.Resilience.TotalRequestTimeoutSeconds);
    }

    private sealed class StallHandler : HttpMessageHandler
    {
        public int Hits;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Hits);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}

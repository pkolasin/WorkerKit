#pragma warning disable CS0618 // These tests cover the obsolete reflection-based HTTP registrations until they are removed.

using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class DisabledResilienceRateLimiterTests
{
    private const int DefaultLimit = 1000;

    [Theory]
    [InlineData("named")]
    [InlineData("legacy")]
    public async Task Disabled_resilience_allows_more_concurrent_requests_than_the_default_limit(string kind)
    {
        var handler = new GatedHandler(DefaultLimit + 1);
        var services = new ServiceCollection();
        services.AddLogging();
        IHttpClientBuilder builder;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:BaseAddress"] = "https://api.example.com/",
            ["Api:Resilience:Enabled"] = "false",
        }).Build();
        var section = configuration.GetSection("Api");
        if (kind == "named")
        {
            builder = services.AddWorkerHttpClient(kind, section);
        }
        else
        {
            builder = services.AddResilientJsonClient<IClient, Client, HttpClientEndpointOptions>(section);
        }

        builder.ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider();
        var client = kind == "named"
            ? provider.GetRequiredService<IHttpClientFactory>().CreateClient(kind)
            : provider.GetRequiredService<IClient>().Http;

        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var requests = new List<Task<HttpResponseMessage>>(DefaultLimit + 1);
        try
        {
            for (var i = 0; i <= DefaultLimit; i++)
            {
                requests.Add(client.GetAsync("items", safety.Token));
            }

            await handler.AllEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(DefaultLimit + 1, handler.Entered);
            handler.Release.TrySetResult();

            var responses = await Task.WhenAll(requests);
            foreach (var response in responses)
            {
                using (response)
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                }
            }
        }
        finally
        {
            handler.Release.TrySetResult();
            try
            {
                var remaining = await Task.WhenAll(requests);
                foreach (var response in remaining)
                {
                    response.Dispose();
                }
            }
            catch (Exception)
            {
                // Failures are reported by the test body; this only waits for the remaining requests.
            }
        }
    }

    private interface IClient
    {
        HttpClient Http { get; }
    }

    private sealed class Client(HttpClient http) : IClient
    {
        public HttpClient Http { get; } = http;
    }

    private sealed class GatedHandler(int expected) : HttpMessageHandler
    {
        private int _entered;

        public TaskCompletionSource AllEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Entered => Volatile.Read(ref _entered);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _entered) == expected)
            {
                AllEntered.TrySetResult();
            }

            await Release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}

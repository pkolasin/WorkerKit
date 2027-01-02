using System.Net;
using System.Text;
using Contoso.Billing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Options;

namespace Contoso.Billing.Tests;

public sealed class SampleApiClientTests
{
    [Fact]
    public void Registered_client_uses_rest_client_and_binds_configuration_over_defaults()
    {
        using var empty = Build([]);
        Assert.NotNull(empty.Services.GetRequiredService<ISampleApiClient>());
        var defaults = empty.Services.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(nameof(ISampleApiClient));
        Assert.Equal("https://example.invalid/api/", defaults.BaseAddress);
        Assert.Equal("Contoso.Billing/1.0", defaults.UserAgent);

        using var configured = Build(new Dictionary<string, string?>
        {
            ["SampleApi:BaseAddress"] = "https://api.example.com/v2/",
            ["SampleApi:UserAgent"] = "TestAgent/2.0",
        });
        var options = configured.Services.GetRequiredService<IOptionsMonitor<HttpClientEndpointOptions>>().Get(nameof(ISampleApiClient));
        Assert.Equal("https://api.example.com/v2/", options.BaseAddress);
        Assert.Equal("TestAgent/2.0", options.UserAgent);
    }

    [Fact]
    public async Task Client_reads_json_item_with_source_generated_context()
    {
        Uri? requested = null;
        using var http = new HttpClient(new StubHandler(request =>
        {
            requested = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":\"a/b\",\"name\":\"Demo item\"}", Encoding.UTF8, "application/json"),
            };
        }))
        {
            BaseAddress = new Uri("https://api.example.com/v2/"),
        };
        var client = new SampleApiClient(new WorkerKit.Hosting.Http.WorkerRestClient(http));

        var item = await client.GetAsync("a/b", CancellationToken.None);

        Assert.Equal(new SampleItem("a/b", "Demo item"), item);
        Assert.Equal("https://api.example.com/v2/items/a%2Fb", requested?.AbsoluteUri);
    }

    private static IHost Build(IEnumerable<KeyValuePair<string, string?>> settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddContosoBillingConnector();
        return builder.Build();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

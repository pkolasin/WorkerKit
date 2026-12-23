using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WorkerKit.Hosting.AspNetCore.Tests;

public sealed class HealthEndpointsTests
{
    [Fact]
    public async Task Default_SummaryOnly_omits_entries_and_sets_headers()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddHealthChecks()
            .AddCheck("db", () => HealthCheckResult.Healthy("connected"), tags: ["live", "ready"]);

        var app = builder.Build();
        app.MapWorkerKitHealth();

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };
            var response = await client.GetAsync("/health");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
            Assert.True(response.Headers.CacheControl?.NoStore);

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
            Assert.True(doc.RootElement.TryGetProperty("instance", out _));
            Assert.True(doc.RootElement.TryGetProperty("version", out _));
            Assert.False(doc.RootElement.TryGetProperty("entries", out _));
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task Detailed_via_AllowDetailed_returns_redacted_entries_while_default_stays_summary()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];
        const string secret = "top-secret-db-token-7890";

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Password"] = secret,
        });
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddHealthChecks()
            .AddCheck("idp-db", () => HealthCheckResult.Healthy(
                $"Connected with {secret}",
                new Dictionary<string, object> { ["conn"] = $"pwd={secret}" }));

        var app = builder.Build();
        app.MapWorkerKitHealth(options =>
        {
            options.AllowDetailed = context => context.Request.Headers.ContainsKey("X-Health-Details");
        });

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };

            var summaryBody = await client.GetStringAsync("/health");
            using (var summaryDoc = JsonDocument.Parse(summaryBody))
            {
                Assert.False(summaryDoc.RootElement.TryGetProperty("entries", out _));
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
            request.Headers.Add("X-Health-Details", "1");
            var detailedResponse = await client.SendAsync(request);
            var detailedBody = await detailedResponse.Content.ReadAsStringAsync();

            Assert.DoesNotContain(secret, detailedBody, StringComparison.Ordinal);
            using var detailedDoc = JsonDocument.Parse(detailedBody);
            Assert.True(detailedDoc.RootElement.TryGetProperty("entries", out var entries));
            Assert.True(entries.TryGetProperty("idp-db", out _));
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task Status_codes_for_Degraded_and_Unhealthy_match_probe_semantics()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddHealthChecks()
            .AddCheck("liveness", () => HealthCheckResult.Degraded("slow"), tags: ["live"])
            .AddCheck("readiness", () => HealthCheckResult.Degraded("warming"), tags: ["ready"])
            .AddCheck("startup", () => HealthCheckResult.Degraded("initializing"), tags: ["startup"]);

        var app = builder.Build();
        app.MapWorkerKitHealth(options => options.MapStartup = true);

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };

            // /health and /health/live return 200 on Degraded.
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);

            // /health/ready and /health/startup return 503 on Degraded.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/startup")).StatusCode);
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task Health_endpoints_allow_anonymous_with_fallback_authorization_policy()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.Services.AddAuthentication("TestScheme")
            .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, RejectAuthHandler>("TestScheme", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder("TestScheme")
                .RequireAuthenticatedUser()
                .Build();
        });

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapWorkerKitHealth();
        app.MapGet("/protected", () => "secret");

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/protected")).StatusCode);
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task Late_custom_IConfigurationSource_overrides_Health_DetailMode_and_is_redacted()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];
        const string lateSecret = "encrypted-db-api-key-5555";

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);

        // Simulate late encrypted-DB IConfigurationSource added AFTER AddWorkerKitWebHost.
        ((IConfigurationBuilder)builder.Configuration).Add(new MemoryConfigurationSource
        {
            InitialData =
            [
                new KeyValuePair<string, string?>("Health:DetailMode", "Detailed"),
                new KeyValuePair<string, string?>("ExternalApi:ApiKey", lateSecret),
            ]
        });

        builder.Services.AddHealthChecks()
            .AddCheck("external-api", () => HealthCheckResult.Healthy($"Using {lateSecret}"));

        var app = builder.Build();
        app.MapWorkerKitHealth();

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };
            var body = await client.GetStringAsync("/health");

            Assert.DoesNotContain(lateSecret, body, StringComparison.Ordinal);
            using var doc = JsonDocument.Parse(body);
            Assert.True(doc.RootElement.TryGetProperty("entries", out var entries));
            Assert.True(entries.TryGetProperty("external-api", out _));
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    private sealed class RejectAuthHandler(
        Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : Microsoft.AspNetCore.Authentication.AuthenticationHandler<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.NoResult());
    }
}

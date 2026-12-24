using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace WorkerKit.Hosting.AspNetCore.Tests;

[Collection("Console")]
public sealed class WebModulesTests
{
    [Fact]
    public async Task AddWebModule_and_RegisterWorkerModule_share_catalog_and_are_idempotent()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--json", "--instance-dir", dir.Path];

        var first = new TrackingWebModule("idp", "Identity provider");
        var duplicate = new TrackingWebModule("IDP", "Duplicate casing");

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.AddWebModule(first);
        builder.AddWebModule(duplicate);
        builder.RegisterWorkerModule("ext-mod", "Extension module");

        var app = builder.Build();
        app.MapWebModules();

        Assert.Equal(1, first.ConfigureCalls);
        Assert.Equal(1, first.MapCalls);
        Assert.Equal(0, duplicate.ConfigureCalls);
        Assert.Equal(0, duplicate.MapCalls);

        var catalog = app.Services.GetRequiredService<IWorkerModuleCatalog>();
        Assert.Equal(2, catalog.Modules.Count);
        Assert.True(catalog.Contains("idp"));
        Assert.True(catalog.Contains("ext-mod"));

        var (exitCode, stdout, _) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());
        Assert.Equal(0, exitCode);
        using var doc = JsonDocument.Parse(stdout);
        var names = doc.RootElement.GetProperty("data").GetProperty("modules")
            .EnumerateArray()
            .Select(m => m.GetProperty("name").GetString()!)
            .ToArray();
        Assert.Equal(["idp", "ext-mod"], names);
    }

    [Fact]
    public async Task AddWebModule_maps_HTTP_endpoints_on_Kestrel()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["run", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.AddWebModule<PingModule>();

        var app = builder.Build();
        app.MapWebModules();

        var (baseAddress, cts, runTask) = await TestServerHelper.StartEphemeralAsync(app);
        try
        {
            using var client = new HttpClient { BaseAddress = baseAddress };
            var response = await client.GetAsync("/mod/ping");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("module-pong", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            await TestServerHelper.StopAsync(cts, runTask);
        }
    }

    [Fact]
    public async Task AddWebModule_copies_optional_module_metadata_to_modules_json()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--json", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.AddWebModule<MetadataWebModule>();
        builder.AddWebModule<PingModule>();

        var app = builder.Build();
        var (exitCode, stdout, _) = await TestServerHelper.CaptureConsoleAsync(() => app.RunWorkerKitAsync());

        Assert.Equal(0, exitCode);
        using var doc = JsonDocument.Parse(stdout);
        var modules = doc.RootElement.GetProperty("data").GetProperty("modules").EnumerateArray().ToArray();
        var metadata = modules.Single(m => m.GetProperty("name").GetString() == "metadata");
        Assert.Equal("3.0.1", metadata.GetProperty("version").GetString());
        Assert.Equal(["bff"], metadata.GetProperty("commandGroups").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(["bff-"], metadata.GetProperty("healthCheckPrefixes").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    private sealed class MetadataWebModule : IWebWorkerModule
    {
        public string Name => "metadata";
        public string? Version => "3.0.1";
        public IReadOnlyList<string>? CommandGroups => ["bff"];
        public IReadOnlyList<string>? HealthCheckPrefixes => ["bff-"];
        public void Configure(WebApplicationBuilder builder, WorkerCommands commands) { }
        public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
    }

    private sealed class TrackingWebModule(string name, string? description) : IWebWorkerModule
    {
        public string Name => name;
        public string? Description => description;
        public int ConfigureCalls { get; private set; }
        public int MapCalls { get; private set; }

        public void Configure(WebApplicationBuilder builder, WorkerCommands commands) => ConfigureCalls++;

        public void MapEndpoints(IEndpointRouteBuilder endpoints)
        {
            MapCalls++;
            endpoints.MapGet("/tracking-" + Name.ToLowerInvariant(), () => Name);
        }
    }

    private sealed class PingModule : IWebWorkerModule
    {
        public string Name => "ping";
        public string Description => "Ping endpoint module";
        public void Configure(WebApplicationBuilder builder, WorkerCommands commands) { }
        public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/mod/ping", () => "module-pong");
    }
}

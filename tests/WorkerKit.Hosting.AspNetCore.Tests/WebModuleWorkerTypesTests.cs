using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Hosting;

namespace WorkerKit.Hosting.AspNetCore.Tests;

public sealed class WebModuleWorkerTypesTests
{
    [Fact]
    public void AddWebModule_copies_worker_types_into_the_catalog()
    {
        using var dir = new TempInstanceDir();
        string[] args = ["modules", "--instance-dir", dir.Path];

        var builder = WorkerWebHost.CreateBuilder(args);
        builder.AddWorkerKitWebHost(args, options => options.OperatingSystemIntegration = false);
        builder.AddWebModule<TypedWebModule>();
        builder.AddWebModule<PlainWebModule>();

        var app = builder.Build();
        var catalog = app.Services.GetRequiredService<IWorkerModuleCatalog>();
        Assert.Equal(["tcp-listener"], catalog.Modules.Single(module => module.Name == "typed").WorkerTypes);
        Assert.Null(catalog.Modules.Single(module => module.Name == "plain-web").WorkerTypes);
    }

    private sealed class TypedWebModule : IWebWorkerModule
    {
        public string Name => "typed";
        public IReadOnlyList<string>? WorkerTypes => ["tcp-listener"];
        public void Configure(WebApplicationBuilder builder, WorkerCommands commands) { }
        public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
    }

    private sealed class PlainWebModule : IWebWorkerModule
    {
        public string Name => "plain-web";
        public void Configure(WebApplicationBuilder builder, WorkerCommands commands) { }
        public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
    }
}

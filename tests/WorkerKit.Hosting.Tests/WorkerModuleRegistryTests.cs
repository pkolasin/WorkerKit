using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerModuleRegistryTests
{
    [Fact]
    public void The_catalog_is_registered_and_empty_when_no_module_is_registered()
    {
        var root = Directory.CreateTempSubdirectory("wk-modules-empty").FullName;
        using var host = WorkerHostBuilder.Create([], contentRoot: root, environmentName: "Production").Build();

        var catalog = host.Services.GetRequiredService<IWorkerModuleCatalog>();

        Assert.Empty(catalog.Modules);
        Assert.False(catalog.Contains("missing"));
    }

    [Fact]
    public void The_application_catalog_is_visible_in_hosts_built_from_the_application()
    {
        var app = WorkerApp.CreateBuilder<WorkerModuleRegistryTests>([]);
        app.RegisterModule(new WorkerModuleDescriptor("idp", "Identity provider", "1.0", ["idp"], ["idp:"]));
        app.RegisterModule("billing");

        var builder = app.BuildHost(environmentName: "Production", operatingSystemIntegration: false);
        using var host = builder.Build();
        var catalog = host.Services.GetRequiredService<IWorkerModuleCatalog>();

        Assert.Equal(["idp", "billing"], catalog.Modules.Select(module => module.Name));
        Assert.Equal(["idp"], catalog.Modules[0].CommandGroups);
        Assert.Equal(["idp:"], catalog.Modules[0].HealthCheckPrefixes);
        Assert.True(catalog.Contains("IDP"));
    }

    [Fact]
    public void Duplicate_module_names_are_skipped_ignoring_case()
    {
        var app = WorkerApp.CreateBuilder<WorkerModuleRegistryTests>([]);
        app.RegisterModule("idp", "first");
        app.RegisterModule(new WorkerModuleDescriptor("IDP", "second"));

        var builder = app.BuildHost(environmentName: "Production", operatingSystemIntegration: false);
        using var host = builder.Build();
        var catalog = host.Services.GetRequiredService<IWorkerModuleCatalog>();

        var module = Assert.Single(catalog.Modules);
        Assert.Equal("first", module.Description);
    }

    [Fact]
    public void AddModule_skips_configure_on_the_second_registration()
    {
        var app = WorkerApp.CreateBuilder<WorkerModuleRegistryTests>([]);
        CountingModule.Configured = 0;

        app.AddModule<CountingModule>();
        app.AddModule(new CountingModule("COUNTING"));
        app.AddModule(new OtherModule());

        Assert.Equal(1, CountingModule.Configured);
        Assert.Equal(1, OtherModule.Configured);

        var builder = app.BuildHost(environmentName: "Production", operatingSystemIntegration: false);
        using var host = builder.Build();
        var catalog = host.Services.GetRequiredService<IWorkerModuleCatalog>();
        Assert.Equal(["counting", "other"], catalog.Modules.Select(module => module.Name));
        Assert.Equal("Counts.", catalog.Modules[0].Description);
    }

    [Fact]
    public void RegisterWorkerModule_works_before_and_after_AddWorkerKit()
    {
        var before = Host.CreateApplicationBuilder();
        before.RegisterWorkerModule("early", "Early.");
        before.RegisterWorkerModule(new WorkerModuleDescriptor("shared", "From builder."));
        before.AddWorkerKit([]);
        before.RegisterWorkerModule("late");
        before.RegisterWorkerModule("EARLY");
        using var beforeHost = before.Build();
        var beforeCatalog = beforeHost.Services.GetRequiredService<IWorkerModuleCatalog>();
        Assert.Equal(["early", "shared", "late"], beforeCatalog.Modules.Select(module => module.Name));
        Assert.Equal("Early.", beforeCatalog.Modules[0].Description);

        var after = Host.CreateApplicationBuilder();
        after.AddWorkerKit([]);
        after.RegisterWorkerModule("late");
        using var afterHost = after.Build();
        Assert.Equal(["late"], afterHost.Services.GetRequiredService<IWorkerModuleCatalog>().Modules.Select(module => module.Name));
    }

    [Fact]
    public async Task Modules_registered_on_the_application_and_on_a_custom_host_builder_are_merged()
    {
        Seen = null;
        var app = WorkerApp.CreateBuilder<WorkerModuleRegistryTests>(["check-config"]);
        app.RegisterModule("app-module");
        app.ConfigureHost(builder =>
        {
            Seen = builder.Services.Where(d => d.ServiceType == typeof(IWorkerModuleCatalog)).Select(d => d.ImplementationInstance).OfType<IWorkerModuleCatalog>().Single().Modules.Select(module => module.Name).ToArray();
        });
        app.UseHostBuilder<HostApplicationBuilder, IHost>(
            args =>
            {
                var builder = Host.CreateApplicationBuilder(args);
                builder.RegisterWorkerModule("builder-module");
                return builder;
            },
            builder => builder.Build());

        var code = await app.RunAsync();

        Assert.Equal(0, code);
        Assert.NotNull(Seen);
        Assert.Equal(["app-module", "builder-module"], Seen);
    }

    [Fact]
    public void A_descriptor_rejects_a_blank_name()
    {
        Assert.Throws<ArgumentException>(() => new WorkerModuleDescriptor(" "));
        Assert.Throws<ArgumentException>(() => new WorkerModuleDescriptor("ok") { Name = "" });
        var app = WorkerApp.CreateBuilder<WorkerModuleRegistryTests>([]);
        Assert.Throws<ArgumentNullException>(() => app.RegisterModule((WorkerModuleDescriptor)null!));
        Assert.Throws<ArgumentNullException>(() => app.AddModule(null!));
    }

    private static string[]? Seen { get; set; }

    private sealed class CountingModule : IWorkerModule
    {
        private readonly string _name;

        public CountingModule()
            : this("counting")
        {
        }

        public CountingModule(string name) => _name = name;
        public static int Configured { get; set; }

        public string Name => _name;

        public string? Description => "Counts.";

        public void Configure(WorkerAppBuilder app) => Configured++;
    }

    private sealed class OtherModule : IWorkerModule
    {
        public static int Configured { get; set; }

        public string Name => "other";

        public void Configure(WorkerAppBuilder app) => Configured++;
    }

    [Fact]
    public void AddModule_copies_optional_module_metadata_to_the_descriptor()
    {
        var app = WorkerApp.CreateBuilder<WorkerModuleRegistryTests>([]);
        app.AddModule(new MetadataModule());
        app.AddModule(new OtherModule());

        var builder = app.BuildHost(environmentName: "Production", operatingSystemIntegration: false);
        using var host = builder.Build();
        var catalog = host.Services.GetRequiredService<IWorkerModuleCatalog>();

        var metadata = catalog.Modules.Single(module => module.Name == "metadata");
        Assert.Equal("2.1.0", metadata.Version);
        Assert.Equal(["idp", "idp-admin"], metadata.CommandGroups);
        Assert.Equal(["idp-"], metadata.HealthCheckPrefixes);

        var plain = catalog.Modules.Single(module => module.Name == "other");
        Assert.Null(plain.Version);
        Assert.Null(plain.CommandGroups);
        Assert.Null(plain.HealthCheckPrefixes);
    }

    private sealed class MetadataModule : IWorkerModule
    {
        public string Name => "metadata";

        public string? Version => "2.1.0";

        public IReadOnlyList<string>? CommandGroups => ["idp", "idp-admin"];

        public IReadOnlyList<string>? HealthCheckPrefixes => ["idp-"];

        public void Configure(WorkerAppBuilder app)
        {
        }
    }
}

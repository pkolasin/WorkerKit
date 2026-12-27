using WorkerKit.Hosting.Cli;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Hosting.DependencyInjection;
using WorkerKit.Hosting.Workers;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class ModuleWorkerTypesTests
{
    [Fact]
    public void AddModule_copies_worker_types_into_the_catalog()
    {
        var app = WorkerApp.CreateBuilder<ModuleWorkerTypesTests>([]);
        app.AddModule(new ListenerModule());
        app.AddModule(new PlainModule());

        var builder = app.BuildHost(environmentName: "Production", operatingSystemIntegration: false);
        using var host = builder.Build();
        var catalog = host.Services.GetRequiredService<IWorkerModuleCatalog>();

        var listener = catalog.Modules.Single(module => module.Name == "listeners");
        Assert.Equal(["tcp-listener", "serial-reader"], listener.WorkerTypes);

        var plain = catalog.Modules.Single(module => module.Name == "plain");
        Assert.Null(plain.WorkerTypes);
    }

    [Fact]
    public void Descriptor_keeps_the_previous_constructor_and_deconstruction()
    {
        var previous = new WorkerModuleDescriptor("idp", "Identity provider", "1.2.0", ["idp"], ["idp:"]);
        Assert.Null(previous.WorkerTypes);

        var (name, description, version, groups, prefixes) = previous;
        Assert.Equal("idp", name);
        Assert.Equal("Identity provider", description);
        Assert.Equal("1.2.0", version);
        Assert.Equal(["idp"], groups);
        Assert.Equal(["idp:"], prefixes);

        var extended = new WorkerModuleDescriptor("listeners", WorkerTypes: ["tcp-listener"]);
        Assert.Equal(["tcp-listener"], extended.WorkerTypes);
    }

    [Fact]
    public async Task Modules_text_and_json_include_worker_types_only_when_present()
    {
        await using var tester = WorkerAppTester.Create<ModuleWorkerTypesTests>()
            .ConfigureApp(app =>
            {
                app.AddModule(new ListenerModule());
                app.AddModule(new PlainModule());
            })
            .Build();

        var text = await tester.RunCommandAsync("modules");
        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("Worker types: tcp-listener, serial-reader", text.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("Worker types: \n", text.StandardOutput, StringComparison.Ordinal);

        var json = await tester.RunCommandAsync("modules", "--json");
        Assert.Equal(ExitCodes.Success, json.ExitCode);
        using var document = JsonDocument.Parse(json.StandardOutput);
        var modules = document.RootElement.GetProperty("data").GetProperty("modules").EnumerateArray().ToArray();
        var listener = modules.Single(module => module.GetProperty("name").GetString() == "listeners");
        Assert.Equal(
            ["tcp-listener", "serial-reader"],
            listener.GetProperty("workerTypes").EnumerateArray().Select(item => item.GetString()!).ToArray());

        var plain = modules.Single(module => module.GetProperty("name").GetString() == "plain");
        Assert.Equal(JsonValueKind.Array, plain.GetProperty("workerTypes").ValueKind);
        Assert.Equal(0, plain.GetProperty("workerTypes").GetArrayLength());
        Assert.DoesNotContain("Worker types:", SliceModule(text.StandardOutput, "plain"), StringComparison.Ordinal);
    }

    [Fact]
    public void Multiple_modules_register_worker_types_into_the_shared_registry_and_report_them()
    {
        var app = WorkerApp.CreateBuilder<ModuleWorkerTypesTests>([]);
        app.AddModule(new ListenerModule());
        app.AddModule(new QueueModule());

        var builder = app.BuildHost(environmentName: "Production", operatingSystemIntegration: false);
        using var host = builder.Build();

        var catalog = host.Services.GetRequiredService<IWorkerModuleCatalog>();
        Assert.Equal(["tcp-listener", "serial-reader"], catalog.Modules.Single(module => module.Name == "listeners").WorkerTypes);
        Assert.Equal(["queue-drain"], catalog.Modules.Single(module => module.Name == "queues").WorkerTypes);

        var registry = host.Services.GetRequiredService<WorkerTypeRegistry>();
        Assert.True(registry.Contains("tcp-listener"));
        Assert.True(registry.Contains("serial-reader"));
        Assert.True(registry.Contains("queue-drain"));
        Assert.Equal(3, registry.TypeNames.Count);
    }

    private static string SliceModule(string output, string name)
    {
        var start = output.IndexOf("  " + name, StringComparison.Ordinal);
        if (start < 0)
        {
            return "";
        }

        var next = output.IndexOf("\n  ", start + 1, StringComparison.Ordinal);
        return next < 0 ? output[start..] : output[start..next];
    }

    private sealed class ListenerModule : IWorkerModule
    {
        public string Name => "listeners";

        public IReadOnlyList<string>? WorkerTypes => ["tcp-listener", "serial-reader"];

        public void Configure(WorkerAppBuilder app)
        {
            app.ConfigureHost(builder => builder.Services.AddConfiguredWorkers(builder.Configuration, types =>
            {
                types.Add("tcp-listener", context => new NamedContinuousWorker(context));
                types.Add("serial-reader", context => new NamedContinuousWorker(context));
            }));
        }
    }

    private sealed class QueueModule : IWorkerModule
    {
        public string Name => "queues";

        public IReadOnlyList<string>? WorkerTypes => ["queue-drain"];

        public void Configure(WorkerAppBuilder app)
        {
            app.ConfigureHost(builder => builder.Services.AddConfiguredWorkers(builder.Configuration, types =>
            {
                types.Add("queue-drain", context => new NamedContinuousWorker(context));
            }));
        }
    }

    private sealed class PlainModule : IWorkerModule
    {
        public string Name => "plain";

        public void Configure(WorkerAppBuilder app)
        {
        }
    }

    private sealed class NamedContinuousWorker(ConfiguredWorkerContext context)
        : ContinuousWorker(context.Services.GetRequiredService<WorkerContext>(), context.Name)
    {
        protected override Task RunAsync(CancellationToken cancellationToken)
            => Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}

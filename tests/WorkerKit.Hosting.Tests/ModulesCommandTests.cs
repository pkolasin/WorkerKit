using System.Text.Json;
using WorkerKit.Hosting.Cli;
using WorkerKit.Testing;

namespace WorkerKit.Hosting.Tests;

public sealed class ModulesCommandTests
{
    [Fact]
    public async Task Modules_reports_when_no_module_is_registered()
    {
        await using var tester = WorkerAppTester.Create<ModulesCommandTests>().Build();

        var result = await tester.RunCommandAsync("modules");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("No modules are registered.", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Modules_json_returns_an_empty_array_when_no_module_is_registered()
    {
        await using var tester = WorkerAppTester.Create<ModulesCommandTests>().Build();

        var result = await tester.RunCommandAsync("modules", "--json");
        var json = result.ReadJson();

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.True(json.Ok);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var modules = document.RootElement.GetProperty("data").GetProperty("modules");
        Assert.Equal(JsonValueKind.Array, modules.ValueKind);
        Assert.Equal(0, modules.GetArrayLength());
    }

    [Fact]
    public async Task Modules_lists_registered_modules()
    {
        await using var tester = WorkerAppTester.Create<ModulesCommandTests>()
            .ConfigureApp(app =>
            {
                app.RegisterModule(new WorkerModuleDescriptor("idp", "Identity provider", "1.2.0", ["idp"], ["idp:"]));
                app.RegisterModule("billing", "Billing.");
            })
            .Build();

        var result = await tester.RunCommandAsync("modules");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Registered modules:", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("idp 1.2.0", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("Description: Identity provider", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("Command groups: idp", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("Health check prefixes: idp:", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("billing", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Modules_json_lists_registered_modules()
    {
        await using var tester = WorkerAppTester.Create<ModulesCommandTests>()
            .ConfigureApp(app => app.RegisterModule(new WorkerModuleDescriptor("idp", "Identity provider", "1.2.0", ["idp"], ["idp:"])))
            .Build();

        var result = await tester.RunCommandAsync("modules", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.True(document.RootElement.GetProperty("ok").GetBoolean());
        var module = Assert.Single(document.RootElement.GetProperty("data").GetProperty("modules").EnumerateArray());
        Assert.Equal("idp", module.GetProperty("name").GetString());
        Assert.Equal("Identity provider", module.GetProperty("description").GetString());
        Assert.Equal("1.2.0", module.GetProperty("version").GetString());
        Assert.Equal("idp", Assert.Single(module.GetProperty("commandGroups").EnumerateArray()).GetString());
        Assert.Equal("idp:", Assert.Single(module.GetProperty("healthCheckPrefixes").EnumerateArray()).GetString());
        Assert.DoesNotContain("Registered modules:", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Modules_is_listed_in_help_and_reserved_at_the_root()
    {
        var commands = WorkerCommands.Create([]);
        var help = commands.Parse(["help"]);
        Assert.Contains(commands.Build().Subcommands, command => command.Name == "modules");
        Assert.NotNull(help);

        var group = Assert.Throws<InvalidOperationException>(() => WorkerCommands.Create([]).AddGroup("modules", _ => { }));
        Assert.Contains("built-in", group.Message, StringComparison.Ordinal);
        await Task.CompletedTask;
    }
}

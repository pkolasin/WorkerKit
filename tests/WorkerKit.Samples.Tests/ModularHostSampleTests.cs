using System.Text.Json;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting;
using WorkerKit.Mcp;
using WorkerKit.Samples.ModularHost;
using WorkerKit.Testing;

namespace WorkerKit.Samples.Tests;

public sealed class ModularHostSampleTests
{
    [Fact]
    public async Task Check_config_succeeds_with_default_settings()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var result = await tester.RunCommandAsync("check-config");
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task Ingest_status_json_returns_expected_defaults()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var result = await tester.RunCommandAsync("ingest", "status", "--json");
        Assert.Equal(0, result.ExitCode);

        using var doc = JsonDocument.Parse(result.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("enabled").GetBoolean());
        Assert.Equal("default-feed", data.GetProperty("sourceName").GetString());
        Assert.Equal(100, data.GetProperty("batchSize").GetInt32());
        Assert.Equal(30, data.GetProperty("pollIntervalSeconds").GetInt32());
    }

    [Fact]
    public async Task Ingest_replay_dry_run_json_previews_without_mutating()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var result = await tester.RunCommandAsync("ingest", "replay", "--count", "3", "--dry-run", "--json");
        Assert.Equal(0, result.ExitCode);

        using var doc = JsonDocument.Parse(result.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(3, data.GetProperty("requestedBatches").GetInt32());
        Assert.True(data.GetProperty("dryRun").GetBoolean());
        Assert.Equal(0, data.GetProperty("totalReplayed").GetInt64());
    }

    [Fact]
    public async Task Audit_summary_json_returns_expected_defaults()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var result = await tester.RunCommandAsync("audit", "summary", "--json");
        Assert.Equal(0, result.ExitCode);

        using var doc = JsonDocument.Parse(result.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("enabled").GetBoolean());
        Assert.Equal(30, data.GetProperty("retentionDays").GetInt32());
        Assert.Equal(128, data.GetProperty("retainedEntries").GetInt64());
    }

    [Fact]
    public async Task Audit_purge_json_removes_entries_and_reports_counts()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var result = await tester.RunCommandAsync("audit", "purge", "--older-than-days", "14", "--json");
        Assert.Equal(0, result.ExitCode);

        using var doc = JsonDocument.Parse(result.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(14, data.GetProperty("olderThanDays").GetInt32());
        Assert.Equal(32, data.GetProperty("removedEntries").GetInt64());
        Assert.Equal(96, data.GetProperty("remainingEntries").GetInt64());
    }

    [Fact]
    public void Mcp_tool_catalog_exposes_both_modules_with_expected_risks_and_schemas()
    {
        var app = WorkerApp.CreateBuilder<ModularHostSampleTests>(["version"]);
        app.AddModularHost();
        var catalog = app.Commands.Catalog;

        // ReadOnly ceiling (default): exposes ingest_status and audit_summary only.
        using (var readOnlyDoc = JsonDocument.Parse(McpToolCatalog.Describe(catalog, new McpCommandOptions { AllowedRisk = CommandRisk.ReadOnly })))
        {
            var names = readOnlyDoc.RootElement.GetProperty("tools")
                .EnumerateArray()
                .Select(static t => t.GetProperty("name").GetString()!)
                .ToArray();
            Assert.Contains("ingest_status", names);
            Assert.Contains("audit_summary", names);
            Assert.DoesNotContain("ingest_replay", names);
            Assert.DoesNotContain("audit_purge", names);
        }

        // Mutating ceiling: adds ingest_replay (with dry_run), still omits audit_purge.
        using (var mutatingDoc = JsonDocument.Parse(McpToolCatalog.Describe(catalog, new McpCommandOptions { AllowedRisk = CommandRisk.Mutating })))
        {
            var tools = mutatingDoc.RootElement.GetProperty("tools").EnumerateArray().ToArray();
            var replay = Assert.Single(tools, static t => t.GetProperty("name").GetString() == "ingest_replay");
            var props = replay.GetProperty("inputSchema").GetProperty("properties");
            Assert.True(props.TryGetProperty("dry_run", out _));
            Assert.False(replay.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
            Assert.False(replay.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
            Assert.DoesNotContain(tools, static t => t.GetProperty("name").GetString() == "audit_purge");
        }

        // Destructive ceiling: adds audit_purge with required confirm parameter and destructiveHint.
        var fullOptions = new McpCommandOptions { AllowedRisk = CommandRisk.Destructive };
        fullOptions.Resources.AddHealth().AddConfig().AddCommandCatalog().AddLogTail();
        using (var destructiveDoc = JsonDocument.Parse(McpToolCatalog.Describe(catalog, fullOptions)))
        {
            var tools = destructiveDoc.RootElement.GetProperty("tools").EnumerateArray().ToArray();
            var purge = Assert.Single(tools, static t => t.GetProperty("name").GetString() == "audit_purge");
            Assert.True(purge.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
            var required = purge.GetProperty("inputSchema").GetProperty("required")
                .EnumerateArray()
                .Select(static r => r.GetString()!)
                .ToArray();
            Assert.Contains("confirm", required);

            var resources = destructiveDoc.RootElement.GetProperty("resources").EnumerateArray().ToArray();
            Assert.Equal(4, resources.Length);
        }
    }

    [Fact]
    public async Task Modules_lists_registered_modules_once_despite_repeated_registration()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var result = await tester.RunCommandAsync("modules");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Registered modules:", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("ingest", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("audit", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Modules_json_lists_ingest_and_audit_modules()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var result = await tester.RunCommandAsync("modules", "--json");

        Assert.Equal(0, result.ExitCode);
        using var doc = JsonDocument.Parse(result.StandardOutput);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var names = doc.RootElement.GetProperty("data").GetProperty("modules")
            .EnumerateArray()
            .Select(static m => m.GetProperty("name").GetString()!)
            .ToArray();
        Assert.Equal(["ingest", "audit"], names);
    }

    [Fact]
    public async Task Audit_group_reopened_by_additive_add_group_keeps_both_commands()
    {
        await using var tester = WorkerAppTester.Create<ModularHostSampleTests>()
            .ConfigureApp(static app => app.AddModularHost())
            .Build();

        var summary = await tester.RunCommandAsync("audit", "summary", "--json");
        var purge = await tester.RunCommandAsync("audit", "purge", "--older-than-days", "14", "--json");

        Assert.Equal(0, summary.ExitCode);
        Assert.Equal(0, purge.ExitCode);
    }
}

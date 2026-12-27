using System.Text.Json;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting;

namespace WorkerKit.Mcp.Tests;

public sealed class WorkerControlMcpTests
{
    [Fact]
    public void Worker_control_tools_are_hidden_by_default_and_exposed_as_destructive_when_opted_in()
    {
        var commands = WorkerCommands.Create([]);

        // Even with AllowedRisk = Destructive, control tools stay hidden unless ExposeWorkerControlTools = true
        var hiddenJson = McpToolCatalog.DescribeTools(commands.Catalog, new McpCommandOptions
        {
            AllowedRisk = CommandRisk.Destructive,
            ExposeWorkerControlTools = false,
        });
        using (var doc = JsonDocument.Parse(hiddenJson))
        {
            var names = doc.RootElement.GetProperty("tools").EnumerateArray()
                .Select(t => t.GetProperty("name").GetString()!)
                .ToList();
            Assert.Contains("workers", names);
            Assert.DoesNotContain("workers_restart", names);
            Assert.DoesNotContain("workers_pause", names);
            Assert.DoesNotContain("workers_resume", names);
            Assert.DoesNotContain("workers_stop", names);
            Assert.DoesNotContain("workers_start", names);
        }

        // With ExposeWorkerControlTools = true + AllowedRisk = Destructive, all 5 appear with destructiveHint and confirm
        var exposedJson = McpToolCatalog.DescribeTools(commands.Catalog, new McpCommandOptions
        {
            AllowedRisk = CommandRisk.Destructive,
            ExposeWorkerControlTools = true,
        });
        using (var doc = JsonDocument.Parse(exposedJson))
        {
            var tools = doc.RootElement.GetProperty("tools").EnumerateArray()
                .ToDictionary(t => t.GetProperty("name").GetString()!);
            foreach (var toolName in new[] { "workers_restart", "workers_pause", "workers_resume", "workers_stop", "workers_start" })
            {
                Assert.True(tools.ContainsKey(toolName), $"Missing tool {toolName}");
                var tool = tools[toolName];
                Assert.True(tool.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
                var required = tool.GetProperty("inputSchema").GetProperty("required").EnumerateArray()
                    .Select(e => e.GetString()).ToList();
                Assert.Contains("name", required);
                Assert.Contains("confirm", required);
            }
        }
    }
}

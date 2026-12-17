using ExampleHost.Composition;
using WorkerKit.Mcp;
using WorkerKit.Testing;

namespace ExampleHost.Tests;

public sealed class McpCatalogTests
{
    private const string Regenerate =
        "Set WORKERKIT_UPDATE_CLI_DOC=1 and rerun Mcp_tool_catalog_is_up_to_date.";

    [Fact]
    public void Mcp_tool_catalog_is_up_to_date()
    {
        var options = new McpCommandOptions();
        ExampleConnectorExtensions.ConfigureMcp(options);
        var json = McpToolCatalog.Describe(HostCommands.Create([]).Catalog, options);
        CliReference.AssertUpToDate(RepoPaths.RepoFile("doc/mcp-tools.json"), json, Regenerate, update: false);
    }
}
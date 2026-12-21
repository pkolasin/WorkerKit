using System.Reflection;
using WorkerKit.Mcp;

namespace WorkerKit.Hosting.Tests;

public sealed class AotCompatibilityContractTests
{
    [Theory]
    [InlineData(typeof(WorkerKit.Abstractions.Queues.IWorkQueue<>), "src/WorkerKit.Abstractions/WorkerKit.Abstractions.csproj")]
    [InlineData(typeof(WorkerKit.Hosting.Workers.PeriodicWorker), "src/WorkerKit.Hosting/WorkerKit.Hosting.csproj")]
    [InlineData(typeof(McpCommandOptions), "src/WorkerKit.Mcp/WorkerKit.Mcp.csproj")]
    [InlineData(typeof(WorkerKit.Testing.WorkerAppTester), "src/WorkerKit.Testing/WorkerKit.Testing.csproj")]
    [InlineData(typeof(WorkerKit.Sql.WorkerKitSql), "src/WorkerKit.Sql/WorkerKit.Sql.csproj")]
    [InlineData(typeof(WorkerKit.Sql.PostgreSql.PostgreSqlDialect), "src/WorkerKit.Sql.PostgreSql/WorkerKit.Sql.PostgreSql.csproj")]
    [InlineData(typeof(WorkerKit.Sql.Sqlite.SqliteDialect), "src/WorkerKit.Sql.Sqlite/WorkerKit.Sql.Sqlite.csproj")]
    public void Aot_tier_assembly_declares_trimming_and_aot_metadata(Type marker, string projectPath)
    {
        var assembly = marker.Assembly;
        AssertMetadata(assembly, "IsTrimmable", "True");

        var aot = Metadata(assembly, "IsAotCompatible");
        if (aot is not null)
        {
            Assert.Equal("True", aot);
        }

        var project = File.ReadAllText(RepoPaths.RepoFile(projectPath));
        Assert.Contains("<IsAotCompatible>true</IsAotCompatible>", project, StringComparison.Ordinal);
    }

    private static void AssertMetadata(Assembly assembly, string key, string value)
    {
        var match = Metadata(assembly, key);
        Assert.NotNull(match);
        Assert.Equal(value, match);
    }

    private static string? Metadata(Assembly assembly, string key) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == key)
            ?.Value;
}

using System.Xml.Linq;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;

namespace WorkerKit.Aspire.Tests;

public sealed class AspireAppHostModelTests
{
    [Fact]
    public async Task AppHost_model_runs_both_workers_with_instance_args()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.WorkerKit_Samples_AspireAppHost>();
        using var app = builder.Build();

        var projects = builder.Resources.OfType<ProjectResource>().ToList();
        var example = Assert.Single(projects, resource => resource.Name == "example-host");
        var outbound = Assert.Single(projects, resource => resource.Name == "outbound-worker");

        await AssertArgs(example, builder.ExecutionContext, "run", "--instance", "aspire-demo");
        await AssertArgs(outbound, builder.ExecutionContext, "run", "--instance", "aspire-outbound");
        await AssertEnvironmentSuffix(example, builder.ExecutionContext, "WORKERKITEXAMPLE_INSTANCES_ROOT");
        await AssertEnvironmentSuffix(outbound, builder.ExecutionContext, "WORKERKITOUTBOUND_INSTANCES_ROOT");
    }

    [Fact]
    public void Published_packages_do_not_reference_aspire()
    {
        var root = FindRepositoryRoot();
        string[] projects =
        [
            "src/WorkerKit.Abstractions/WorkerKit.Abstractions.csproj",
            "src/WorkerKit.Hosting/WorkerKit.Hosting.csproj",
            "src/WorkerKit.Logging.Serilog/WorkerKit.Logging.Serilog.csproj",
            "src/WorkerKit.Mcp/WorkerKit.Mcp.csproj",
            "src/WorkerKit.Soap/WorkerKit.Soap.csproj",
            "src/WorkerKit.Sql/WorkerKit.Sql.csproj",
            "src/WorkerKit.Sql.PostgreSql/WorkerKit.Sql.PostgreSql.csproj",
            "src/WorkerKit.Sql.Sqlite/WorkerKit.Sql.Sqlite.csproj",
            "src/WorkerKit.Sql.SqlServer/WorkerKit.Sql.SqlServer.csproj",
            "src/WorkerKit.Testing/WorkerKit.Testing.csproj",
            "src/WorkerKit.Templates/WorkerKit.Templates.csproj",
        ];

        foreach (var relative in projects)
        {
            var document = XDocument.Load(Path.Combine(root, relative));
            var references = document.Descendants()
                .Where(element => element.Name.LocalName is "PackageReference" or "ProjectReference")
                .Select(element => (string?)element.Attribute("Include") ?? "")
                .ToList();
            Assert.DoesNotContain(
                references,
                reference => reference.Contains("Aspire", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static async Task AssertArgs(IResource resource, DistributedApplicationExecutionContext execution, params string[] expected)
    {
        var result = await ExecutionConfigurationBuilder.Create(resource)
            .WithArgumentsConfig()
            .BuildAsync(execution);
        Assert.Null(result.Exception);
        var rendered = result.Arguments.Select(arg => arg.Value).ToList();
        var start = 0;
        while (start <= rendered.Count - expected.Length)
        {
            if (expected.Select((value, index) => rendered[start + index] == value).All(match => match))
            {
                return;
            }

            start++;
        }

        Assert.Fail($"Expected {string.Join(' ', expected)} in [{string.Join(", ", rendered)}].");
    }

    private static async Task AssertEnvironmentSuffix(
        IResource resource,
        DistributedApplicationExecutionContext execution,
        string name)
    {
        var result = await ExecutionConfigurationBuilder.Create(resource)
            .WithEnvironmentVariablesConfig()
            .BuildAsync(execution);
        Assert.Null(result.Exception);
        var variables = result.EnvironmentVariables.ToDictionary(
            pair => pair.Key,
            pair => pair.Value?.ToString(),
            StringComparer.Ordinal);
        Assert.True(variables.TryGetValue(name, out var value), string.Join(", ", variables.Keys));
        Assert.NotNull(value);
        Assert.EndsWith(
            Path.Combine("WorkerKit", "aspire-instances"),
            value,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WorkerKit.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not find WorkerKit.sln from the test output directory.");
    }
}

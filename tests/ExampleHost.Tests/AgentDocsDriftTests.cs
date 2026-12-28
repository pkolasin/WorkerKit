using WorkerKit.Testing;

namespace ExampleHost.Tests;

/// <summary>Keeps the generated agent reference and the mirrored Agent Skill copies in sync.</summary>
public sealed class AgentDocsDriftTests
{
    private const string RegenerateLlmsFull =
        "set WORKERKIT_UPDATE_LLMS_FULL=1 and run: dotnet test tests/ExampleHost.Tests/ExampleHost.Tests.csproj --filter Llms_full_reference_is_up_to_date";

    [Fact]
    public void Llms_full_reference_is_up_to_date()
    {
        var root = Path.GetDirectoryName(RepoPaths.RepoFile("WorkerKit.sln"))!;
        var generated = LlmsFullGenerator.Generate(root);
        var update = string.Equals(Environment.GetEnvironmentVariable("WORKERKIT_UPDATE_LLMS_FULL"), "1", StringComparison.Ordinal);
        CliReference.AssertUpToDate(Path.Combine(root, "llms-full.txt"), generated, RegenerateLlmsFull, update);
    }

    [Fact]
    public void Agent_skill_copies_are_identical()
    {
        var expected = File.ReadAllBytes(RepoPaths.RepoFile("skills/workerkit-connector/SKILL.md"));
        foreach (var copy in new[]
        {
            ".agents/skills/workerkit-connector/SKILL.md",
            "src/WorkerKit.Templates/content/workerkit-connector/.agents/skills/workerkit-connector/SKILL.md",
        })
        {
            var path = RepoPaths.RepoFile(copy);
            Assert.True(File.Exists(path), "Missing " + copy);
            Assert.True(expected.AsSpan().SequenceEqual(File.ReadAllBytes(path)), copy + " differs from skills/workerkit-connector/SKILL.md");
        }
    }
}

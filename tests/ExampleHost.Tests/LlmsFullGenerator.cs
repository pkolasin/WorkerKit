using System.Text;
using System.Text.RegularExpressions;

namespace ExampleHost.Tests;

/// <summary>
/// Builds <c>llms-full.txt</c> from the repository README, the guides under <c>doc/</c>,
/// the NuGet package READMEs, and the connector Agent Skill. The output is deterministic:
/// fixed section order, LF line endings, relative links rewritten to GitHub URLs.
/// </summary>
internal static partial class LlmsFullGenerator
{
    private const string BlobBase = "https://github.com/pkolasin/WorkerKit/blob/main/";
    private const string TreeBase = "https://github.com/pkolasin/WorkerKit/tree/main/";

    private const string Header =
        "# WorkerKit full reference\n" +
        "\n" +
        "> Complete technical reference for LLM and coding agents. The short index is [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt).\n" +
        "\n" +
        "This file concatenates the repository README, the guides under doc/, the NuGet package READMEs, and the connector Agent Skill as they exist on main. Relative links are rewritten to GitHub URLs.\n";

    private static readonly string[] Guides =
    [
        "doc/continuous-workers.md",
        "doc/pipeline-and-control.md",
        "doc/cli.md",
        "doc/http-client.md",
        "doc/aot.md",
        "doc/logging.md",
        "doc/deploy.md",
        "doc/aspnetcore.md",
        "doc/aspire.md",
        "doc/spectre.md",
    ];

    private static readonly string[] Packages =
    [
        "WorkerKit.Hosting",
        "WorkerKit.Abstractions",
        "WorkerKit.Hosting.AspNetCore",
        "WorkerKit.Logging.Serilog",
        "WorkerKit.Mcp",
        "WorkerKit.Sql",
        "WorkerKit.Sql.PostgreSql",
        "WorkerKit.Sql.Sqlite",
        "WorkerKit.Sql.SqlServer",
        "WorkerKit.Soap",
        "WorkerKit.Testing",
        "WorkerKit.Templates",
    ];

    [GeneratedRegex(@"\[([^\]]*)\]\(([^)\s]+)\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^[a-z]+:")]
    private static partial Regex SchemePattern();

    [GeneratedRegex(@"\A---\n.*?\n---\n", RegexOptions.Singleline)]
    private static partial Regex FrontMatterPattern();

    /// <summary>Generates the full text of <c>llms-full.txt</c> for the repository at <paramref name="repoRoot"/>.</summary>
    public static string Generate(string repoRoot)
    {
        var sections = new List<(string Path, string Directory)> { ("README.md", "") };
        foreach (var guide in Guides)
        {
            sections.Add((guide, "doc"));
        }

        foreach (var package in Packages)
        {
            sections.Add(("src/" + package + "/README.md", "src/" + package));
        }

        sections.Add(("skills/workerkit-connector/SKILL.md", "skills/workerkit-connector"));

        var builder = new StringBuilder(Header);
        foreach (var (path, directory) in sections)
        {
            var text = File.ReadAllText(Path.Combine(repoRoot, path)).ReplaceLineEndings("\n");
            if (path.EndsWith("SKILL.md", StringComparison.Ordinal))
            {
                text = "# Connector Agent Skill\n" + FrontMatterPattern().Replace(text, "");
            }

            if (path.StartsWith("src/", StringComparison.Ordinal))
            {
                var index = text.IndexOf("# ", StringComparison.Ordinal);
                if (index >= 0)
                {
                    text = text[..index] + "# Package " + text[(index + 2)..];
                }
            }

            var body = Demote(Absolutize(text, directory, repoRoot)).Trim();
            builder.Append("\n\n---\n\n<!-- source: ").Append(path).Append(" -->\n\n").Append(body).Append('\n');
        }

        return builder.ToString();
    }

    private static string Absolutize(string text, string sourceDirectory, string repoRoot) =>
        LinkPattern().Replace(text, match =>
        {
            var label = match.Groups[1].Value;
            var url = match.Groups[2].Value;
            if (SchemePattern().IsMatch(url) || url.StartsWith('#'))
            {
                return match.Value;
            }

            var hash = url.IndexOf('#', StringComparison.Ordinal);
            var target = hash < 0 ? url : url[..hash];
            var fragment = hash < 0 ? "" : url[hash..];
            var resolved = NormalizeRelative(sourceDirectory.Length == 0 ? target : sourceDirectory + "/" + target);
            var prefix = Directory.Exists(Path.Combine(repoRoot, resolved)) ? TreeBase : BlobBase;
            return "[" + label + "](" + prefix + resolved + fragment + ")";
        });

    /// <summary>Collapses <c>.</c> and <c>..</c> segments and always uses forward slashes.</summary>
    private static string NormalizeRelative(string path)
    {
        var stack = new List<string>();
        foreach (var segment in path.Replace('\\', '/').Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(segment);
        }

        return string.Join('/', stack);
    }

    private static string Demote(string text)
    {
        var lines = text.Split('\n');
        var fence = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("```", StringComparison.Ordinal))
            {
                fence = !fence;
            }

            if (!fence && lines[i].StartsWith('#'))
            {
                lines[i] = "#" + lines[i];
            }
        }

        return string.Join('\n', lines);
    }
}

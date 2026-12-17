using System.Text;

namespace WorkerKit.Mcp;

/// <summary>
/// Maps a command path onto an MCP tool name.
/// The 2025-11-25 tool-name guidance allows ASCII letters, digits, <c>_</c>, <c>-</c>, and <c>.</c>,
/// up to 128 characters, so a hyphen in a command name is kept. <c>check-vat</c> stays <c>check-vat</c>.
/// A grouped path is joined with <c>_</c> because a tool name cannot contain a space: <c>registry probe</c>
/// becomes <c>registry_probe</c>. Any other character becomes <c>_</c>.
/// </summary>
public static class McpToolNames
{
    /// <summary>Maximum tool name length from the MCP tool-name guidance.</summary>
    public const int MaxLength = 128;

    /// <summary>Builds the tool name for <paramref name="path"/>.</summary>
    /// <param name="path">Command path segments. The last segment is <see cref="CommandSpec.Name"/>.</param>
    /// <returns>The tool name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty or contains an empty segment.</exception>
    /// <exception cref="InvalidOperationException">The mapped name is empty or longer than <see cref="MaxLength"/>.</exception>
    public static string FromPath(IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count == 0)
        {
            throw new ArgumentException("A command path needs at least one segment.", nameof(path));
        }

        var builder = new StringBuilder();
        for (var index = 0; index < path.Count; index++)
        {
            var segment = path[index];
            if (string.IsNullOrEmpty(segment))
            {
                throw new ArgumentException("A command path segment cannot be empty.", nameof(path));
            }

            if (index > 0)
            {
                builder.Append('_');
            }

            foreach (var character in segment)
            {
                builder.Append(IsAllowed(character) ? character : '_');
            }
        }

        var name = builder.ToString();
        if (name.Length == 0 || name.Length > MaxLength)
        {
            throw new InvalidOperationException(
                $"MCP tool name '{name}' must be 1 to {MaxLength} characters.");
        }

        return name;
    }

    /// <summary>
    /// JSON property name for <paramref name="parameter"/>.
    /// Leading dashes are removed, so <c>--country-code</c> becomes <c>country-code</c>.
    /// </summary>
    /// <param name="parameter">Option or argument.</param>
    /// <returns>The property name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parameter"/> is <see langword="null"/>.</exception>
    public static string PropertyName(CommandParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        var name = parameter.Name;
        if (name.StartsWith("--", StringComparison.Ordinal))
        {
            return name[2..];
        }

        if (name.StartsWith('-'))
        {
            return name[1..];
        }

        return name;
    }

    private static bool IsAllowed(char character) =>
        character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-' or '.';
}

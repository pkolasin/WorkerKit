using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Mcp;

/// <summary>
/// Buffers one tool call as the same JSON envelope <c>--json</c> writes.
/// Success is <c>{"ok":true,"data":...}</c>. Failure is <c>{"ok":false,"error":{"code":"...","message":"..."}}</c>.
/// </summary>
internal sealed class McpCommandOutput : ICommandOutput
{
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _error = new();
    private string? _resultJson;

    public bool IsJson => true;

    public void WriteLine(string? value) => _text.AppendLine(value);

    public void WriteError(string? value) => _error.AppendLine(value);

    public void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Func<T, string>? text = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        _resultJson = JsonSerializer.Serialize(value, typeInfo);
    }

    public string Capture(int exitCode)
    {
        if (exitCode == 0)
        {
            var data = _resultJson ?? (First(_text) is { } line
                ? JsonSerializer.Serialize(line, McpJsonContext.Default.String)
                : "null");
            return "{\"ok\":true,\"data\":" + data + "}";
        }

        var message = First(_error) ?? First(_text) ?? "The command failed.";
        var code = message.StartsWith("Configuration is invalid", StringComparison.Ordinal)
            ? CommandErrorCodes.InvalidConfiguration
            : CommandErrorCodes.CommandFailed;
        return McpResults.FailureJson(code, message);
    }

    private static string? First(StringBuilder buffer)
    {
        if (buffer.Length == 0)
        {
            return null;
        }

        return buffer.ToString().TrimEnd('\r', '\n');
    }
}

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Buffers one invocation and emits a single JSON document.
/// Success is <c>{"ok":true,"data":...}</c>. Failure is <c>{"ok":false,"error":{"code":"...","message":"..."}}</c>.
/// </summary>
internal sealed class JsonCommandOutput : ICommandOutput
{
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _error = new();
    private string? _resultJson;
    private string? _errorCode;
    private bool _failed;

    public bool IsJson => true;

    public void WriteLine(string? value) => _text.AppendLine(value);

    public void WriteError(string? value) => _error.AppendLine(value);

    public void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Func<T, string>? text = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        _resultJson = JsonSerializer.Serialize(value, typeInfo);
    }

    public void SetCode(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        _errorCode = code;
    }

    public void SetFailure(string code, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(message);
        _failed = true;
        _errorCode = code;
        _error.Clear();
        _error.Append(message);
    }

    public void Flush(TextWriter writer, int exitCode)
    {
        ArgumentNullException.ThrowIfNull(writer);
        string json;
        if (exitCode != 0 || _failed)
        {
            var message = FirstText(_error) ?? FirstText(_text) ?? "The command failed.";
            var code = _errorCode ?? Infer(message);
            json = "{\"ok\":false,\"error\":{\"code\":"
                + JsonSerializer.Serialize(code, CommandJsonContext.Default.String)
                + ",\"message\":"
                + JsonSerializer.Serialize(message, CommandJsonContext.Default.String)
                + "}}";
        }
        else
        {
            var data = _resultJson ?? (FirstText(_text) is { } text
                ? JsonSerializer.Serialize(text, CommandJsonContext.Default.String)
                : "null");
            json = "{\"ok\":true,\"data\":" + data + "}";
        }

        var redactor = CommandOutputScope.Redactor;
        if (redactor is not null)
        {
            json = redactor.Redact(json);
        }

        writer.WriteLine(json);
    }

    private static string? FirstText(StringBuilder buffer)
    {
        if (buffer.Length == 0)
        {
            return null;
        }

        return buffer.ToString().TrimEnd('\r', '\n');
    }

    private static string Infer(string message) =>
        message.StartsWith("Configuration is invalid", StringComparison.Ordinal)
            ? CommandErrorCodes.InvalidConfiguration
            : CommandErrorCodes.CommandFailed;
}

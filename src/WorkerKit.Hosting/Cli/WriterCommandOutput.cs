using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Hosting.Cli;

/// <summary>Writes command text to the invocation's standard output and standard error.</summary>
internal sealed class WriterCommandOutput : ICommandOutput
{
    private readonly TextWriter _output;
    private readonly TextWriter _error;

    public WriterCommandOutput(TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        _output = output;
        _error = error;
    }

    public bool IsJson => false;

    public void WriteLine(string? value) => _output.WriteLine(Redact(value));

    public void WriteError(string? value) => _error.WriteLine(Redact(value));

    public void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Func<T, string>? text = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (text is not null)
        {
            _output.WriteLine(Redact(text(value)));
        }
    }

    private static string? Redact(string? value)
    {
        var redactor = CommandOutputScope.Redactor;
        return redactor is null || value is null ? value : redactor.Redact(value);
    }
}

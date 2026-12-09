using System.Text.Json.Serialization.Metadata;
using WorkerKit.Abstractions.Commands;

namespace WorkerKit.Hosting.Tests;

internal sealed class RecordingOutput : ICommandOutput
{
    public List<string> Lines { get; } = [];

    public List<string> Errors { get; } = [];

    public bool IsJson => false;

    public void WriteLine(string? value) => Lines.Add(value ?? "");

    public void WriteError(string? value) => Errors.Add(value ?? "");

    public void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Func<T, string>? text = null)
    {
        if (text is not null)
        {
            WriteLine(text(value));
        }
    }
}

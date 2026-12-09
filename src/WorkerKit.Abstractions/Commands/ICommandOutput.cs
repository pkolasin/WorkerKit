using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Abstractions.Commands;

/// <summary>
/// Destination for one command invocation. Text mode writes lines. JSON mode writes one document
/// through <see cref="WriteResult{T}"/>. An in-process host binds a writer for the call with
/// <see cref="CommandOutputScope"/> so a singleton handler stays isolated from other calls.
/// </summary>
public interface ICommandOutput
{
    /// <summary>
    /// True when this invocation writes one JSON document instead of plain text.
    /// The default reads <see cref="CommandOutputScope.IsJson"/>.
    /// </summary>
    bool IsJson => CommandOutputScope.IsJson;

    /// <summary>Writes <paramref name="value"/> as a line of normal output.</summary>
    /// <param name="value">Text to write.</param>
    void WriteLine(string? value);

    /// <summary>Writes <paramref name="value"/> as a line of error output.</summary>
    /// <param name="value">Text to write.</param>
    void WriteError(string? value);

    /// <summary>
    /// Writes a structured result. JSON mode keeps the last value serialized with <paramref name="typeInfo"/>.
    /// Text mode writes <paramref name="text"/> when it is not null. The default forwards to the active
    /// <see cref="CommandOutputScope"/> when that scope is JSON, and otherwise writes <paramref name="text"/>.
    /// </summary>
    /// <typeparam name="T">Type of <paramref name="value"/>. Serialization uses <paramref name="typeInfo"/> and does not reflect.</typeparam>
    /// <param name="value">Result payload.</param>
    /// <param name="typeInfo">Source-generated or hand-written metadata for <typeparamref name="T"/>.</param>
    /// <param name="text">Plain-text form used when <see cref="IsJson"/> is false. Null writes no text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is null.</exception>
    void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Func<T, string>? text = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        var current = CommandOutputScope.Current;
        if (current is not null && CommandOutputScope.IsJson && !ReferenceEquals(current, this))
        {
            current.WriteResult(value, typeInfo, text);
            return;
        }

        if (text is not null)
        {
            WriteLine(text(value));
        }
    }
}

using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Hosting.Cli;

/// <summary>Writes command text to <see cref="Console.Out"/> and <see cref="Console.Error"/> when no <see cref="CommandOutputScope"/> is active.</summary>
public sealed class ConsoleCommandOutput : ICommandOutput
{
    /// <summary>False. A <see cref="CommandOutputScope"/> supplies JSON for the commands that request it.</summary>
    public bool IsJson => false;

    /// <summary>Writes <paramref name="value"/> and a line terminator to <see cref="Console.Out"/>.</summary>
    /// <param name="value">Text to write. Null writes a blank line.</param>
    public void WriteLine(string? value)
    {
        if (Forward(value, static (output, line) => output.WriteLine(line)))
        {
            return;
        }

        Console.WriteLine(value);
    }

    /// <summary>Writes <paramref name="value"/> and a line terminator to <see cref="Console.Error"/>.</summary>
    /// <param name="value">Text to write. Null writes a blank line.</param>
    public void WriteError(string? value)
    {
        if (Forward(value, static (output, line) => output.WriteError(line)))
        {
            return;
        }

        Console.Error.WriteLine(value);
    }

    /// <summary>
    /// JSON mode forwards to the active scope. Text mode writes <paramref name="text"/> when it is not null.
    /// </summary>
    /// <typeparam name="T">Type of <paramref name="value"/>.</typeparam>
    /// <param name="value">Result payload.</param>
    /// <param name="typeInfo">Metadata used by the active JSON writer.</param>
    /// <param name="text">Plain-text form. Null writes no line.</param>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is null.</exception>
    public void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Func<T, string>? text = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        var current = CommandOutputScope.Current;
        if (current is not null && !ReferenceEquals(current, this))
        {
            current.WriteResult(value, typeInfo, text);
            return;
        }

        if (text is not null)
        {
            WriteLine(text(value));
        }
    }

    private bool Forward(string? value, Action<ICommandOutput, string?> write)
    {
        var current = CommandOutputScope.Current;
        if (current is null || ReferenceEquals(current, this))
        {
            return false;
        }

        write(current, value);
        return true;
    }
}

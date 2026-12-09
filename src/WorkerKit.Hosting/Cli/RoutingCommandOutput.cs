using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Singleton <see cref="ICommandOutput"/> that writes to <see cref="CommandOutputScope.Current"/>
/// and uses the constructor fallback when no scope is active.
/// </summary>
public sealed class RoutingCommandOutput : ICommandOutput
{
    private readonly ICommandOutput _fallback;

    /// <summary>Creates a router whose fallback is <paramref name="fallback"/>.</summary>
    /// <param name="fallback">Writer used when <see cref="CommandOutputScope.Current"/> is null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="fallback"/> is null.</exception>
    public RoutingCommandOutput(ICommandOutput fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        _fallback = fallback;
    }

    private ICommandOutput Target => CommandOutputScope.Current ?? _fallback;

    /// <summary>True when the active writer is in JSON mode.</summary>
    public bool IsJson => Target.IsJson;

    /// <summary>Writes <paramref name="value"/> to the active writer.</summary>
    /// <param name="value">Text to write. Null writes a blank line.</param>
    public void WriteLine(string? value) => Target.WriteLine(value);

    /// <summary>Writes <paramref name="value"/> to the active error writer.</summary>
    /// <param name="value">Text to write. Null writes a blank line.</param>
    public void WriteError(string? value) => Target.WriteError(value);

    /// <summary>Forwards the result to the active writer.</summary>
    /// <typeparam name="T">Type of <paramref name="value"/>.</typeparam>
    /// <param name="value">Result payload.</param>
    /// <param name="typeInfo">Metadata used when the active writer is in JSON mode.</param>
    /// <param name="text">Plain-text form used when the active writer is in text mode.</param>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is null.</exception>
    public void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Func<T, string>? text = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        Target.WriteResult(value, typeInfo, text);
    }
}

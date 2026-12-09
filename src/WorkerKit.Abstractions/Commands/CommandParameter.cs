namespace WorkerKit.Abstractions.Commands;

/// <summary>An option or positional argument on a <see cref="CommandSpec"/>.</summary>
public abstract class CommandParameter
{
    /// <summary>Creates a parameter with a name and a description.</summary>
    /// <param name="name">Parameter name. It cannot be <see langword="null"/>, empty, or white space.</param>
    /// <param name="description">Parameter description. It cannot be <see langword="null"/>, empty, or white space.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="description"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="description"/> is empty or white space.</exception>
    protected CommandParameter(string name, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        Name = name;
        Description = description;
    }

    /// <summary>Name of the option or argument.</summary>
    public string Name { get; }

    /// <summary>Description of the option or argument.</summary>
    public string Description { get; }

    /// <summary>CLR type of the value a host passes to <see cref="ICommandArgs"/>.</summary>
    public abstract Type ValueType { get; }

    /// <summary>True when the option or argument must be supplied.</summary>
    public abstract bool IsRequired { get; }

    /// <summary>
    /// Named tokens accepted by an enum parameter, or <see langword="null"/> when the parameter is not an enum.
    /// Enum arrays list the element names. Each token is one defined member.
    /// </summary>
    public virtual IReadOnlyList<string>? AllowedValues => null;

    /// <summary>
    /// True when the value is a secret.
    /// Hosts mask it in diagnostics and keep it out of agent exposure. The default is <see langword="false"/>.
    /// </summary>
    public bool IsSensitive { get; init; }

    internal abstract void Bind(CommandSymbolBinder binder);
}

/// <summary>Hosting implements this to turn a spec into a command-line symbol. Not part of the connector API.</summary>
internal abstract class CommandSymbolBinder
{
    public abstract void BindOption<T>(CommandOption<T> option);

    public abstract void BindArgument<T>(CommandArgument<T> argument);
}

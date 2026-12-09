namespace WorkerKit.Hosting.Cli;

/// <summary>A translated option or argument whose value must be masked in help and diagnostics.</summary>
internal interface ISensitiveSymbol
{
    bool IsSensitive { get; }
}

internal sealed class MaskingOption<T> : Option<T>, ISensitiveSymbol
{
    public MaskingOption(string name, bool isSensitive, params string[] aliases)
        : base(name, aliases)
    {
        IsSensitive = isSensitive;
    }

    public bool IsSensitive { get; }
}

internal sealed class MaskingArgument<T> : Argument<T>, ISensitiveSymbol
{
    public MaskingArgument(string name, bool isSensitive)
        : base(name)
    {
        IsSensitive = isSensitive;
    }

    public bool IsSensitive { get; }
}

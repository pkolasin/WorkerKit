using Spectre.Console;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>Creates the <see cref="IAnsiConsole"/> and reports terminal environment capabilities.</summary>
public interface IDashboardConsoleFactory
{
    /// <summary>Creates a console instance for one command invocation.</summary>
    IAnsiConsole Create();

    /// <summary>True when standard output is redirected to a pipe or file.</summary>
    bool IsOutputRedirected { get; }

    /// <summary>True when <c>NO_COLOR</c> is set in the environment.</summary>
    bool IsNoColor { get; }

    /// <summary>True when <c>TERM</c> is set to <c>dumb</c>.</summary>
    bool IsDumbTerminal { get; }
}

/// <summary>Default console factory honoring <see cref="Console.IsOutputRedirected"/>, <c>NO_COLOR</c>, and <c>TERM=dumb</c>.</summary>
public sealed class DefaultDashboardConsoleFactory : IDashboardConsoleFactory
{
    public bool IsOutputRedirected => Console.IsOutputRedirected;

    public bool IsNoColor => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));

    public bool IsDumbTerminal => string.Equals(
        Environment.GetEnvironmentVariable("TERM"),
        "dumb",
        StringComparison.OrdinalIgnoreCase);

    public IAnsiConsole Create()
    {
        var plain = IsOutputRedirected || IsNoColor || IsDumbTerminal;
        return AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = plain ? AnsiSupport.No : AnsiSupport.Detect,
            ColorSystem = plain ? ColorSystemSupport.NoColors : ColorSystemSupport.Detect,
            Interactive = plain ? InteractionSupport.No : InteractionSupport.Detect,
            Out = new AnsiConsoleOutput(Console.Out),
        });
    }
}

/// <summary>Test-friendly factory returning a caller-supplied <see cref="IAnsiConsole"/>.</summary>
public sealed class DelegateDashboardConsoleFactory(
    Func<IAnsiConsole> factory,
    bool isOutputRedirected = false,
    bool isNoColor = false,
    bool isDumbTerminal = false) : IDashboardConsoleFactory
{
    private readonly Func<IAnsiConsole> _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public IAnsiConsole Create() => _factory();

    public bool IsOutputRedirected => isOutputRedirected;

    public bool IsNoColor => isNoColor || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));

    public bool IsDumbTerminal => isDumbTerminal || string.Equals(
        Environment.GetEnvironmentVariable("TERM"),
        "dumb",
        StringComparison.OrdinalIgnoreCase);
}

using System.Collections;

namespace WorkerKit.Abstractions.Commands;

/// <summary>
/// Name, description, options, and positional arguments of a connector command.
/// The tree is built from this object. It does not reference System.CommandLine.
/// Agent exposure is opt-in: <see cref="AgentVisible"/> stays false until <see cref="ForAgents"/>.
/// </summary>
/// <example>
/// <code>
/// <![CDATA[
/// static readonly CommandOption<string> Id = new("--id", "Record id.");
///
/// var spec = new CommandSpec("lookup", "Look up one record.")
/// {
///     Id,
/// }.ForAgents(CommandRisk.ReadOnly);
/// spec.Add(new CommandOption<bool>("--verbose", "Write extra detail."));
/// ]]>
/// </code>
/// </example>
public sealed class CommandSpec : IEnumerable<CommandParameter>
{
    private readonly List<CommandParameter> _parameters = [];

    /// <summary>Creates a command with a name, description, and optional aliases.</summary>
    /// <param name="name">Command name. It cannot be empty, white space, or start with <c>-</c>.</param>
    /// <param name="description">Command description. It cannot be empty or white space.</param>
    /// <param name="aliases">Extra names. Omitting the parameter passes an empty array.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="description"/>, or <paramref name="aliases"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="description"/> is empty or white space, or <paramref name="name"/> starts with <c>-</c>.</exception>
    public CommandSpec(string name, string description, params string[] aliases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(aliases);
        if (name.StartsWith('-'))
        {
            throw new ArgumentException("A command name cannot start with '-'.", nameof(name));
        }

        Name = name;
        Description = description;
        Aliases = aliases;
    }

    /// <summary>Command name. The constructor rejects a name that starts with <c>-</c>.</summary>
    public string Name { get; }

    /// <summary>Command description.</summary>
    public string Description { get; }

    /// <summary>Extra names for the command. Each alias is a single token and does not start with '-'.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>Options and arguments in the order they were added.</summary>
    public IReadOnlyList<CommandParameter> Parameters => _parameters;

    /// <summary>
    /// Risk recorded for agents. <see langword="null"/> until <see cref="ForAgents"/> or a direct assignment.
    /// An agent-visible command must use a defined value. Hosts reject any other combination.
    /// </summary>
    public CommandRisk? Risk { get; set; }

    /// <summary>
    /// When <see langword="true"/>, an agent host may expose this command.
    /// The default is <see langword="false"/>, so a command stays hidden until it opts in.
    /// </summary>
    public bool AgentVisible { get; set; }

    /// <summary>
    /// When <see langword="true"/>, repeating the command with the same arguments has no further effect.
    /// The default is <see langword="false"/>. Meaningful once <see cref="AgentVisible"/> is <see langword="true"/>.
    /// </summary>
    public bool Idempotent { get; set; }

    /// <summary>
    /// When <see langword="true"/>, the command talks to a system outside the host process.
    /// The default is <see langword="false"/>. Meaningful once <see cref="AgentVisible"/> is <see langword="true"/>.
    /// </summary>
    public bool OpenWorld { get; set; }

    /// <summary>
    /// When <see langword="true"/>, the command can preview its change without applying it.
    /// The default is <see langword="false"/>. A read-only command cannot set this.
    /// </summary>
    public bool SupportsDryRun { get; set; }

    /// <summary>
    /// Opts this command in for agents and records <paramref name="risk"/>.
    /// A later call replaces the risk and the flags. The method returns this instance, so a collection
    /// initializer on the constructor still adds parameters: <c>new CommandSpec(...) { option }.ForAgents(...)</c>.
    /// </summary>
    /// <param name="risk">How the command affects the system it calls. Must be a defined <see cref="CommandRisk"/> value.</param>
    /// <param name="idempotent">
    /// <see langword="true"/> when repeating the command with the same arguments has no further effect.
    /// The default is <see langword="false"/>.
    /// </param>
    /// <param name="openWorld">
    /// <see langword="true"/> when the command talks to a system outside the host process.
    /// The default is <see langword="false"/>.
    /// </param>
    /// <param name="dryRun">
    /// <see langword="true"/> when the command can preview its change without applying it.
    /// The default is <see langword="false"/>. <see cref="CommandRisk.ReadOnly"/> rejects this at startup.
    /// </param>
    /// <returns>This spec.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="risk"/> is not a defined <see cref="CommandRisk"/> value.</exception>
    public CommandSpec ForAgents(CommandRisk risk, bool idempotent = false, bool openWorld = false, bool dryRun = false)
    {
        if (!Enum.IsDefined(risk))
        {
            throw new ArgumentOutOfRangeException(nameof(risk), risk, "Command risk must be a defined CommandRisk value.");
        }

        Risk = risk;
        AgentVisible = true;
        Idempotent = idempotent;
        OpenWorld = openWorld;
        SupportsDryRun = dryRun;
        return this;
    }

    /// <summary>
    /// Checks agent metadata. An empty list means the spec may be registered.
    /// An agent-visible command needs a defined <see cref="CommandRisk"/>.
    /// <see cref="SupportsDryRun"/> cannot be combined with <see cref="CommandRisk.ReadOnly"/>.
    /// </summary>
    /// <returns>Failure messages. Empty when the spec is valid.</returns>
    public IReadOnlyList<string> GetAgentMetadataErrors() => GetAgentMetadataErrors(Name);

    /// <summary>
    /// Checks agent metadata and uses <paramref name="commandPath"/> in each message.
    /// An empty list means the spec may be registered.
    /// </summary>
    /// <param name="commandPath">Command path written into each failure. A grouped command passes the full path.</param>
    /// <returns>Failure messages. Empty when the spec is valid.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="commandPath"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="commandPath"/> is empty or white space.</exception>
    public IReadOnlyList<string> GetAgentMetadataErrors(string commandPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandPath);
        var errors = new List<string>();
        if (Risk is { } risk && !Enum.IsDefined(risk))
        {
            errors.Add($"Command '{commandPath}' has a CommandRisk that is not a defined value.");
        }
        else if (AgentVisible && Risk is null)
        {
            errors.Add($"Command '{commandPath}' is agent-visible and requires a CommandRisk. Call ForAgents.");
        }

        if (SupportsDryRun && Risk == CommandRisk.ReadOnly)
        {
            errors.Add($"Command '{commandPath}' is read-only and cannot set SupportsDryRun.");
        }

        return errors;
    }

    /// <summary>Adds <paramref name="option"/> to this command.</summary>
    /// <typeparam name="T">Option value type.</typeparam>
    /// <param name="option">Option to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="option"/> is <see langword="null"/>.</exception>
    public void Add<T>(CommandOption<T> option)
    {
        ArgumentNullException.ThrowIfNull(option);
        _parameters.Add(option);
    }

    /// <summary>Adds <paramref name="argument"/> to this command.</summary>
    /// <typeparam name="T">Argument value type.</typeparam>
    /// <param name="argument">Argument to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="argument"/> is <see langword="null"/>.</exception>
    public void Add<T>(CommandArgument<T> argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        _parameters.Add(argument);
    }

    IEnumerator<CommandParameter> IEnumerable<CommandParameter>.GetEnumerator() => _parameters.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _parameters.GetEnumerator();
}

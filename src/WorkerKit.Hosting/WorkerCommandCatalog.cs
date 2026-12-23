namespace WorkerKit.Hosting;

/// <summary>
/// Commands and groups registered on one <see cref="WorkerCommands"/> catalog.
/// Connector commands appear in registration order. <c>version</c> and <c>check-config</c> are included
/// as read-only diagnostics. <c>run</c> and <c>help</c> are not: <c>run</c> starts the host and blocks,
/// and <c>help</c> prints CLI text.
/// </summary>
public sealed class WorkerCommandCatalog
{
    private readonly List<WorkerCommandRegistration> _commands = [];

    internal WorkerCommandCatalog()
    {
    }
    private readonly List<WorkerCommandGroupInfo> _groups = [];

    /// <summary>Registered commands, including the built-in diagnostics.</summary>
    public IReadOnlyList<WorkerCommandRegistration> Commands => _commands;

    /// <summary>Groups in registration order. A nested group is listed after the group that contains it.</summary>
    public IReadOnlyList<WorkerCommandGroupInfo> Groups => _groups;

    /// <summary>
    /// Finds the command whose <see cref="WorkerCommandRegistration.Path"/> equals <paramref name="path"/>.
    /// Comparison is ordinal. An empty path matches nothing.
    /// </summary>
    /// <param name="path">Path segments, such as <c>registry</c> then <c>probe</c>.</param>
    /// <returns>The registration, or <see langword="null"/> when no command uses that path.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public WorkerCommandRegistration? Find(params string[] path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var command in _commands)
        {
            if (command.Path.Count != path.Length)
            {
                continue;
            }

            var match = true;
            for (var index = 0; index < path.Length; index++)
            {
                if (!string.Equals(command.Path[index], path[index], StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return command;
            }
        }

        return null;
    }

    /// <summary>
    /// Agent-metadata failures for every registered command.
    /// An agent-visible command needs a defined <see cref="CommandRisk"/>.
    /// <see cref="CommandSpec.SupportsDryRun"/> cannot be combined with <see cref="CommandRisk.ReadOnly"/>.
    /// </summary>
    /// <returns>Failure messages. Empty when every command is valid.</returns>
    public IReadOnlyList<string> AgentMetadataFailures()
    {
        var failures = new List<string>();
        foreach (var command in _commands)
        {
            failures.AddRange(command.Spec.GetAgentMetadataErrors(command.PathText));
        }

        return failures;
    }

    internal void SetGroupDescription(IReadOnlyList<string> path, string description)
    {
        foreach (var group in _groups)
        {
            if (group.Path.Count == path.Count && group.Path.SequenceEqual(path, StringComparer.Ordinal))
            {
                group.Description = description;
                return;
            }
        }
    }

    internal void Add(WorkerCommandRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        _commands.Add(registration);
    }

    internal void AddGroup(IReadOnlyList<string> parentPath, string name, string description)
    {
        ArgumentNullException.ThrowIfNull(parentPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(description);
        var path = new string[parentPath.Count + 1];
        for (var index = 0; index < parentPath.Count; index++)
        {
            path[index] = parentPath[index];
        }

        path[^1] = name;
        _groups.Add(new WorkerCommandGroupInfo(name, description, path));
    }
}

using System.Diagnostics.CodeAnalysis;
using WorkerKit.Abstractions.Commands;

namespace WorkerKit.Hosting;

/// <summary>
/// A subcommand group. Children are connector commands or nested groups.
/// A grouped command may reuse a built-in name; the full path is what the parser sees.
/// </summary>
public sealed class WorkerCommandGroup
{
    private readonly Command _group;
    private readonly IReadOnlyList<string> _path;
    private readonly string[] _args;
    private readonly Option<bool> _telemetry;
    private readonly Option<bool> _json;
    private readonly WorkerHostPlan _plan;
    private readonly WorkerCommandCatalog _catalog;
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorkerCommandGroup> _groups = new(StringComparer.Ordinal);

    internal WorkerCommandGroup(
        Command group,
        IReadOnlyList<string> path,
        string[] args,
        Option<bool> telemetry,
        Option<bool> json,
        WorkerHostPlan plan,
        WorkerCommandCatalog catalog)
    {
        _group = group;
        _path = path;
        _args = args;
        _telemetry = telemetry;
        _json = json;
        _plan = plan;
        _catalog = catalog;
    }

    /// <summary>Adds <typeparamref name="TCommand"/> to this group.</summary>
    /// <typeparam name="TCommand">Command type. Its <see cref="IWorkerCommand.Spec"/> supplies the name and symbols.</typeparam>
    /// <returns>This group.</returns>
    public WorkerCommandGroup Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCommand>()
        where TCommand : class, IWorkerCommand
    {
        var command = WorkerCommandBinding.Bind<TCommand>(_args, _telemetry, _json, _plan, _path, out var registration);
        WorkerCommandNames.Reserve(_names, command, builtIn: false);
        _catalog.Add(registration);
        _group.Add(command);
        return this;
    }

    /// <summary>Adds a nested group and runs <paramref name="configure"/> before the group is attached.</summary>
    /// <param name="name">Group name.</param>
    /// <param name="description">Group description.</param>
    /// <param name="configure">Callback that adds commands to the nested group.</param>
    /// <returns>This group.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="description"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">A command or alias in this group already uses <paramref name="name"/>.</exception>
    /// <remarks>
    /// When a nested group with the same name was already added to this group, the existing group is reopened and
    /// <paramref name="configure"/> adds to it. See <see cref="AddGroup(string, Action{WorkerCommandGroup})"/>.
    /// </remarks>
    public WorkerCommandGroup AddGroup(string name, string description, Action<WorkerCommandGroup> configure)
    {
        return AddGroupCore(name, description, configure, requireDescription: true);
    }

    /// <summary>
    /// Adds a nested group without a description, or reopens the nested group with that name, and runs
    /// <paramref name="configure"/> on it.
    /// </summary>
    /// <param name="name">Group name.</param>
    /// <param name="configure">Callback that adds commands to the nested group.</param>
    /// <returns>This group.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">A command or alias in this group already uses <paramref name="name"/>.</exception>
    /// <remarks>
    /// Calling <c>AddGroup</c> again with the name of an existing nested group merges into that group instead of failing.
    /// The first non-empty description wins: a later call with a description fills in a group that has none,
    /// and never replaces a description that is already set.
    /// </remarks>
    public WorkerCommandGroup AddGroup(string name, Action<WorkerCommandGroup> configure)
    {
        return AddGroupCore(name, description: null, configure, requireDescription: false);
    }

    private WorkerCommandGroup AddGroupCore(
        string name,
        string? description,
        Action<WorkerCommandGroup> configure,
        bool requireDescription)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (requireDescription)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(description);
        }

        if (_groups.TryGetValue(name, out var existing))
        {
            if (string.IsNullOrWhiteSpace(existing.Command.Description) && !string.IsNullOrWhiteSpace(description))
            {
                existing.Command.Description = description;
                _catalog.SetGroupDescription(existing._path, description);
            }

            configure(existing);
            return this;
        }

        var nested = WorkerCommandNames.CreateGroup(name, description, requireDescription);
        WorkerCommandNames.Reserve(_names, nested, builtIn: false);
        _catalog.AddGroup(_path, name, description ?? "");
        var nestedPath = new string[_path.Count + 1];
        for (var index = 0; index < _path.Count; index++)
        {
            nestedPath[index] = _path[index];
        }

        nestedPath[^1] = name;
        var wrapper = new WorkerCommandGroup(nested, nestedPath, _args, _telemetry, _json, _plan, _catalog);
        _groups.Add(name, wrapper);
        configure(wrapper);
        _group.Add(nested);
        return this;
    }

    internal Command Command => _group;
}

namespace WorkerKit.Hosting;

/// <summary>A command group registered on <see cref="WorkerCommands"/>.</summary>
public sealed class WorkerCommandGroupInfo
{
    internal WorkerCommandGroupInfo(string name, string description, IReadOnlyList<string> path)
    {
        Name = name;
        Description = description;
        Path = path;
    }

    /// <summary>Group name. The last segment of <see cref="Path"/>.</summary>
    public string Name { get; }

    /// <summary>Group description passed to <see cref="WorkerCommands.AddGroup"/> or <see cref="WorkerCommandGroup.AddGroup"/>.</summary>
    public string Description { get; }

    /// <summary>Path from the root through this group. A nested group includes its parents.</summary>
    public IReadOnlyList<string> Path { get; }
}

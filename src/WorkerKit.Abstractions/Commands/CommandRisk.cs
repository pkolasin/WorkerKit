namespace WorkerKit.Abstractions.Commands;

/// <summary>
/// How an agent-visible command affects the system it calls.
/// <see cref="CommandSpec.ForAgents"/> records one of these values. Commands stay hidden from agents until that call.
/// </summary>
public enum CommandRisk
{
    /// <summary>The command does not change state.</summary>
    ReadOnly = 0,

    /// <summary>The command changes state. The change can be repeated or undone.</summary>
    Mutating = 1,

    /// <summary>The command removes or overwrites state that cannot be recovered.</summary>
    Destructive = 2,
}

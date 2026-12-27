namespace WorkerKit.Abstractions.Workers;

/// <summary>
/// Result returned by <see cref="IWorkerController"/> after issuing a runtime control action.
/// </summary>
/// <param name="WorkerName">Target worker name.</param>
/// <param name="Action">Control action that was requested.</param>
/// <param name="Outcome">Outcome of the control request.</param>
/// <param name="State">Observed worker state after handling the request.</param>
/// <param name="Reason">Optional human-readable detail explaining the outcome.</param>
public sealed record WorkerControlResult(
    string WorkerName,
    WorkerControlAction Action,
    WorkerControlOutcome Outcome,
    WorkerState State,
    string? Reason = null)
{
    /// <summary>Returns <see langword="true"/> when the request was applied or accepted.</summary>
    public bool Succeeded => Outcome is WorkerControlOutcome.Applied or WorkerControlOutcome.Accepted;
}

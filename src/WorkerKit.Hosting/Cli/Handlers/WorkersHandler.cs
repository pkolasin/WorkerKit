using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Cli.Handlers;

/// <summary>Reads worker status via <see cref="IWorkerStatusReader"/> and prints it for the <c>workers</c> command.</summary>
public sealed class WorkersHandler
{
    private readonly ICommandOutput _output;
    private readonly IWorkerStatusReader _reader;

    /// <summary>Stores the command output and worker status reader.</summary>
    public WorkersHandler(ICommandOutput output, IWorkerStatusReader reader)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(reader);
        _output = output;
        _reader = reader;
    }

    /// <summary>
    /// Reads worker status and writes the formatted output or JSON payload.
    /// Exit codes match <see cref="HealthExitCodes"/>: 0 when Healthy or Degraded, 1 when Unhealthy,
    /// 2 when missing, 3 when stale, and 4 when unreadable.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read operation.</param>
    /// <returns>A <see cref="HealthExitCodes"/> value.</returns>
    public async Task<int> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var evaluation = await _reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (evaluation.ExitCode == HealthExitCodes.Ok && evaluation.Document is { } document)
        {
            _output.WriteResult(
                document,
                CommandJsonContext.Default.WorkerStatusDocument,
                WorkerStatusFile.Format);
            return HealthExitCodes.Ok;
        }

        _output.WriteError(evaluation.Message);
        if (evaluation.Document is { } failed)
        {
            _output.WriteError(WorkerStatusFile.Format(failed));
        }

        return evaluation.ExitCode;
    }
}

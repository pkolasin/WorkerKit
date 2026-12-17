using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Cli.Handlers;

/// <summary>Reads <c>health.json</c> and prints the status for the <c>health</c> command.</summary>
public sealed class HealthHandler
{
    private readonly ICommandOutput _output;
    private readonly IInstanceContext _instance;
    private readonly IOptionsMonitor<HealthOptions> _options;
    private readonly TimeProvider _time;

    /// <summary>Stores the services the command uses.</summary>
    /// <param name="output">Destination for the status text or the JSON envelope payload.</param>
    /// <param name="instance">Instance directory that holds <c>health.json</c>.</param>
    /// <param name="options">Staleness factor and the fallback publisher period.</param>
    /// <param name="time">Clock used to decide that the file is stale.</param>
    public HealthHandler(
        ICommandOutput output,
        IInstanceContext instance,
        IOptionsMonitor<HealthOptions> options,
        TimeProvider time)
    {
        _output = output;
        _instance = instance;
        _options = options;
        _time = time;
    }

    /// <summary>
    /// Reads <c>health.json</c>. Exit <see cref="HealthExitCodes.Ok"/> is Healthy or Degraded.
    /// Unhealthy, a missing file, a stale file, and an unreadable file use the other <see cref="HealthExitCodes"/> values.
    /// JSON mode writes the document on success and <c>command_failed</c> otherwise.
    /// </summary>
    /// <returns>A <see cref="HealthExitCodes"/> value.</returns>
    public int Execute()
    {
        var evaluation = HealthReportFile.Evaluate(
            HealthReportFile.GetPath(_instance),
            _options.CurrentValue,
            _time.GetUtcNow());
        if (evaluation.ExitCode == HealthExitCodes.Ok && evaluation.Document is { } document)
        {
            _output.WriteResult(
                document,
                CommandJsonContext.Default.HealthReportFileDocument,
                HealthReportFile.Format);
            return HealthExitCodes.Ok;
        }

        _output.WriteError(evaluation.Message);
        if (evaluation.Document is { } failed)
        {
            _output.WriteError(HealthReportFile.Format(failed));
        }

        return evaluation.ExitCode;
    }
}

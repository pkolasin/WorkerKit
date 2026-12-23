using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting.Logging;

namespace WorkerKit.Samples.SerilogLogging;

/// <summary>
/// Emits structured log entries and prints a summary. With <c>--json</c>, stdout stays valid JSON
/// while Serilog console output goes to stderr.
/// </summary>
public sealed class LogDemoCommand(
    ILogger<LogDemoCommand> logger,
    InMemoryEventBufferSink bufferSink,
    ILogFileLocation logFileLocation,
    IOptions<SeqOptions> seqOptions,
    IEnumerable<ILogFlusher> flushers,
    ICommandOutput output) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new("log-demo", "Emit sample log entries and report active sinks.");

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        _ = args;
        _ = cancellationToken;

        logger.LogInformation("Serilog demo event emitted for {Sample} with sequence {Sequence}", "SerilogLogging", 1);
        logger.LogWarning("Serilog demo warning verifying structured properties and stderr routing");

        foreach (var flusher in flushers)
        {
            flusher.Flush();
        }

        var captured = bufferSink.Snapshot();
        var last = captured.Count > 0 ? captured[^1] : null;
        var result = new LogDemoResult(
            CustomSinkCapturedCount: captured.Count,
            LogFileEnabled: logFileLocation.IsEnabled,
            LogFileWriter: logFileLocation.Writer,
            SeqEnabled: !string.IsNullOrWhiteSpace(seqOptions.Value.ServerUrl),
            LastCapturedMessage: last?.Message,
            InstanceName: last?.Instance);

        output.WriteResult(
            result,
            SerilogSampleJsonContext.Default.LogDemoResult,
            value => $"captured={value.CustomSinkCapturedCount} writer={value.LogFileWriter} fileEnabled={value.LogFileEnabled} seqEnabled={value.SeqEnabled}");

        return Task.FromResult(ExitCodes.Success);
    }
}

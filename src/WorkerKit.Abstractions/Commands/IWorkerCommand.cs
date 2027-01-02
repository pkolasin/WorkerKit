namespace WorkerKit.Abstractions.Commands;

/// <summary>
/// A connector command. <see cref="Spec"/> is static so the command tree can be built
/// without constructing the command or starting the host. The host resolves the command
/// from DI and calls <see cref="ExecuteAsync"/>.
/// </summary>
/// <example>
/// <code>
/// <![CDATA[
/// public sealed class LookupCommand(IMyClient client) : IWorkerCommand
/// {
///     static readonly CommandOption<string> Id = new("--id", "Record id.") { Required = true };
///
///     public static CommandSpec Spec { get; } = new("lookup", "Look up one record.") { Id };
///
///     public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
///         => await client.GetAsync(args.Get(Id), cancellationToken) is null ? 1 : 0;
/// }
/// ]]>
/// </code>
/// </example>
public interface IWorkerCommand
{
    /// <summary>Command name, description, options, and arguments. Read without creating an instance.</summary>
    static abstract CommandSpec Spec { get; }

    /// <summary>
    /// When true, every <c>IStartupValidator</c> runs before <see cref="ExecuteAsync"/>.
    /// If any fails, the failures are reported and <see cref="ExecuteAsync"/> is not called.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The default implementation returns <see langword="false"/>: the command validates the options it uses when it resolves them,
    /// for example through <c>IOptions&lt;T&gt;.Value</c>, which runs the validators registered for that options type.
    /// Options of other parts of the host do not stop the command.
    /// </para>
    /// <para>
    /// Set this to <see langword="true"/> when the command must not start unless the whole host configuration is valid.
    /// <c>run</c> and <c>check-config</c> always run every startup validator.
    /// A command that reads configuration directly instead of through options, and writes data based on it,
    /// should resolve its options or set this to <see langword="true"/> before it writes.
    /// </para>
    /// </remarks>
    static virtual bool ValidateOptions => false;

    /// <summary>
    /// When true, every invocation records traces and metrics with the same pipeline as <c>run</c>.
    /// Export still happens only when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set.
    /// <c>--telemetry</c> turns this on for a single invocation and does not turn it off.
    /// </summary>
    /// <remarks>The default implementation returns <see langword="false"/>.</remarks>
    static virtual bool EnableTelemetry => false;

    /// <summary>
    /// When true, this command owns standard output for the whole run.
    /// The host ignores <c>--json</c>, does not write a result document, and still sends console logs to standard error.
    /// </summary>
    /// <remarks>The default implementation returns <see langword="false"/>.</remarks>
    static virtual bool OwnsStandardOutput => false;

    /// <summary>
    /// When true, console log output is suppressed for the entire command while file logging (<c>LogFile</c>)
    /// and OpenTelemetry (<c>OTLP</c>) log export remain active.
    /// Commands that need console logs in non-interactive modes such as <c>--once</c> or <c>--json</c>
    /// can leave this <see langword="false"/> and suppress console logging dynamically around interactive sections
    /// through <c>IConsoleLogControl.Suppress()</c>.
    /// </summary>
    /// <remarks>The default implementation returns <see langword="false"/>.</remarks>
    static virtual bool SuppressConsoleLogging => false;

    /// <summary>Runs the command for one invocation.</summary>
    /// <param name="args">Parsed options and arguments.</param>
    /// <param name="cancellationToken">Token the caller can use to cancel the invocation.</param>
    /// <returns>A task whose result is the process exit code.</returns>
    Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken);
}

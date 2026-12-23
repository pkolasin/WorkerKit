namespace WorkerKit.Hosting.Cli;

/// <summary>
/// Opens the output scope for one invocation, sends console logs to standard error, and writes the JSON envelope when requested.
/// </summary>
internal static class CommandPipeline
{
    public static Task<int> RunAsync(
        ParseResult parse,
        Option<bool> json,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<int>> action,
        bool suppressConsoleLogging = false)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(action);
        return RunAsync(parse, parse.GetValue(json), cancellationToken, action, suppressConsoleLogging);
    }

    public static async Task<int> RunAsync(
        ParseResult parse,
        bool json,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<int>> action,
        bool suppressConsoleLogging = false)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(action);
        var output = parse.InvocationConfiguration.Output ?? Console.Out;
        var error = parse.InvocationConfiguration.Error ?? Console.Error;
        ICommandOutput terminal = json
            ? new JsonCommandOutput()
            : new WriterCommandOutput(output, error);

        using (ConsoleLogRouting.ToStandardError())
        using (suppressConsoleLogging ? ConsoleLogRouting.SuppressConsoleScope() : null)
        using (CommandOutputScope.Begin(terminal))
        {
            int code;
            try
            {
                code = await action(cancellationToken).ConfigureAwait(false);
            }
            catch (OptionsValidationException exception)
            {
                code = CommandHost.WriteConfigurationErrors(exception.Failures);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                code = CommandHost.WriteException(exception);
            }

            if (terminal is JsonCommandOutput jsonOutput)
            {
                jsonOutput.Flush(output, code);
            }

            return code;
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> without writing a result document.
    /// Console logs and command errors go to standard error. Standard output stays unused.
    /// </summary>
    internal static async Task<int> RunOwningStandardOutput(
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<int>> action,
        bool suppressConsoleLogging = false)
    {
        ArgumentNullException.ThrowIfNull(action);
        using (ConsoleLogRouting.ToStandardError())
        using (suppressConsoleLogging ? ConsoleLogRouting.SuppressConsoleScope() : null)
        using (CommandOutputScope.Begin(new WriterCommandOutput(TextWriter.Null, Console.Error)))
        {
            try
            {
                return await action(cancellationToken).ConfigureAwait(false);
            }
            catch (OptionsValidationException exception)
            {
                return CommandHost.WriteConfigurationErrors(exception.Failures);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CommandHost.WriteException(exception);
            }
        }
    }
}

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
        Func<CancellationToken, Task<int>> action)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(action);
        return RunAsync(parse, parse.GetValue(json), cancellationToken, action);
    }

    public static async Task<int> RunAsync(
        ParseResult parse,
        bool json,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<int>> action)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(action);
        var output = parse.InvocationConfiguration.Output ?? Console.Out;
        var error = parse.InvocationConfiguration.Error ?? Console.Error;
        ICommandOutput terminal = json
            ? new JsonCommandOutput()
            : new WriterCommandOutput(output, error);

        using (ConsoleLogRouting.ToStandardError())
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
}

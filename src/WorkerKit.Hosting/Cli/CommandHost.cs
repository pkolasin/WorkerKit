using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Logging;
using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Hosting.Cli;

internal static class CommandHost
{
    public static async Task<int> InvokeAsync(
        string[] args,
        Func<IServiceProvider, CancellationToken, Task<int>> action,
        CancellationToken cancellationToken,
        bool validate,
        bool enableTelemetry = false,
        WorkerAppIdentity? identity = null,
        Action<IHostApplicationBuilder>? configureHost = null,
        bool operatingSystemIntegration = true)
    {
        IHost host;
        try
        {
            host = WorkerHostBuilder.Create(
                args,
                enableTelemetry: enableTelemetry,
                identity: identity,
                configureHost: configureHost,
                operatingSystemIntegration: operatingSystemIntegration).Build();
        }
        catch (OptionsValidationException exception)
        {
            return WriteConfigurationErrors(exception.Failures);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return WriteException(exception);
        }

        using (host)
        {
            var redactor = host.Services.GetService<IRedactor>();
            CommandOutputScope.Redactor = redactor;
            var telemetryStarted = false;
            try
            {
                var failures = new List<string>();
                failures.AddRange(AgentCommandValidation.Failures(host.Services));
                if (validate)
                {
                    failures.AddRange(StartupValidation.GetFailures(host.Services));
                }

                if (failures.Count > 0)
                {
                    return WriteConfigurationErrors(failures);
                }

                if (enableTelemetry)
                {
                    // The host is not started, so the OpenTelemetry hosted service never builds the providers.
                    // Build them before the command records spans, then flush before this host is disposed.
                    TelemetryShutdown.EnsureStarted(host.Services);
                    telemetryStarted = true;
                }

                await using var scope = host.Services.CreateAsyncScope();
                return await action(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (OptionsValidationException exception)
            {
                return WriteConfigurationErrors(exception.Failures);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return WriteException(exception);
            }
            finally
            {
                if (telemetryStarted)
                {
                    TelemetryShutdown.Flush(host.Services);
                }

                FlushLogs(host.Services);
            }
        }
    }

    internal static int WriteConfigurationErrors(IEnumerable<string> failures)
    {
        var lines = new List<string> { "Configuration is invalid:" };
        foreach (var failure in failures)
        {
            lines.Add("  " + failure);
        }

        return WriteFailure(CommandErrorCodes.InvalidConfiguration, lines);
    }

    internal static int WriteException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return WriteFailure(CommandErrorCodes.CommandFailed, [exception.Message]);
    }

    private static int WriteFailure(string code, IReadOnlyList<string> lines)
    {
        if (CommandOutputScope.Current is JsonCommandOutput json)
        {
            json.SetCode(code);
        }

        var redactor = CommandOutputScope.Redactor;
        foreach (var line in lines)
        {
            var text = redactor?.Redact(line) ?? line;
            if (CommandOutputScope.Current is { } output)
            {
                output.WriteError(text);
            }
            else
            {
                Console.Error.WriteLine(text);
            }
        }

        return ExitCodes.Error;
    }

    private static void FlushLogs(IServiceProvider services)
    {
        foreach (var flusher in services.GetServices<ILogFlusher>())
        {
            try
            {
                flusher.Flush();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Console.Error.WriteLine("WorkerKit log flush failed: " + exception.Message);
            }
        }
    }
}

using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli;
using WorkerKit.Hosting;

using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
namespace WorkerKit.Hosting.Cli.Commands;

internal static class RunCommand
{
    public static Command Create(WorkerHostPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var command = new Command("run", "Start the worker host and block until shutdown.");
        // Host configuration switches such as --Worker:PollIntervalSeconds 30 are forwarded to the generic host.
        command.TreatUnmatchedTokensAsErrors = false;
        command.SetAction((_, cancellationToken) => ExecuteAsync(plan, cancellationToken));
        return command;
    }

    public static async Task<int> ExecuteAsync(WorkerHostPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var ownsHost = plan.PrebuiltHost is null;
        IHost? host = null;
        var aborted = false;
        var testServer = false;
        try
        {
            host = plan.PrebuiltHost ?? plan.BuildHost(enableTelemetry: true, forRun: true);
            // Captured before the host starts: when startup fails, the host disposes its service provider,
            // and asking it for IServer afterwards throws ObjectDisposedException.
            testServer = IsAspNetCoreTestServer(host.Services);
            var redactor = host.Services.GetService<IRedactor>();
            var failures = new List<string>();
            failures.AddRange(AgentCommandValidation.Failures(host.Services));
            failures.AddRange(StartupValidation.GetFailures(host.Services));
            if (failures.Count > 0)
            {
                var validationException = new OptionsValidationException("Configuration", typeof(WorkerCommandCatalog), failures);
                if (testServer)
                {
                    // WebApplicationFactory<TEntryPoint> expects a startup validation failure to escape the entry point.
                    // The outer catch below records it again; MarkFailed keeps the first exception, so this is harmless.
                    HostAbortSignal.MarkFailed(validationException);
                    throw validationException;
                }

                WriteError(validationException, redactor);
                return ExitCodes.Error;
            }

            var instance = host.Services.GetRequiredService<IInstanceContext>();
            var requireLock = host.Services.GetRequiredService<IOptions<InstanceOptions>>().Value.RequireLock;
            // Disposed before the host (reverse order of the using declarations). Connector commands and check-config do not lock.
            // ASP.NET Core TestServer hosts (WebApplicationFactory) run in parallel inside one process and never
            // own the instance, so they do not take the instance lock.
            using var instanceLock = requireLock && !testServer ? InstanceLock.Acquire(instance) : null;
            var application = host.Services.GetRequiredService<WorkerAppIdentity>();
            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(application.Name);
            var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            lifetime.ApplicationStarted.Register(() =>
                logger.LogInformation("Worker host started for instance {InstanceName}", instance.InstanceName));
            lifetime.ApplicationStopping.Register(() => logger.LogInformation("Worker host is shutting down"));
            lifetime.ApplicationStopped.Register(() => logger.LogInformation("Worker host stopped"));

            try
            {
                if (testServer)
                {
                    // IHost.RunAsync disposes the host in its finally block, also when startup fails. On
                    // WebApplicationFactory<TEntryPoint> the captured host is still needed afterwards:
                    // DeferredHost.StartAsync resolves IHostApplicationLifetime from its services before it
                    // observes the entry point failure. Disposing here races with that call and replaces the
                    // startup exception with ObjectDisposedException. Start and wait without disposing; the
                    // factory (or the owner of a prebuilt host) disposes the host later.
                    await host.StartAsync(cancellationToken).ConfigureAwait(false);
                    await host.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await host.RunAsync(cancellationToken).ConfigureAwait(false);
                }

                return ExitCodes.Success;
            }
            catch (OperationCanceledException)
            {
                return ExitCodes.Success;
            }
            catch (HostAbortedException)
            {
                // Thrown by the ASP.NET Core HostFactoryResolver (WebApplicationFactory) after it captured the started host.
                aborted = true;
                HostAbortSignal.MarkAborted();
                throw;
            }
            catch (Exception exception) when (testServer)
            {
                // WebApplicationFactory<TEntryPoint> expects a startup failure to escape the entry point.
                // Returning an exit code would make RunWorkerKitAsync dispose the application, and the test would
                // see ObjectDisposedException instead of the original exception.
                // Record the failure before logging: on Windows the host has already disposed its logger providers
                // (including the EventLog provider), so logging can fail and must not replace the startup exception.
                HostAbortSignal.MarkFailed(exception);
                TryLogCritical(logger, exception);
                throw;
            }
            catch (Exception exception)
            {
                TryLogCritical(logger, exception);
                WriteError(exception, redactor);
                return ExitCodes.Error;
            }
        }
        catch (HostAbortedException)
        {
            aborted = true;
            HostAbortSignal.MarkAborted();
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException && testServer)
        {
            // Failure before the host started (for example resolving services or acquiring the instance lock) on TestServer.
            HostAbortSignal.MarkFailed(exception);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            WriteError(exception, host?.Services.GetService<IRedactor>());
            return ExitCodes.Error;
        }
        finally
        {
            // The test host captured by WebApplicationFactory keeps using the service provider after the abort.
            // On TestServer it also needs the provider after a startup failure, so the entry point can report
            // the original exception; the factory disposes the captured host.
            if (ownsHost && !aborted && !(testServer && HostAbortSignal.Failure is not null))
            {
                host?.Dispose();
            }
        }
    }

    /// <summary>
    /// Logs the host failure at critical level. When <c>host.RunAsync</c> fails during startup, the generic host
    /// disposes its service provider, and with it the logger providers, before rethrowing. A disposed provider
    /// (for example the Windows EventLog provider) then throws <see cref="ObjectDisposedException"/>, which
    /// <see cref="ILogger"/> reports as an <see cref="AggregateException"/>. That logging failure is ignored so the
    /// original host exception is preserved. Any other logging failure still propagates.
    /// </summary>
    private static void TryLogCritical(ILogger logger, Exception exception)
    {
        try
        {
            logger.LogCritical(exception, "Worker host terminated");
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException aggregate) when (IsDisposedLoggerFailure(aggregate))
        {
        }
    }

    private static bool IsDisposedLoggerFailure(AggregateException exception)
    {
        var inner = exception.Flatten().InnerExceptions;
        return inner.Count > 0 && inner.All(static item => item is ObjectDisposedException);
    }

    private const string ServerServiceTypeName = "Microsoft.AspNetCore.Hosting.Server.IServer";
    private const string TestServerTypeName = "Microsoft.AspNetCore.TestHost.TestServer";

    /// <summary>
    /// True when <paramref name="services"/> hosts ASP.NET Core on <c>Microsoft.AspNetCore.TestHost.TestServer</c>.
    /// Resolved by type name so WorkerKit.Hosting needs no reference to ASP.NET Core.
    /// </summary>
    internal static bool IsAspNetCoreTestServer(IServiceProvider services)
    {
        // Type.GetType does not load assemblies; Microsoft.AspNetCore.TestHost.TestServer implements IServer,
        // so the interface assembly is loaded whenever a TestServer can be registered.
        var serverType = Type.GetType(ServerServiceTypeName + ", Microsoft.AspNetCore.Hosting.Server.Abstractions", throwOnError: false);

        if (serverType is null)
        {
            return false;
        }

        var server = services.GetService(serverType);
        return server is not null
            && string.Equals(server.GetType().FullName, TestServerTypeName, StringComparison.Ordinal);
    }

    private static void WriteError(Exception exception, IRedactor? redactor)
    {
        string Redact(string text) => redactor?.Redact(text) ?? text;
        if (exception is OptionsValidationException options)
        {
            Console.Error.WriteLine(Redact("Configuration is invalid:"));
            foreach (var failure in options.Failures)
            {
                Console.Error.WriteLine(Redact("  " + failure));
            }

            return;
        }

        Console.Error.WriteLine(Redact(exception.Message));
    }
}

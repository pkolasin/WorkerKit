namespace WorkerKit.Hosting;

/// <summary>Applies WorkerKit host setup to an existing <see cref="IHostApplicationBuilder"/>.</summary>
public static class WorkerHostBuilderExtensions
{
    /// <summary>
    /// Resolves the instance, loads instance configuration, and registers framework services on
    /// <paramref name="builder"/>. An ASP.NET Core host can call this with
    /// <see cref="WorkerHostOptions.HttpHealthListener"/> set to false and map health on Kestrel.
    /// </summary>
    /// <param name="builder">Host builder that receives the WorkerKit registrations.</param>
    /// <param name="args">Arguments used for instance resolution and host configuration.</param>
    /// <param name="configure">Optional callback that fills <see cref="WorkerHostOptions"/>.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="args"/> is null.</exception>
    /// <remarks>
    /// Telemetry is registered only when <see cref="WorkerHostOptions.EnableTelemetry"/> is true.
    /// File logging is registered after the option callback, so a caller that needs to replace the
    /// built-in provider should register <c>ILogFileLocation</c> before this call or call
    /// <c>RemoveWorkerFileLogging</c> afterwards.
    /// </remarks>
    public static IHostApplicationBuilder AddWorkerKit(
        this IHostApplicationBuilder builder,
        string[] args,
        Action<WorkerHostOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(args);

        var options = new WorkerHostOptions();
        configure?.Invoke(options);
        WorkerHostSetup.Apply(builder, args, options, configureHost: null, configure: null);
        return builder;
    }
}

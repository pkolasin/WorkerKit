namespace WorkerKit.Hosting;

/// <summary>Adds commands to the WorkerKit command catalog from an <see cref="IHostApplicationBuilder"/>.</summary>
public static class WorkerCommandBuilderExtensions
{
    /// <summary>
    /// Configures the <see cref="WorkerCommands"/> catalog attached to <paramref name="builder"/>.
    /// </summary>
    /// <param name="builder">Host application builder, for example a <c>WebApplicationBuilder</c>.</param>
    /// <param name="configure">Callback that adds commands or groups to <see cref="WorkerCommands"/>.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// When a catalog is already attached, for example after <c>AddWorkerKitWebHost</c> or
    /// <see cref="WorkerCommands.AttachHostBuilder"/>, <paramref name="configure"/> runs immediately.
    /// Otherwise the callback is queued and runs, in registration order, when the catalog is attached.
    /// Callbacks queued through this method and through the <c>WebApplicationBuilder</c> overload in
    /// <c>WorkerKit.Hosting.AspNetCore</c> share one queue, so their relative order is preserved.
    /// </para>
    /// <para>
    /// A host built by a <see cref="WorkerAppBuilder"/> command (<c>ConfigureHost</c> or <c>UseHostBuilder</c>)
    /// is created after the command was selected, so queued callbacks can no longer add commands.
    /// Such a callback is not applied and a warning is logged. The warning is written to standard error through a temporary console logger and does not reach the host's logging, such as the file log or Serilog. Register those commands before the host is built,
    /// through <c>app.Commands</c>. A host that never attaches a command catalog, such as a plain
    /// <c>AddWorkerKit</c> host without the CLI, leaves queued callbacks unused.
    /// </para>
    /// </remarks>
    public static IHostApplicationBuilder ConfigureWorkerCommands(
        this IHostApplicationBuilder builder,
        Action<WorkerCommands> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var state = WorkerCommandConfiguratorState.GetOrCreate(builder.Services);
        if (state.Commands is { } commands)
        {
            configure(commands);
        }
        else if (state.CommandSelectedBeforeBuild)
        {
            WorkerCommandConfiguratorState.Warn(1);
        }
        else
        {
            state.Pending.Add(configure);
        }

        return builder;
    }
}

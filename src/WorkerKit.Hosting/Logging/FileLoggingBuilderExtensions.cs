using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Logging;

/// <summary>Registers the built-in rolling file logger.</summary>
public static class FileLoggingBuilderExtensions
{
    /// <summary>
    /// Registers <see cref="ILogFileLocation"/> and, when <c>LogFile:Enabled</c> is true, the <c>WorkerKitFile</c> provider.
    /// A caller that already registered <see cref="ILogFileLocation"/> keeps that registration. The built-in provider is not added.
    /// </summary>
    /// <param name="builder">Host builder that receives the file logger.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    /// <remarks>
    /// <c>LogFile:Enabled</c> defaults to true. <c>LogFile:Path</c> defaults to <c>logs/worker-.json</c> and is rooted at the instance directory.
    /// The provider reads <see cref="LogFileOptions"/> when the host is built.
    /// </remarks>
    public static IHostApplicationBuilder AddWorkerFileLogging(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Any(static descriptor => descriptor.ServiceType == typeof(ILogFileLocation)))
        {
            return builder;
        }

        builder.Services.AddSingleton<ILogFileLocation, BuiltInLogFileLocation>();
        var enabled = builder.Configuration.GetValue(LogFileOptions.SectionName + ":Enabled", true);
        if (!enabled)
        {
            return builder;
        }

        builder.Services.AddSingleton<FileLoggerProvider>();
        builder.Services.AddSingleton<ILoggerProvider>(static services => services.GetRequiredService<FileLoggerProvider>());
        builder.Services.AddSingleton<ILogFlusher>(static services => services.GetRequiredService<FileLoggerProvider>());
        return builder;
    }
}

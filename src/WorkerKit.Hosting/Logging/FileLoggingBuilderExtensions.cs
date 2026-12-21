using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Configuration;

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
        var enabled = ConfigurationValues.GetBoolean(builder.Configuration, LogFileOptions.SectionName + ":Enabled", true);
        if (!enabled)
        {
            return builder;
        }

        builder.Services.AddSingleton<FileLoggerProvider>();
        builder.Services.AddSingleton<ILoggerProvider>(static services => services.GetRequiredService<FileLoggerProvider>());
        builder.Services.AddSingleton<ILogFlusher>(static services => services.GetRequiredService<FileLoggerProvider>());
        return builder;
    }

    /// <summary>
    /// Removes the built-in file provider and its <see cref="ILogFileLocation"/> so a replacement writer can take over.
    /// </summary>
    /// <param name="builder">Host builder whose built-in file logger should be removed.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    /// <remarks>
    /// A logging package can call this from <c>ConfigureHost</c> or after <see cref="WorkerHostBuilder"/> returns.
    /// When the built-in provider was never added, the builder is left unchanged.
    /// The replacement writer registers its own <see cref="ILogFileLocation"/> and <see cref="ILogFlusher"/>.
    /// </remarks>
    public static IHostApplicationBuilder RemoveWorkerFileLogging(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        RemoveBuiltInFileLogging(builder.Services);
        return builder;
    }

    private static void RemoveBuiltInFileLogging(IServiceCollection services)
    {
        var builtIn = services.Any(static descriptor =>
            descriptor.ServiceType == typeof(FileLoggerProvider)
            || descriptor.ImplementationType == typeof(BuiltInLogFileLocation));
        if (!builtIn)
        {
            return;
        }

        for (var index = services.Count - 1; index >= 0; index--)
        {
            var descriptor = services[index];
            if (descriptor.ServiceType == typeof(FileLoggerProvider)
                || descriptor.ImplementationType == typeof(BuiltInLogFileLocation)
                || descriptor.ImplementationType == typeof(FileLoggerProvider))
            {
                services.RemoveAt(index);
                continue;
            }

            // The provider is also registered as ILoggerProvider and ILogFlusher through factories
            // that close over FileLoggerProvider. Those factories have no implementation type.
            if ((descriptor.ServiceType == typeof(ILoggerProvider) || descriptor.ServiceType == typeof(ILogFlusher))
                && descriptor.ImplementationFactory is not null
                && descriptor.ImplementationType is null
                && descriptor.ImplementationInstance is null
                && FactoryResolvesFileLogger(descriptor))
            {
                services.RemoveAt(index);
            }
        }
    }

    private static bool FactoryResolvesFileLogger(ServiceDescriptor descriptor)
    {
        // Static lambdas compile to a nested type whose declaring type is this class.
        var declaring = descriptor.ImplementationFactory?.Method.DeclaringType;
        return declaring == typeof(FileLoggingBuilderExtensions)
            || declaring?.DeclaringType == typeof(FileLoggingBuilderExtensions);
    }
}

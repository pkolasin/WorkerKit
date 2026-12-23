using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Hosting.Logging;

/// <summary>Manages the built-in console logger provider for WorkerKit hosts.</summary>
public static class ConsoleLoggingBuilderExtensions
{
    /// <summary>
    /// Removes the built-in Microsoft.Extensions.Logging console provider (including WorkerKit's suppression wrapper)
    /// so a replacement logging provider such as Serilog can own console output.
    /// </summary>
    /// <param name="builder">Host builder whose built-in console logger should be removed.</param>
    /// <returns><paramref name="builder"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    public static IHostApplicationBuilder RemoveWorkerConsoleLogging(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        RemoveBuiltInConsoleLogging(builder.Services);
        return builder;
    }

    internal static void WrapConsoleLoggerProvider(IServiceCollection services)
    {
        for (var index = 0; index < services.Count; index++)
        {
            var descriptor = services[index];
            if (descriptor.ServiceType != typeof(ILoggerProvider))
            {
                continue;
            }

            if (descriptor.ImplementationType == typeof(ConsoleLoggerProvider))
            {
                services[index] = ServiceDescriptor.Singleton<ILoggerProvider>(static sp =>
                    new GatedConsoleLoggerProvider(
                        ActivatorUtilities.CreateInstance<ConsoleLoggerProvider>(sp),
                        sp.GetRequiredService<IConsoleLogControl>()));
            }
            else if (descriptor.ImplementationInstance is ConsoleLoggerProvider instance)
            {
                services[index] = ServiceDescriptor.Singleton<ILoggerProvider>(sp =>
                    new GatedConsoleLoggerProvider(
                        instance,
                        sp.GetRequiredService<IConsoleLogControl>()));
            }
        }
    }

    private static void RemoveBuiltInConsoleLogging(IServiceCollection services)
    {
        for (var index = services.Count - 1; index >= 0; index--)
        {
            var descriptor = services[index];
            if (descriptor.ServiceType != typeof(ILoggerProvider))
            {
                continue;
            }

            if (descriptor.ImplementationType == typeof(ConsoleLoggerProvider)
                || descriptor.ImplementationInstance is ConsoleLoggerProvider
                || descriptor.ImplementationType == typeof(GatedConsoleLoggerProvider)
                || descriptor.ImplementationInstance is GatedConsoleLoggerProvider
                || FactoryResolvesGatedConsoleLogger(descriptor))
            {
                services.RemoveAt(index);
            }
        }
    }

    private static bool FactoryResolvesGatedConsoleLogger(ServiceDescriptor descriptor)
    {
        var declaring = descriptor.ImplementationFactory?.Method.DeclaringType;
        return declaring == typeof(ConsoleLoggingBuilderExtensions)
            || declaring?.DeclaringType == typeof(ConsoleLoggingBuilderExtensions);
    }
}

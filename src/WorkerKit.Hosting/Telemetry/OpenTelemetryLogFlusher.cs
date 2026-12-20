using OpenTelemetry.Logs;
using WorkerKit.Hosting.Logging;

namespace WorkerKit.Hosting.Telemetry;

/// <summary>Flushes the OpenTelemetry log exporter.</summary>
internal sealed class OpenTelemetryLogFlusher : ILogFlusher
{
    private readonly IServiceProvider _services;

    public OpenTelemetryLogFlusher(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    public void Flush()
    {
        try
        {
            _services.GetService<LoggerProvider>()?.ForceFlush(TelemetryShutdown.FlushTimeoutMilliseconds);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Console.Error.WriteLine("WorkerKit log flush failed: " + exception.Message);
        }
    }
}

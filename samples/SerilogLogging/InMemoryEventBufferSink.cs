using Serilog.Core;
using Serilog.Events;

namespace WorkerKit.Samples.SerilogLogging;

/// <summary>
/// Minimal, thread-safe custom <see cref="ILogEventSink"/> registered through
/// <c>AddWorkerSerilog((services, cfg) =&gt; ...)</c> without Docker or external services.
/// </summary>
public sealed class InMemoryEventBufferSink : ILogEventSink
{
    private const int MaxEntries = 200;
    private readonly object _gate = new();
    private readonly List<CapturedLogEntry> _entries = [];

    public IReadOnlyList<CapturedLogEntry> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries];
        }
    }

    public void Emit(LogEvent logEvent)
    {
        var application = ReadScalar(logEvent, "Application");
        var instance = ReadScalar(logEvent, "Instance");
        var entry = new CapturedLogEntry(
            logEvent.Timestamp,
            logEvent.Level.ToString(),
            logEvent.RenderMessage(),
            application,
            instance);

        lock (_gate)
        {
            if (_entries.Count >= MaxEntries)
            {
                _entries.RemoveAt(0);
            }

            _entries.Add(entry);
        }
    }

    private static string? ReadScalar(LogEvent logEvent, string name)
    {
        if (logEvent.Properties.TryGetValue(name, out var value) && value is ScalarValue scalar)
        {
            return scalar.Value?.ToString();
        }

        return null;
    }
}

public sealed record CapturedLogEntry(
    DateTimeOffset Timestamp,
    string Level,
    string Message,
    string? Application,
    string? Instance);

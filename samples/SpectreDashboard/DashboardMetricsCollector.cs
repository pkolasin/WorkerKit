using WorkerKit.Hosting.Telemetry;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>
/// Collects <see cref="WorkerTelemetry.MeterName"/> (<c>"WorkerKit"</c>) metrics in-process via <see cref="MeterListener"/>.
/// </summary>
public sealed class DashboardMetricsCollector : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, WorkerMetricAccumulator> _workers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _healthStatuses = new(StringComparer.Ordinal);
    private readonly MeterListener _listener;

    public DashboardMetricsCollector()
    {
        _listener = new MeterListener
        {
            InstrumentPublished = static (instrument, listener) =>
            {
                if (string.Equals(instrument.Meter.Name, WorkerTelemetry.MeterName, StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };

        _listener.SetMeasurementEventCallback<int>(OnIntMeasurement);
        _listener.SetMeasurementEventCallback<long>(OnLongMeasurement);
        _listener.SetMeasurementEventCallback<double>(OnDoubleMeasurement);
        _listener.Start();
    }

    /// <summary>Polls observable gauges and returns an immutable snapshot of collected metrics.</summary>
    public DashboardMetricsSnapshot Capture()
    {
        _listener.RecordObservableInstruments();

        lock (_gate)
        {
            var metrics = _workers
                .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                .Select(static pair => pair.Value.ToRecord(pair.Key))
                .ToArray();

            var health = new Dictionary<string, int>(_healthStatuses, StringComparer.Ordinal);
            return new DashboardMetricsSnapshot(metrics, health);
        }
    }

    public void Dispose() => _listener.Dispose();

    private void OnIntMeasurement(
        Instrument instrument,
        int measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        _ = state;
        if (string.Equals(instrument.Name, "worker.health.status", StringComparison.Ordinal))
        {
            var check = ReadTag(tags, "check") ?? "report";
            lock (_gate)
            {
                _healthStatuses[check] = measurement;
            }
        }
    }

    private void OnLongMeasurement(
        Instrument instrument,
        long measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        _ = state;
        var worker = ReadTag(tags, "worker");
        if (string.IsNullOrWhiteSpace(worker))
        {
            return;
        }

        lock (_gate)
        {
            var acc = GetOrCreate(worker);
            switch (instrument.Name)
            {
                case "worker.iterations":
                    acc.Iterations += measurement;
                    if (string.Equals(ReadTag(tags, "outcome"), "failure", StringComparison.OrdinalIgnoreCase))
                    {
                        acc.FailedIterations += measurement;
                    }
                    break;
                case "worker.items.processed":
                    acc.ItemsProcessed += measurement;
                    break;
                case WorkerTelemetry.QueuePendingName:
                    acc.QueuePending = measurement;
                    break;
                case "worker.last_success.time":
                    acc.LastSuccessUtc = DateTimeOffset.FromUnixTimeSeconds(measurement);
                    break;
            }
        }
    }

    private void OnDoubleMeasurement(
        Instrument instrument,
        double measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        _ = state;
        if (!string.Equals(instrument.Name, "worker.iteration.duration", StringComparison.Ordinal))
        {
            return;
        }

        var worker = ReadTag(tags, "worker");
        if (string.IsNullOrWhiteSpace(worker))
        {
            return;
        }

        var durationMs = measurement * 1000.0;
        lock (_gate)
        {
            var acc = GetOrCreate(worker);
            acc.DurationSumMs += durationMs;
            acc.DurationSamples++;
            acc.LastDurationMs = durationMs;
        }
    }

    private WorkerMetricAccumulator GetOrCreate(string worker)
    {
        if (!_workers.TryGetValue(worker, out var acc))
        {
            acc = new WorkerMetricAccumulator();
            _workers[worker] = acc;
        }

        return acc;
    }

    private static string? ReadTag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string key)
    {
        foreach (var tag in tags)
        {
            if (string.Equals(tag.Key, key, StringComparison.Ordinal))
            {
                return tag.Value?.ToString();
            }
        }

        return null;
    }

    private sealed class WorkerMetricAccumulator
    {
        public long Iterations;
        public long FailedIterations;
        public long ItemsProcessed;
        public double DurationSumMs;
        public long DurationSamples;
        public double LastDurationMs;
        public long? QueuePending;
        public DateTimeOffset? LastSuccessUtc;

        public DashboardWorkerMetric ToRecord(string worker) => new(
            Worker: worker,
            Iterations: Iterations,
            FailedIterations: FailedIterations,
            ItemsProcessed: ItemsProcessed,
            AvgDurationMs: DurationSamples > 0 ? Math.Round(DurationSumMs / DurationSamples, 2) : 0,
            LastDurationMs: Math.Round(LastDurationMs, 2),
            QueuePending: QueuePending,
            LastSuccessUtc: LastSuccessUtc);
    }
}

/// <summary>Snapshot returned by <see cref="DashboardMetricsCollector.Capture"/>.</summary>
public sealed record DashboardMetricsSnapshot(
    IReadOnlyList<DashboardWorkerMetric> Workers,
    IReadOnlyDictionary<string, int> HealthStatusGauge);

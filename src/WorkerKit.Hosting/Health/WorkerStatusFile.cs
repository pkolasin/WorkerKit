using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Abstractions.Security;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Reads, writes, evaluates, serializes, and formats <c>workers.json</c> in the instance directory.
/// </summary>
public static class WorkerStatusFile
{
    /// <summary>File name inside the instance directory. The value is <c>workers.json</c>.</summary>
    public const string FileName = "workers.json";

    /// <summary>Full path of <c>workers.json</c> for <paramref name="instance"/>.</summary>
    /// <param name="instance">Instance whose directory holds the file.</param>
    /// <returns><see cref="IInstanceContext.InstanceDirectory"/> combined with <see cref="FileName"/>.</returns>
    public static string GetPath(IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Path.Combine(instance.InstanceDirectory, FileName);
    }

    /// <summary>Builds a <see cref="WorkerStatusDocument"/> from <paramref name="snapshots"/>.</summary>
    /// <param name="snapshots">Worker snapshots to include.</param>
    /// <param name="instanceName">Instance name.</param>
    /// <param name="version">Application version.</param>
    /// <param name="timestamp">UTC instant of the snapshot.</param>
    /// <param name="publisherPeriodSeconds">Publisher period in seconds.</param>
    /// <param name="redactor">Optional redactor applied to errors and detail values.</param>
    /// <returns>The populated document ordered by worker name.</returns>
    public static WorkerStatusDocument Create(
        IEnumerable<WorkerStatusSnapshot> snapshots,
        string instanceName,
        string version,
        DateTimeOffset timestamp,
        int publisherPeriodSeconds,
        IRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        var list = snapshots as IReadOnlyList<WorkerStatusSnapshot> ?? [.. snapshots];
        var overall = WorkerStatusRules.Aggregate(list);
        var entries = new List<WorkerStatusEntry>(list.Count);

        foreach (var snapshot in list)
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in snapshot.Details)
            {
                details[key] = redactor is null ? value : redactor.Redact(value);
            }

            entries.Add(new WorkerStatusEntry
            {
                Name = snapshot.Name,
                Kind = snapshot.Kind.ToString(),
                Type = snapshot.Type,
                State = snapshot.State.ToString(),
                Since = snapshot.Since.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                LastActivity = snapshot.LastActivity?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                LastSuccess = snapshot.LastSuccess?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                LastError = snapshot.LastError is null ? null : (redactor is null ? snapshot.LastError : redactor.Redact(snapshot.LastError)),
                RestartCount = snapshot.RestartCount,
                ConsecutiveFailures = snapshot.ConsecutiveFailures,
                Details = details,
            });
        }

        entries.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));

        return new WorkerStatusDocument
        {
            Status = overall.ToString(),
            Timestamp = timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            PublisherPeriodSeconds = publisherPeriodSeconds,
            Instance = instanceName,
            Version = version,
            Workers = entries,
        };
    }

    /// <summary>Serializes <paramref name="document"/> to JSON using source generation.</summary>
    /// <param name="document">Document to serialize.</param>
    /// <param name="includeWorkers">When <see langword="false"/>, omits the <c>workers</c> array (summary-only response).</param>
    /// <returns>Compact UTF-8 JSON string.</returns>
    public static string Serialize(WorkerStatusDocument document, bool includeWorkers = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!includeWorkers)
        {
            var summary = new WorkerStatusSummaryDocument
            {
                Status = document.Status,
                Timestamp = document.Timestamp,
                Instance = document.Instance,
                Version = document.Version,
            };
            return JsonSerializer.Serialize(summary, WorkerStatusJsonContext.Default.WorkerStatusSummaryDocument);
        }

        return JsonSerializer.Serialize(document, WorkerStatusJsonContext.Default.WorkerStatusDocument);
    }

    /// <summary>Atomically writes <paramref name="document"/> to <paramref name="path"/> via a temp file and move.</summary>
    /// <param name="path">Destination file path.</param>
    /// <param name="document">Document to write.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public static async Task WriteAsync(string path, WorkerStatusDocument document, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(document);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = Serialize(document, includeWorkers: true);
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }

            throw;
        }
    }

    /// <summary>Reads <paramref name="path"/> and evaluates its freshness and overall status.</summary>
    /// <param name="path">Path to <c>workers.json</c>.</param>
    /// <param name="options">Health options providing staleness factor and fallback publisher period.</param>
    /// <param name="utcNow">Current UTC timestamp.</param>
    /// <returns>The evaluated <see cref="WorkerStatusReadResult"/>.</returns>
    public static WorkerStatusReadResult Evaluate(string path, HealthOptions options, DateTimeOffset utcNow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);

        if (!File.Exists(path))
        {
            return new WorkerStatusReadResult(
                WorkerStatusReadKind.Missing,
                document: null,
                age: TimeSpan.Zero,
                staleAfter: TimeSpan.Zero,
                message: $"Worker status file was not found at '{path}'.",
                exitCode: HealthExitCodes.Missing);
        }

        WorkerStatusDocument? document;
        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            document = JsonSerializer.Deserialize(json, WorkerStatusJsonContext.Default.WorkerStatusDocument);
        }
        catch (Exception exception)
        {
            return new WorkerStatusReadResult(
                WorkerStatusReadKind.Unreadable,
                document: null,
                age: TimeSpan.Zero,
                staleAfter: TimeSpan.Zero,
                message: $"Worker status file '{path}' could not be read: {exception.Message}",
                exitCode: HealthExitCodes.Unreadable);
        }

        if (document is null
            || string.IsNullOrWhiteSpace(document.Status)
            || !DateTimeOffset.TryParse(document.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var publishedAt))
        {
            return new WorkerStatusReadResult(
                WorkerStatusReadKind.Unreadable,
                document: null,
                age: TimeSpan.Zero,
                staleAfter: TimeSpan.Zero,
                message: $"Worker status file '{path}' is not a valid worker status document.",
                exitCode: HealthExitCodes.Unreadable);
        }

        var periodSeconds = document.PublisherPeriodSeconds > 0
            ? document.PublisherPeriodSeconds
            : Math.Max(1, options.PublisherPeriodSeconds);
        var multiplier = options.FileStaleMultiplier < 1 ? 1 : options.FileStaleMultiplier;
        var staleAfter = TimeSpan.FromSeconds((double)periodSeconds * multiplier);
        var age = utcNow > publishedAt ? utcNow - publishedAt : TimeSpan.Zero;

        if (age > staleAfter)
        {
            return new WorkerStatusReadResult(
                WorkerStatusReadKind.Stale,
                document,
                age,
                staleAfter,
                $"Worker status file is stale (age {age:c}, threshold {staleAfter:c}).",
                HealthExitCodes.Stale);
        }

        var exitCode = document.Status switch
        {
            nameof(HealthStatus.Healthy) or nameof(HealthStatus.Degraded) => HealthExitCodes.Ok,
            _ => HealthExitCodes.Unhealthy,
        };

        var message = exitCode == HealthExitCodes.Ok
            ? $"Worker status is {document.Status} ({document.Workers.Count} worker(s))."
            : $"Worker status is {document.Status}.";

        return new WorkerStatusReadResult(
            WorkerStatusReadKind.Fresh,
            document,
            age,
            staleAfter,
            message,
            exitCode);
    }

    /// <summary>Formats <paramref name="document"/> as human-readable text for CLI output.</summary>
    /// <param name="document">Document to format.</param>
    /// <returns>Multi-line text summary.</returns>
    public static string Format(WorkerStatusDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sb = new StringBuilder();
        sb.AppendLine($"Status: {document.Status}");
        sb.AppendLine($"Instance: {document.Instance}");
        sb.AppendLine($"Version: {document.Version}");
        sb.AppendLine($"Timestamp: {document.Timestamp}");
        sb.AppendLine($"Workers: {document.Workers.Count}");

        foreach (var w in document.Workers)
        {
            var typePart = string.IsNullOrWhiteSpace(w.Type) ? "" : $" type={w.Type}";
            var restartsPart = w.RestartCount > 0 ? $" restarts={w.RestartCount}" : "";
            var failPart = w.ConsecutiveFailures > 0 ? $" failures={w.ConsecutiveFailures}" : "";
            var errorPart = string.IsNullOrWhiteSpace(w.LastError) ? "" : $" error=\"{w.LastError}\"";
            sb.AppendLine($"  {w.Name} [{w.Kind}{typePart}] {w.State} since={w.Since}{restartsPart}{failPart}{errorPart}");
        }

        return sb.ToString().TrimEnd();
    }
}

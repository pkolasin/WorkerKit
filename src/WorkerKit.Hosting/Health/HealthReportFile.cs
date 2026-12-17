using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Reads and writes <c>health.json</c> in the instance directory.
/// The write goes to a temporary file in that directory, is flushed, and is then moved over the destination,
/// so a reader sees the previous document or the new one.
/// </summary>
public static class HealthReportFile
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    /// <summary>File name inside the instance directory. The value is <c>health.json</c>.</summary>
    public const string FileName = "health.json";

    /// <summary>Full path of <c>health.json</c> for <paramref name="instance"/>.</summary>
    /// <param name="instance">Instance whose directory holds the file.</param>
    /// <returns><see cref="IInstanceContext.InstanceDirectory"/> combined with <see cref="FileName"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is null.</exception>
    public static string GetPath(IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Path.Combine(instance.InstanceDirectory, FileName);
    }

    /// <summary>
    /// Builds a document from <paramref name="report"/>.
    /// Descriptions pass through <paramref name="redactor"/>. Exception objects and check data are omitted.
    /// </summary>
    /// <param name="report">Report published by the health check service.</param>
    /// <param name="instanceName">Value of <see cref="HealthReportFileDocument.Instance"/>.</param>
    /// <param name="version">Value of <see cref="HealthReportFileDocument.Version"/>.</param>
    /// <param name="timestamp">UTC instant stored as <see cref="HealthReportFileDocument.Timestamp"/>.</param>
    /// <param name="publisherPeriodSeconds">Value of <see cref="HealthReportFileDocument.PublisherPeriodSeconds"/>.</param>
    /// <param name="redactor">Removes secret values from descriptions.</param>
    /// <returns>The document, with entries ordered by name.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="report"/>, <paramref name="instanceName"/>, <paramref name="version"/>, or <paramref name="redactor"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="instanceName"/> or <paramref name="version"/> is empty or white space.
    /// </exception>
    public static HealthReportFileDocument Create(
        HealthReport report,
        string instanceName,
        string version,
        DateTimeOffset timestamp,
        int publisherPeriodSeconds,
        IRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(redactor);

        var entries = new List<HealthReportFileEntry>(report.Entries.Count);
        foreach (var (name, entry) in report.Entries)
        {
            entries.Add(new HealthReportFileEntry
            {
                Name = name,
                Status = entry.Status.ToString(),
                Description = redactor.Redact(entry.Description),
                Duration = entry.Duration.ToString("c", CultureInfo.InvariantCulture),
            });
        }

        entries.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return new HealthReportFileDocument
        {
            Status = report.Status.ToString(),
            Timestamp = FormatTimestamp(timestamp),
            PublisherPeriodSeconds = publisherPeriodSeconds,
            Instance = instanceName,
            Version = version,
            Entries = entries,
        };
    }

    /// <summary>
    /// Writes <paramref name="document"/> to <paramref name="path"/> by flushing a temporary file and moving it into place.
    /// </summary>
    /// <param name="path">Destination path. Its directory is created when missing.</param>
    /// <param name="document">Document to serialize.</param>
    /// <param name="cancellationToken">Cancels the write. A cancelled write leaves the previous destination in place.</param>
    /// <returns>A task that completes when the destination has been replaced.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is null, empty, or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static async Task WriteAsync(string path, HealthReportFileDocument document, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(document);
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }

        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var json = JsonSerializer.Serialize(document, JsonOptions).ReplaceLineEndings("\n");
            if (!json.EndsWith('\n'))
            {
                json += "\n";
            }

            await using (var stream = new FileStream(
                temp,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous))
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(true);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>
    /// Reads <paramref name="path"/> and decides whether it is fresh.
    /// A timestamp in the future counts as age zero. The file is stale when its age is greater than
    /// the period multiplied by <see cref="HealthOptions.FileStaleMultiplier"/>.
    /// The period is <see cref="HealthReportFileDocument.PublisherPeriodSeconds"/> when that value is positive,
    /// and <see cref="HealthOptions.PublisherPeriodSeconds"/> otherwise.
    /// </summary>
    /// <param name="path">Path of <c>health.json</c>.</param>
    /// <param name="options">Current health options. The multiplier always comes from here.</param>
    /// <param name="utcNow">Clock reading used to compute the age.</param>
    /// <returns>The evaluation. <see cref="HealthReportFileEvaluation.ExitCode"/> is a <see cref="HealthExitCodes"/> value.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is null, empty, or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    public static HealthReportFileEvaluation Evaluate(string path, HealthOptions options, DateTimeOffset utcNow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);
        if (!File.Exists(path))
        {
            return new HealthReportFileEvaluation(
                HealthReportFileKind.Missing,
                null,
                TimeSpan.Zero,
                TimeSpan.Zero,
                "health.json is missing from the instance directory.",
                HealthExitCodes.Missing);
        }

        HealthReportFileDocument document;
        try
        {
            document = JsonSerializer.Deserialize<HealthReportFileDocument>(File.ReadAllText(path), JsonOptions)
                ?? throw new JsonException("health.json was empty.");
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new HealthReportFileEvaluation(
                HealthReportFileKind.Unreadable,
                null,
                TimeSpan.Zero,
                TimeSpan.Zero,
                "health.json could not be read.",
                HealthExitCodes.Unreadable);
        }

        if (string.IsNullOrWhiteSpace(document.Status)
            || !TryParseTimestamp(document.Timestamp, out var timestamp))
        {
            return new HealthReportFileEvaluation(
                HealthReportFileKind.Unreadable,
                null,
                TimeSpan.Zero,
                TimeSpan.Zero,
                "health.json could not be read.",
                HealthExitCodes.Unreadable);
        }

        var periodSeconds = document.PublisherPeriodSeconds > 0
            ? document.PublisherPeriodSeconds
            : options.PublisherPeriodSeconds;
        var multiplier = options.FileStaleMultiplier < 1 ? 1 : options.FileStaleMultiplier;
        var staleAfter = TimeSpan.FromSeconds((double)periodSeconds * multiplier);
        var age = utcNow.ToUniversalTime() - timestamp.ToUniversalTime();
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        if (age > staleAfter)
        {
            return new HealthReportFileEvaluation(
                HealthReportFileKind.Stale,
                document,
                age,
                staleAfter,
                "health.json is stale. Age is "
                    + age.ToString("c", CultureInfo.InvariantCulture)
                    + ", which is past "
                    + staleAfter.ToString("c", CultureInfo.InvariantCulture)
                    + ". Last status was "
                    + document.Status
                    + ".",
                HealthExitCodes.Stale);
        }

        if (document.Status is "Healthy" or "Degraded")
        {
            return new HealthReportFileEvaluation(
                HealthReportFileKind.Fresh,
                document,
                age,
                staleAfter,
                "Health status is " + document.Status + ".",
                HealthExitCodes.Ok);
        }

        return new HealthReportFileEvaluation(
            HealthReportFileKind.Fresh,
            document,
            age,
            staleAfter,
            "Health status is " + document.Status + ".",
            HealthExitCodes.Unhealthy);
    }

    /// <summary>Formats <paramref name="document"/> as one status line and one line per entry.</summary>
    /// <param name="document">Document to format.</param>
    /// <returns>The text form of the report.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static string Format(HealthReportFileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var builder = new StringBuilder();
        builder.Append(document.Status);
        foreach (var entry in document.Entries)
        {
            builder.AppendLine();
            builder.Append(entry.Name);
            builder.Append(' ');
            builder.Append(entry.Status);
            if (!string.IsNullOrEmpty(entry.Description))
            {
                builder.Append(' ');
                builder.Append(entry.Description);
            }

            if (!string.IsNullOrEmpty(entry.Duration))
            {
                builder.Append(' ');
                builder.Append(entry.Duration);
            }
        }

        return builder.ToString();
    }

    internal static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static bool TryParseTimestamp(string? text, out DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            timestamp = default;
            return false;
        }

        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out timestamp);
    }
}

using System.Text.RegularExpressions;
using WorkerKit.Hosting.Logging;

namespace WorkerKit.Logging.Serilog;

/// <summary>Flushes the Serilog rolling file before a short command returns.</summary>
internal sealed class SerilogLogFlusher : ILogFlusher
{
    private readonly ILogFileLocation _location;

    public SerilogLogFlusher(ILogFileLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        _location = location;
    }

    public void Flush()
    {
        if (!_location.IsEnabled || !Directory.Exists(_location.Directory))
        {
            return;
        }

        Regex pattern;
        try
        {
            pattern = new Regex(_location.FilePattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(_location.Directory))
        {
            if (!pattern.IsMatch(Path.GetFileName(path)))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                stream.Flush(flushToDisk: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("WorkerKit log flush failed: " + exception.Message);
            }
        }
    }
}

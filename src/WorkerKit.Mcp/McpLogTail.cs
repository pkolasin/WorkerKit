using System.Text;
using System.Text.RegularExpressions;
using WorkerKit.Abstractions.Security;

namespace WorkerKit.Mcp;

internal static class McpLogTail
{
    internal const int MaxBytes = 1024 * 1024;

    public static string Read(string directory, string filePattern, int lines, IRedactor redactor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePattern);
        ArgumentNullException.ThrowIfNull(redactor);
        if (!Directory.Exists(directory))
        {
            return "No log files are in the log directory.\n";
        }

        Regex pattern;
        try
        {
            pattern = new Regex(filePattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }
        catch (RegexParseException)
        {
            return "No log files are in the log directory.\n";
        }

        FileInfo? newest = null;
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var info = new FileInfo(path);
            if (!pattern.IsMatch(info.Name))
            {
                continue;
            }

            if (newest is null
                || info.LastWriteTimeUtc > newest.LastWriteTimeUtc
                || (info.LastWriteTimeUtc == newest.LastWriteTimeUtc
                    && string.CompareOrdinal(info.Name, newest.Name) > 0))
            {
                newest = info;
            }
        }

        if (newest is null)
        {
            return "No log files are in the log directory.\n";
        }

        var builder = new StringBuilder();
        foreach (var line in ReadLastLines(newest.FullName, McpCommandOptions.ClampLogTailLines(lines)))
        {
            builder.AppendLine(redactor.Redact(line));
        }

        return builder.ToString();
    }

    private static List<string> ReadLastLines(string path, int maxLines)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var length = stream.Length;
        if (length == 0)
        {
            return [];
        }

        var take = (int)Math.Min(length, MaxBytes);
        stream.Seek(length - take, SeekOrigin.Begin);
        var buffer = new byte[take];
        stream.ReadExactly(buffer);
        var text = Encoding.UTF8.GetString(buffer);
        if (length > take)
        {
            var newline = text.IndexOf('\n');
            text = newline >= 0 ? text[(newline + 1)..] : "";
        }

        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = text.Split('\n');
        var end = lines.Length;
        if (end > 0 && lines[end - 1].Length == 0)
        {
            end--;
        }

        var start = Math.Max(0, end - maxLines);
        var selected = new List<string>(end - start);
        for (var index = start; index < end; index++)
        {
            selected.Add(lines[index]);
        }

        return selected;
    }
}

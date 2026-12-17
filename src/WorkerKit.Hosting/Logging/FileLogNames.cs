using System.Globalization;
using System.Text.RegularExpressions;

namespace WorkerKit.Hosting.Logging;

internal static class FileLogNames
{
    public static (string Directory, string Stem, string Extension) Split(string resolvedPath)
    {
        var directory = Path.GetDirectoryName(resolvedPath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }

        var file = Path.GetFileName(resolvedPath);
        var extension = Path.GetExtension(file);
        var stem = Path.GetFileNameWithoutExtension(file);
        return (directory, stem, extension);
    }

    public static string Pattern(string stem, string extension) =>
        "^" + Regex.Escape(stem) + @"\d{8}(?:_\d{3})?" + Regex.Escape(extension) + "$";

    public static string Daily(string stem, string extension, DateOnly date) =>
        stem + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + extension;

    public static string Part(string stem, string extension, DateOnly date, int sequence) =>
        stem + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "_" + sequence.ToString("000", CultureInfo.InvariantCulture) + extension;

    public static string LockPath(string directory, string stem) =>
        Path.Combine(directory, stem + ".lock");

    public static bool TryParse(string name, string stem, string extension, out ParsedLogFile parsed)
    {
        parsed = default;
        if (!name.StartsWith(stem, StringComparison.Ordinal) || !name.EndsWith(extension, StringComparison.Ordinal))
        {
            return false;
        }

        var middle = name[stem.Length..^extension.Length];
        if (middle.Length == 8
            && DateOnly.TryParseExact(middle, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            parsed = new ParsedLogFile(date, 0);
            return true;
        }

        if (middle.Length == 12
            && middle[8] == '_'
            && int.TryParse(middle[9..], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            && sequence > 0
            && DateOnly.TryParseExact(middle[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            parsed = new ParsedLogFile(date, sequence);
            return true;
        }

        return false;
    }

    internal readonly record struct ParsedLogFile(DateOnly Date, int Sequence);
}

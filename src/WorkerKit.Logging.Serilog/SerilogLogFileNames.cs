using System.Text.RegularExpressions;

namespace WorkerKit.Logging.Serilog;

internal static class SerilogLogFileNames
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
}

using System.Text;

namespace WorkerKit.Hosting.Http;

/// <summary>Helpers for building REST request URIs with properly escaped query parameters.</summary>
public static class RestUri
{
    /// <summary>
    /// Appends non-null <paramref name="queryParameters"/> to <paramref name="path"/>, escaping both keys and values
    /// with <see cref="Uri.EscapeDataString(string)"/> while preserving any existing query string and fragment.
    /// </summary>
    /// <param name="path">Relative or absolute request path.</param>
    /// <param name="queryParameters">Optional key-value pairs to append. Entries with a null value are omitted.</param>
    /// <returns>The path with any non-null query parameters appended.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static string AppendQuery(string path, IEnumerable<KeyValuePair<string, string?>>? queryParameters)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (queryParameters is null)
        {
            return path;
        }

        var fragmentIndex = path.IndexOf('#');
        var basePart = fragmentIndex >= 0 ? path[..fragmentIndex] : path;
        var fragment = fragmentIndex >= 0 ? path[fragmentIndex..] : string.Empty;

        var hasQuery = basePart.Contains('?');
        var endsWithSeparator = basePart.EndsWith('?') || basePart.EndsWith('&');
        StringBuilder? builder = null;

        foreach (var (key, value) in queryParameters)
        {
            if (value is null)
            {
                continue;
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(queryParameters));

            if (builder is null)
            {
                builder = new StringBuilder(basePart.Length + 64);
                builder.Append(basePart);
            }

            if (!hasQuery)
            {
                builder.Append('?');
                hasQuery = true;
            }
            else if (!endsWithSeparator)
            {
                builder.Append('&');
            }

            endsWithSeparator = false;
            builder.Append(Uri.EscapeDataString(key));
            builder.Append('=');
            builder.Append(Uri.EscapeDataString(value));
        }

        if (builder is null)
        {
            return path;
        }

        builder.Append(fragment);
        return builder.ToString();
    }
}

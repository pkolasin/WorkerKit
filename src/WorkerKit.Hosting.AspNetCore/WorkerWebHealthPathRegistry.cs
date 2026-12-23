using Microsoft.AspNetCore.Http;

namespace WorkerKit.Hosting.AspNetCore;

internal sealed class WorkerWebHealthPathRegistry
{
    private readonly object _gate = new();
    private readonly List<PathString> _basePaths = [];

    public static PathString NormalizeBasePath(string? basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            return new PathString("/health");
        }

        var trimmed = basePath.Trim();
        if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed;
        }

        if (trimmed.Length > 1)
        {
            trimmed = trimmed.TrimEnd('/');
        }

        return new PathString(trimmed);
    }

    public void Add(PathString basePath)
    {
        lock (_gate)
        {
            if (!_basePaths.Any(p => string.Equals(p.Value, basePath.Value, StringComparison.OrdinalIgnoreCase)))
            {
                _basePaths.Add(basePath);
            }
        }
    }

    public bool IsHealthPath(PathString requestPath, PathString configuredBasePath)
    {
        if (MatchesBasePath(requestPath, configuredBasePath))
        {
            return true;
        }

        lock (_gate)
        {
            foreach (var mapped in _basePaths)
            {
                if (MatchesBasePath(requestPath, mapped))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesBasePath(PathString requestPath, PathString basePath)
    {
        if (basePath == "/")
        {
            return requestPath == "/";
        }

        return requestPath.StartsWithSegments(basePath, StringComparison.OrdinalIgnoreCase);
    }
}

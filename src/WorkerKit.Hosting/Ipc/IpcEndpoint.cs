using System.Security.Cryptography;
using System.Text;
using WorkerKit.Abstractions.Instances;

namespace WorkerKit.Hosting.Ipc;

/// <summary>
/// Computes platform-appropriate local IPC endpoint addresses for an <see cref="IInstanceContext"/>.
/// </summary>
public static class IpcEndpoint
{
    /// <summary>File name used for the Unix domain socket inside the instance directory on Linux and macOS.</summary>
    public const string UnixSocketFileName = "control.sock";

    /// <summary>Conservative maximum UTF-8 byte length for Unix domain socket paths across Linux and macOS.</summary>
    public const int MaxUnixSocketPathBytes = 104;

    /// <summary>Returns the deterministic Windows Named Pipe name for <paramref name="instance"/>.</summary>
    /// <param name="instance">Instance context whose directory is hashed.</param>
    /// <returns>Pipe name in the form <c>WorkerKit.&lt;32-hex-chars&gt;</c>.</returns>
    public static string GetWindowsPipeName(IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var normalized = Path.GetFullPath(instance.InstanceDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return "WorkerKit." + Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    /// <summary>Returns the Unix domain socket file path inside <paramref name="instance"/>.</summary>
    /// <param name="instance">Instance context.</param>
    /// <returns>Path to <c>control.sock</c>.</returns>
    public static string GetUnixSocketPath(IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Path.Combine(instance.InstanceDirectory, UnixSocketFileName);
    }
}

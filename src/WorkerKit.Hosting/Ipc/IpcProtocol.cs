using System.Text;
using System.Text.Json.Serialization;
using WorkerKit.Abstractions.Workers;

namespace WorkerKit.Hosting.Ipc;

internal sealed record IpcRequest(
    int V,
    string Id,
    string Op,
    string? Worker = null,
    string? Action = null);

internal sealed record IpcResponse(
    int V,
    string Id,
    bool Ok,
    string? Error = null,
    WorkerStatusDocument? Status = null,
    WorkerControlResult? Control = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(IpcRequest))]
[JsonSerializable(typeof(IpcResponse))]
[JsonSerializable(typeof(WorkerStatusDocument))]
[JsonSerializable(typeof(WorkerControlResult))]
internal partial class IpcJsonContext : JsonSerializerContext
{
}

internal static class IpcFraming
{
    public const int ProtocolVersion = 1;
    public const int MaxLineBytes = 1024 * 1024; // 1 MiB
    private const byte LineFeed = 10;
    private const byte CarriageReturn = 13;

    public static async Task<string?> ReadLineBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[1];
        using var ms = new MemoryStream(256);
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return ms.Length == 0 ? null : Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }

            var b = buffer[0];
            if (b == LineFeed)
            {
                var len = (int)ms.Length;
                if (len > 0 && ms.GetBuffer()[len - 1] == CarriageReturn)
                {
                    len--;
                }

                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, len);
            }

            if (ms.Length >= MaxLineBytes)
            {
                throw new InvalidDataException($"IPC line exceeded maximum length of {MaxLineBytes} bytes.");
            }

            ms.WriteByte(b);
        }
    }

    public static async Task WriteLineAsync(Stream stream, string json, CancellationToken cancellationToken)
    {
        var byteCount = Encoding.UTF8.GetByteCount(json);
        var bytes = new byte[byteCount + 1];
        Encoding.UTF8.GetBytes(json, 0, json.Length, bytes, 0);
        bytes[byteCount] = LineFeed;
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

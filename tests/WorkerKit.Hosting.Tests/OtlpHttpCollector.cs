using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WorkerKit.Hosting.Tests;

/// <summary>
/// Loopback HTTP/1.1 listener that records OTLP protobuf posts.
/// It uses a socket, not Kestrel, so the hosting test output keeps the file-log probe's assemblies.
/// </summary>
internal sealed class OtlpHttpCollector : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<CapturedOtlpRequest> _requests = new();
    private readonly Task _accept;

    private OtlpHttpCollector(TcpListener listener, string endpoint)
    {
        _listener = listener;
        Endpoint = endpoint;
        _accept = Task.Run(() => AcceptLoopAsync(_stop.Token));
    }

    public string Endpoint { get; }

    public static OtlpHttpCollector Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return new OtlpHttpCollector(listener, "http://127.0.0.1:" + port.ToString());
    }

    public IReadOnlyList<CapturedOtlpRequest> Requests => _requests.ToArray();

    public int Count(string path) =>
        _requests.Count(request => string.Equals(request.Path, path, StringComparison.OrdinalIgnoreCase));

    public bool Contains(string path, string marker) =>
        _requests.Any(request =>
            string.Equals(request.Path, path, StringComparison.OrdinalIgnoreCase)
            && Encoding.UTF8.GetString(request.Body).Contains(marker, StringComparison.Ordinal));

    public string Describe()
    {
        if (_requests.IsEmpty)
        {
            return "(no requests)";
        }

        return string.Join(
            ", ",
            _requests.Select(request => $"{request.Path} ({request.Body.Length} bytes)"));
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            await _accept.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            _ = Task.Run(() => ServeAsync(client, cancellationToken), cancellationToken);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream();
                var buffer = new byte[8192];
                var pending = new MemoryStream();
                while (!cancellationToken.IsCancellationRequested)
                {
                    if (!TryTakeRequest(pending, out var request))
                    {
                        var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        pending.Write(buffer, 0, read);
                        continue;
                    }

                    _requests.Enqueue(request);
                    var response = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray();
                    await stream.WriteAsync(response, cancellationToken).ConfigureAwait(false);
                    break;
                }
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
        }
    }

    private static bool TryTakeRequest(MemoryStream pending, out CapturedOtlpRequest request)
    {
        request = null!;
        var bytes = pending.ToArray();
        var headerEnd = IndexOf(bytes, "\r\n\r\n"u8.ToArray());
        if (headerEnd < 0)
        {
            return false;
        }

        var headerText = Encoding.ASCII.GetString(bytes, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        var start = lines[0].Split(' ');
        if (start.Length < 2)
        {
            return false;
        }

        var length = 0;
        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line.AsSpan("Content-Length:".Length).Trim(), out var parsed))
            {
                length = parsed;
            }
        }

        var bodyStart = headerEnd + 4;
        if (bytes.Length < bodyStart + length)
        {
            return false;
        }

        var body = new byte[length];
        Buffer.BlockCopy(bytes, bodyStart, body, 0, length);
        request = new CapturedOtlpRequest(start[1], body);
        var remaining = bytes.Length - (bodyStart + length);
        pending.SetLength(0);
        if (remaining > 0)
        {
            pending.Write(bytes, bodyStart + length, remaining);
        }

        return true;
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return -1;
        }

        for (var index = 0; index <= haystack.Length - needle.Length; index++)
        {
            var matched = true;
            for (var offset = 0; offset < needle.Length; offset++)
            {
                if (haystack[index + offset] != needle[offset])
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return index;
            }
        }

        return -1;
    }
}

internal sealed record CapturedOtlpRequest(string Path, byte[] Body);

#pragma warning disable CS0618 // These tests cover the obsolete reflection-based HTTP registrations until they are removed.

using System.IO.Compression;
using System.Net;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class StreamingClientTests
{
    [Fact]
    public void Streaming_client_does_not_apply_a_request_timeout()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Download:BaseAddress"] = "https://example.invalid/files",
            ["Download:UserAgent"] = "register-ingestion/1",
            ["Download:Resilience:AttemptTimeoutSeconds"] = "7",
        }).Build();
        var services = new ServiceCollection();
        services.AddStreamingClient<IDownloadClient, DownloadClient, DownloadOptions>(configuration.GetSection("Download"));
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IDownloadClient>().Http;

        Assert.Equal(new Uri("https://example.invalid/files/"), client.BaseAddress);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.Equal("register-ingestion/1", client.DefaultRequestHeaders.UserAgent.ToString());
    }

    [Fact]
    public async Task SendStreaming_returns_before_the_body_is_read()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new GatedHandler(gate.Task));
        var pending = client.SendStreamingAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/file.bin"));

        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.Same(pending, winner);

        gate.SetResult();
        using var response = await pending;
        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 7 }, body);
    }

    [Fact]
    public async Task SendStreaming_rejects_a_null_client_or_request()
    {
        using var client = new HttpClient();
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.SendStreamingAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => HttpClientRegistration.SendStreamingAsync(null!, new HttpRequestMessage()));
    }

    [Fact]
    public async Task Streaming_client_accepts_an_empty_base_address_and_an_absolute_url()
    {
        var prefix = StartTextServer("stream-ok", out var listener);
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Download:BaseAddress"] = "  ",
            }).Build();
            var services = new ServiceCollection();
            services.AddStreamingClient<IDownloadClient, DownloadClient, DownloadOptions>(configuration.GetSection("Download"));
            using var provider = services.BuildServiceProvider();
            var client = provider.GetRequiredService<IDownloadClient>().Http;

            Assert.Null(client.BaseAddress);
            using var response = await client.SendStreamingAsync(new HttpRequestMessage(HttpMethod.Get, prefix + "file.bin"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("stream-ok", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            listener.Close();
        }
    }

    [Fact]
    public void Streaming_client_still_rejects_an_invalid_base_address()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Download:BaseAddress"] = "not-a-uri",
        }).Build();
        var services = new ServiceCollection();
        services.AddStreamingClient<IDownloadClient, DownloadClient, DownloadOptions>(configuration.GetSection("Download"));
        using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<DownloadOptions>>().Value);
        Assert.Contains("BaseAddress must be an absolute http or https URI.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resilient_json_client_still_requires_a_base_address()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:BaseAddress"] = "",
        }).Build();
        var services = new ServiceCollection();
        services.AddResilientJsonClient<IDownloadClient, DownloadClient, DownloadOptions>(configuration.GetSection("Api"));
        using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<DownloadOptions>>().Value);
        Assert.Contains("BaseAddress is required.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "plain-text")]
    [InlineData(false, null)]
    public async Task Streaming_client_honors_AutomaticDecompression(bool automaticDecompression, string? expectedText)
    {
        var prefix = StartGzipServer("plain-text", out var listener, out var compressed);
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Download:BaseAddress"] = prefix,
                ["Download:AutomaticDecompression"] = automaticDecompression ? "true" : "false",
            }).Build();
            var services = new ServiceCollection();
            services.AddStreamingClient<IDownloadClient, DownloadClient, DownloadOptions>(configuration.GetSection("Download"));
            using var provider = services.BuildServiceProvider();

            var handler = FindSocketsHandler(
                provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(typeof(IDownloadClient).Name));
            Assert.Equal(
                automaticDecompression ? DecompressionMethods.All : DecompressionMethods.None,
                handler.AutomaticDecompression);

            var client = provider.GetRequiredService<IDownloadClient>().Http;
            using var response = await client.SendStreamingAsync(new HttpRequestMessage(HttpMethod.Get, "payload"));
            var body = await response.Content.ReadAsByteArrayAsync();
            if (expectedText is null)
            {
                Assert.Equal(compressed, body);
            }
            else
            {
                Assert.Equal(expectedText, System.Text.Encoding.UTF8.GetString(body));
            }
        }
        finally
        {
            listener.Close();
        }
    }

    private static string StartTextServer(string body, out HttpListener listener)
    {
        var prefix = $"http://127.0.0.1:{FreePort()}/";
        listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        var started = listener;
        _ = Task.Run(async () =>
        {
            var context = await started.GetContextAsync();
            var bytes = System.Text.Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = 200;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        });
        return prefix;
    }

    private static string StartGzipServer(string body, out HttpListener listener, out byte[] compressed)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(System.Text.Encoding.UTF8.GetBytes(body));
        }

        compressed = buffer.ToArray();
        var payload = compressed;
        var prefix = $"http://127.0.0.1:{FreePort()}/";
        listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        var started = listener;
        _ = Task.Run(async () =>
        {
            var context = await started.GetContextAsync();
            context.Response.StatusCode = 200;
            context.Response.Headers["Content-Encoding"] = "gzip";
            await context.Response.OutputStream.WriteAsync(payload);
            context.Response.Close();
        });
        return prefix;
    }

    private static SocketsHttpHandler FindSocketsHandler(HttpMessageHandler handler)
    {
        while (handler is DelegatingHandler delegating && delegating.InnerHandler is not null)
        {
            handler = delegating.InnerHandler;
        }

        return Assert.IsType<SocketsHttpHandler>(handler);
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class DownloadOptions : HttpClientEndpointOptions;

    private interface IDownloadClient
    {
        HttpClient Http { get; }
    }

    private sealed class DownloadClient(HttpClient http) : IDownloadClient
    {
        public HttpClient Http { get; } = http;
    }

    private sealed class GatedHandler(Task gate) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new GatedStream(gate)),
            };
            return Task.FromResult(response);
        }
    }

    private sealed class GatedStream(Task gate) : Stream
    {
        private bool _written;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (_written || buffer.Length == 0)
            {
                return 0;
            }

            buffer.Span[0] = 7;
            _written = true;
            return 1;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

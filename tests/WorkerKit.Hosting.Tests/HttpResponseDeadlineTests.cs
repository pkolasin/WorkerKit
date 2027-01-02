#pragma warning disable CS0618 // These tests cover the obsolete reflection-based HTTP registrations until they are removed.

using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Polly.Timeout;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class HttpResponseDeadlineTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    [Theory]
    [InlineData("worker", true, HttpCompletionOption.ResponseContentRead, "string")]
    [InlineData("worker", true, HttpCompletionOption.ResponseHeadersRead, "string")]
    [InlineData("worker", false, HttpCompletionOption.ResponseContentRead, "string")]
    [InlineData("worker", false, HttpCompletionOption.ResponseHeadersRead, "string")]
    [InlineData("worker", true, HttpCompletionOption.ResponseHeadersRead, "stream")]
    [InlineData("worker", true, HttpCompletionOption.ResponseHeadersRead, "bytes")]
    [InlineData("worker", true, HttpCompletionOption.ResponseHeadersRead, "copy")]
    [InlineData("worker", true, HttpCompletionOption.ResponseHeadersRead, "sync-stream")]
    [InlineData("rest", true, HttpCompletionOption.ResponseContentRead, "rest")]
    [InlineData("rest", false, HttpCompletionOption.ResponseContentRead, "rest")]
    [InlineData("json", true, HttpCompletionOption.ResponseContentRead, "string")]
    [InlineData("json", true, HttpCompletionOption.ResponseHeadersRead, "stream")]
    [InlineData("json", false, HttpCompletionOption.ResponseHeadersRead, "string")]
    public async Task Stalled_body_times_out_at_the_total_limit(string kind, bool enabled, HttpCompletionOption completion, string read)
    {
        await using var host = await DeadlineHost.StartAsync(kind, enabled, BodyMode.Stall);
        var call = read == "sync-stream" ? Task.Run(() => host.InvokeAsync(completion, read)) : host.InvokeAsync(completion, read);

        await host.WaitUntilBodyReadStartedAsync();
        host.Time.Advance(Limit);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));
        host.AssertTimeout(exception);
        Assert.Equal(1, host.Server.Hits);
    }

    [Fact]
    public async Task Slow_drip_body_times_out_at_the_total_limit()
    {
        await using var host = await DeadlineHost.StartAsync("worker", true, BodyMode.Drip);
        var call = host.InvokeAsync(HttpCompletionOption.ResponseHeadersRead, "stream");
        await host.WaitUntilBodyReadStartedAsync();

        host.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(call.IsCompleted);
        host.Time.Advance(TimeSpan.FromSeconds(1));

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));
        host.AssertTimeout(exception);
    }

    [Theory]
    [InlineData("worker")]
    [InlineData("json")]
    public async Task Fast_response_is_unchanged_and_keeps_headers(string kind)
    {
        await using var host = await DeadlineHost.StartAsync(kind, true, BodyMode.Complete);
        using var response = await host.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/"), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("abc", await response.Content.ReadAsStringAsync());
        Assert.Equal("yes", response.Headers.GetValues("X-Test").Single());
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(3, response.Content.Headers.ContentLength);
    }

    [Fact]
    public async Task Caller_cancellation_during_body_read_is_not_reported_as_timeout()
    {
        await using var host = await DeadlineHost.StartAsync("worker", true, BodyMode.Stall);
        using var cts = new CancellationTokenSource();
        var call = host.InvokeAsync(HttpCompletionOption.ResponseHeadersRead, "stream", cts.Token);
        await host.WaitUntilBodyReadStartedAsync();

        cts.Cancel();
        host.Time.Advance(Limit);

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsNotType<TimeoutException>(exception.InnerException);
        Assert.True(cts.IsCancellationRequested);
    }

    [Fact]
    public async Task Disposing_the_response_before_the_body_is_read_releases_the_deadline()
    {
        await using var host = await DeadlineHost.StartAsync("worker", true, BodyMode.Stall);
        var response = await host.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/"), HttpCompletionOption.ResponseHeadersRead);
        response.Dispose();
        host.Time.Advance(Limit);
        Assert.Equal(1, host.Server.Hits);
    }

    [Fact]
    public async Task Post_body_timeout_is_not_retried_when_unsafe_retries_are_enabled()
    {
        await using var host = await DeadlineHost.StartAsync("worker", true, BodyMode.Stall, retries: 3, retryUnsafe: true);
        var call = host.InvokeAsync(HttpCompletionOption.ResponseContentRead, "string", method: HttpMethod.Post);
        await host.WaitUntilBodyReadStartedAsync();
        host.Time.Advance(Limit);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));
        host.AssertTimeout(exception);
        Assert.Equal(1, host.Server.Hits);
    }

    [Fact]
    public async Task Streaming_client_does_not_apply_the_total_deadline_to_the_body()
    {
        await using var host = await DeadlineHost.StartAsync("stream", true, BodyMode.Stall);
        using var response = await host.Client.SendStreamingAsync(new HttpRequestMessage(HttpMethod.Get, "/"));
        var read = response.Content.ReadAsStringAsync();
        await host.WaitUntilBodyReadStartedAsync();
        host.Time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(50);
        Assert.False(read.IsCompleted);
        host.Server.ReleaseBody();
        Assert.Equal("{", await read.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Timeout_before_headers_keeps_the_pipeline_exception()
    {
        await using var host = await DeadlineHost.StartAsync("worker", true, BodyMode.StallHeaders);
        var call = host.Client.GetAsync("/");
        host.Time.Advance(TimeSpan.FromSeconds(1));
        var exception = await Assert.ThrowsAsync<TaskCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(8)));
        var timeout = Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.IsType<TimeoutRejectedException>(timeout.InnerException);
    }

    private enum BodyMode
    {
        Stall,
        Drip,
        Complete,
        StallHeaders,
    }

    private sealed class DeadlineHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private DeadlineHost(ServiceProvider provider, HttpClient client, BodyServer server, FakeTimeProvider time, string kind, bool enabled)
        {
            _provider = provider;
            Client = client;
            Server = server;
            Time = time;
            Kind = kind;
            Enabled = enabled;
        }

        public HttpClient Client { get; }
        public BodyServer Server { get; }
        public FakeTimeProvider Time { get; }
        public string Kind { get; }
        public bool Enabled { get; }

        public static Task<DeadlineHost> StartAsync(string kind, bool enabled, BodyMode mode, int retries = 0, bool retryUnsafe = false)
        {
            var server = new BodyServer(mode);
            var time = new FakeTimeProvider();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Api:BaseAddress"] = "http://deadline.test/",
                ["Api:Resilience:Enabled"] = enabled ? "true" : "false",
                ["Api:Resilience:AttemptTimeoutSeconds"] = "1",
                ["Api:Resilience:TotalRequestTimeoutSeconds"] = "2",
                ["Api:Resilience:MaxRetryAttempts"] = retries.ToString(),
                ["Api:Resilience:RetryUnsafeMethods"] = retryUnsafe ? "true" : "false",
                ["Api:Resilience:RetryDelaySeconds"] = "0",
                ["Api:Resilience:CircuitBreakerSamplingSeconds"] = "30",
            }).Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<TimeProvider>(time);
            var section = config.GetSection("Api");
            switch (kind)
            {
                case "worker":
                    services.AddWorkerHttpClient("api", section).ConfigurePrimaryHttpMessageHandler(() => server);
                    break;
                case "rest":
                    services.AddRestClient("api", section).ConfigurePrimaryHttpMessageHandler(() => server);
                    break;
                case "json":
                    services.AddResilientJsonClient<JsonApi, JsonApi, HttpClientEndpointOptions>(section)
                        .ConfigurePrimaryHttpMessageHandler(() => server);
                    break;
                case "stream":
                    services.AddStreamingClient<StreamApi, StreamApi, HttpClientEndpointOptions>(section)
                        .ConfigurePrimaryHttpMessageHandler(() => server);
                    break;
            }

            var provider = services.BuildServiceProvider();
            HttpClient client = kind switch
            {
                "json" => provider.GetRequiredService<JsonApi>().Http,
                "stream" => provider.GetRequiredService<StreamApi>().Http,
                _ => provider.GetRequiredService<IHttpClientFactory>().CreateClient("api"),
            };
            return Task.FromResult(new DeadlineHost(provider, client, server, time, kind, enabled));
        }

        public Task WaitUntilBodyReadStartedAsync() => Server.BodyReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public async Task InvokeAsync(HttpCompletionOption completion, string read, CancellationToken cancellationToken = default, HttpMethod? method = null)
        {
            method ??= HttpMethod.Get;
            if (read == "rest")
            {
                var rest = _provider.GetRequiredService<IWorkerRestClientFactory>().CreateClient("api");
                await rest.SendAsync(new HttpRequestMessage(method, "/"), cancellationToken);
                return;
            }

            using var request = new HttpRequestMessage(method, "/");
            using var response = await Client.SendAsync(request, completion, cancellationToken);
            switch (read)
            {
                case "string":
                    await response.Content.ReadAsStringAsync(cancellationToken);
                    break;
                case "bytes":
                    await response.Content.ReadAsByteArrayAsync(cancellationToken);
                    break;
                case "copy":
                    await response.Content.CopyToAsync(Stream.Null, cancellationToken);
                    break;
                case "stream":
                    await using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken))
                    {
                        var buffer = new byte[16];
                        while (await stream.ReadAsync(buffer, cancellationToken) > 0)
                        {
                        }
                    }
                    break;
                case "sync-stream":
                    using (var stream = response.Content.ReadAsStream(cancellationToken))
                    {
                        var buffer = new byte[16];
                        while (stream.Read(buffer, 0, buffer.Length) > 0)
                        {
                        }
                    }
                    break;
            }
        }

        public void AssertTimeout(Exception exception)
        {
            if (Kind == "json" && Enabled)
            {
                Assert.IsType<TimeoutRejectedException>(exception);
                return;
            }

            var canceled = Assert.IsType<TaskCanceledException>(exception);
            Assert.IsType<TimeoutException>(canceled.InnerException);
        }

        public async ValueTask DisposeAsync()
        {
            Server.ReleaseBody();
            await _provider.DisposeAsync();
        }
    }

    private sealed class JsonApi
    {
        public JsonApi(HttpClient http) => Http = http;
        public HttpClient Http { get; }
    }

    private sealed class StreamApi
    {
        public StreamApi(HttpClient http) => Http = http;
        public HttpClient Http { get; }
    }

    private sealed class BodyServer : HttpMessageHandler
    {
        private readonly BodyMode _mode;
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BodyServer(BodyMode mode) => _mode = mode;

        public int Hits;

        public TaskCompletionSource BodyReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseBody() => _release.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Hits);
            if (_mode == BodyMode.StallHeaders)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            var content = new StreamContent(new BodyStream(this));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
            if (_mode == BodyMode.Complete)
            {
                content.Headers.ContentLength = 3;
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            response.Headers.TryAddWithoutValidation("X-Test", "yes");
            return response;
        }

        private sealed class BodyStream : Stream
        {
            private readonly BodyServer _server;
            private int _sent;

            public BodyStream(BodyServer server) => _server = server;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _server.BodyReadStarted.TrySetResult();
                if (_server._mode == BodyMode.Complete)
                {
                    if (_sent > 0)
                    {
                        return 0;
                    }

                    "abc"u8.CopyTo(buffer.Span);
                    _sent = 3;
                    return 3;
                }

                if (_sent == 0)
                {
                    buffer.Span[0] = (byte)'{';
                    _sent = 1;
                    return 1;
                }

                if (_server._mode == BodyMode.Drip)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                await _server._release.Task.WaitAsync(cancellationToken);
                return 0;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override int Read(byte[] buffer, int offset, int count) =>
                ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

            protected override void Dispose(bool disposing)
            {
                _server.ReleaseBody();
                base.Dispose(disposing);
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}

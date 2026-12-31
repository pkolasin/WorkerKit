using Polly.Timeout;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// Enforces <see cref="WorkerKit.Abstractions.Options.HttpResilienceOptions.TotalRequestTimeoutSeconds"/> from the start of the send
/// until the response body has been read. The standard resilience handler stops its timeouts when the response headers arrive,
/// and <see cref="HttpClient.Timeout"/> does not cover a body read after <see cref="HttpCompletionOption.ResponseHeadersRead"/>.
/// The request itself is not canceled by this handler before the response arrives, so timeouts that happen before the headers
/// keep the exceptions produced by the inner pipeline.
/// </summary>
internal sealed class HttpResponseDeadlineHandler : DelegatingHandler
{
    private readonly Func<DeadlineSettings> _settings;
    private readonly TimeProvider _timeProvider;
    private readonly bool _pollyTimeoutWhenEnabled;

    /// <param name="settings">Reads the current total timeout and whether resilience is enabled.</param>
    /// <param name="timeProvider">Clock used for the deadline timer.</param>
    /// <param name="pollyTimeoutWhenEnabled">
    /// When true, a body timeout is reported as <see cref="TimeoutRejectedException"/> while resilience is enabled.
    /// This keeps the exception contract of <c>AddResilientJsonClient</c>.
    /// </param>
    public HttpResponseDeadlineHandler(Func<DeadlineSettings> settings, TimeProvider timeProvider, bool pollyTimeoutWhenEnabled)
    {
        _settings = settings;
        _timeProvider = timeProvider;
        _pollyTimeoutWhenEnabled = pollyTimeoutWhenEnabled;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var settings = _settings();
        var deadline = new ResponseDeadline(settings.Total, _timeProvider);
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            deadline.Dispose();
            throw;
        }

        var pollyTimeout = _pollyTimeoutWhenEnabled && settings.ResilienceEnabled;
        response.Content = new DeadlineHttpContent(response.Content, deadline, cancellationToken, pollyTimeout);
        return response;
    }

    internal readonly record struct DeadlineSettings(TimeSpan Total, bool ResilienceEnabled);
}

/// <summary>Timer for one request. It is disposed when the response body completes or is disposed.</summary>
internal sealed class ResponseDeadline : IDisposable
{
    private readonly CancellationTokenSource _cts;
    private int _disposed;

    public ResponseDeadline(TimeSpan total, TimeProvider timeProvider)
    {
        Total = total;
        _cts = new CancellationTokenSource(total, timeProvider);
    }

    public TimeSpan Total { get; }

    public CancellationToken Token => _cts.Token;

    public bool IsExpired => Volatile.Read(ref _disposed) == 0 && _cts.IsCancellationRequested;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _cts.Dispose();
        }
    }
}

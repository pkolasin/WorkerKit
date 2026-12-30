using System.Net;
using Polly.Timeout;

namespace WorkerKit.Hosting.Http;

/// <summary>Wraps response content so that reading the body observes the total request deadline.</summary>
internal sealed class DeadlineHttpContent : HttpContent
{
    private readonly HttpContent _inner;
    private readonly ResponseDeadline _deadline;
    private readonly CancellationToken _callerToken;
    private readonly bool _pollyTimeout;

    public DeadlineHttpContent(HttpContent inner, ResponseDeadline deadline, CancellationToken callerToken, bool pollyTimeout)
    {
        _inner = inner;
        _deadline = deadline;
        _callerToken = callerToken;
        _pollyTimeout = pollyTimeout;
        foreach (var header in inner.Headers)
        {
            Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    internal static Exception CreateTimeout(ResponseDeadline deadline, Exception? inner, bool pollyTimeout)
    {
        var message = "The HTTP request timed out.";
        if (pollyTimeout)
        {
            return inner is null
                ? new TimeoutRejectedException(message, deadline.Total)
                : new TimeoutRejectedException(message, inner);
        }

        return new TaskCanceledException(message, new TimeoutException(message, inner), CancellationToken.None);
    }

    private bool IsDeadlineTimeout(CancellationToken readToken) =>
        _deadline.IsExpired && !_callerToken.IsCancellationRequested && !readToken.IsCancellationRequested;

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        await SerializeToStreamAsync(stream, context, CancellationToken.None).ConfigureAwait(false);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        if (IsDeadlineTimeout(cancellationToken))
        {
            throw CreateTimeout(_deadline, null, _pollyTimeout);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _callerToken, _deadline.Token);
        try
        {
            await _inner.CopyToAsync(stream, linked.Token).ConfigureAwait(false);
            _deadline.Dispose();
        }
        catch (Exception ex) when (IsDeadlineTimeout(cancellationToken))
        {
            throw CreateTimeout(_deadline, ex, _pollyTimeout);
        }
    }

    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        if (IsDeadlineTimeout(cancellationToken))
        {
            throw CreateTimeout(_deadline, null, _pollyTimeout);
        }

        try
        {
            var source = ReadInnerStream(cancellationToken);
            source.CopyTo(stream);
            _deadline.Dispose();
        }
        catch (Exception ex) when (IsDeadlineTimeout(cancellationToken))
        {
            throw CreateTimeout(_deadline, ex, _pollyTimeout);
        }
    }

    protected override async Task<Stream> CreateContentReadStreamAsync() =>
        await CreateContentReadStreamAsync(CancellationToken.None).ConfigureAwait(false);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
    {
        var stream = await ReadInnerStreamAsync(cancellationToken).ConfigureAwait(false);
        return new DeadlineReadStream(stream, _inner, _deadline, _callerToken, _pollyTimeout);
    }

    protected override Stream CreateContentReadStream(CancellationToken cancellationToken)
    {
        var stream = ReadInnerStream(cancellationToken);
        return new DeadlineReadStream(stream, _inner, _deadline, _callerToken, _pollyTimeout);
    }

    private async Task<Stream> ReadInnerStreamAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _callerToken, _deadline.Token);
        try
        {
            return await _inner.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDeadlineTimeout(cancellationToken))
        {
            throw CreateTimeout(_deadline, ex, _pollyTimeout);
        }
    }

    private Stream ReadInnerStream(CancellationToken cancellationToken)
    {
        try
        {
            return _inner.ReadAsStream(cancellationToken);
        }
        catch (Exception ex) when (IsDeadlineTimeout(cancellationToken))
        {
            throw CreateTimeout(_deadline, ex, _pollyTimeout);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        if (_inner.Headers.ContentLength is long value)
        {
            length = value;
            return true;
        }

        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
            _deadline.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>Stream returned to the caller. Reads fail with the timeout exception when the deadline expires first.</summary>
internal sealed class DeadlineReadStream : Stream
{
    private readonly Stream _inner;
    private readonly HttpContent _innerContent;
    private readonly ResponseDeadline _deadline;
    private readonly CancellationToken _callerToken;
    private readonly bool _pollyTimeout;
    private readonly CancellationTokenRegistration _abort;

    public DeadlineReadStream(Stream inner, HttpContent innerContent, ResponseDeadline deadline, CancellationToken callerToken, bool pollyTimeout)
    {
        _inner = inner;
        _innerContent = innerContent;
        _deadline = deadline;
        _callerToken = callerToken;
        _pollyTimeout = pollyTimeout;
        // A synchronous read cannot observe a token, so abort the underlying connection when the deadline expires.
        _abort = deadline.Token.Register(static state =>
        {
            ThreadPool.QueueUserWorkItem(static inner =>
            {
            try
            {
                ((Stream)inner!).Dispose();
            }
            catch (Exception)
            {
                // The read that is blocked reports the failure.
            }
            }, state);
        }, inner);
    }

    private bool IsDeadlineTimeout(CancellationToken readToken) =>
        _deadline.IsExpired && !_callerToken.IsCancellationRequested && !readToken.IsCancellationRequested;

    private Exception Timeout(Exception? inner) => DeadlineHttpContent.CreateTimeout(_deadline, inner, _pollyTimeout);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _callerToken, _deadline.Token);
        int read;
        try
        {
            read = await _inner.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDeadlineTimeout(cancellationToken))
        {
            throw Timeout(ex);
        }

        if (read == 0)
        {
            if (IsDeadlineTimeout(cancellationToken))
            {
                throw Timeout(null);
            }

            _deadline.Dispose();
        }

        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (IsDeadlineTimeout(CancellationToken.None))
        {
            throw Timeout(null);
        }

        int read;
        try
        {
            read = _inner.Read(buffer, offset, count);
        }
        catch (Exception ex) when (IsDeadlineTimeout(CancellationToken.None))
        {
            throw Timeout(ex);
        }

        if (read == 0)
        {
            if (IsDeadlineTimeout(CancellationToken.None))
            {
                throw Timeout(null);
            }

            _deadline.Dispose();
        }

        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        if (IsDeadlineTimeout(CancellationToken.None))
        {
            throw Timeout(null);
        }

        int read;
        try
        {
            read = _inner.Read(buffer);
        }
        catch (Exception ex) when (IsDeadlineTimeout(CancellationToken.None))
        {
            throw Timeout(ex);
        }

        if (read == 0)
        {
            if (IsDeadlineTimeout(CancellationToken.None))
            {
                throw Timeout(null);
            }

            _deadline.Dispose();
        }

        return read;
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => _inner.Flush();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _abort.Dispose();
            _inner.Dispose();
            _deadline.Dispose();
        }

        base.Dispose(disposing);
    }
}

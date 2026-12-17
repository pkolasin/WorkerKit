using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace WorkerKit.Hosting.Logging;

/// <summary>
/// One background writer for a log directory. Callers enqueue lines. The writer batches them,
/// appends under a short cross-process lock, and flushes on dispose.
/// </summary>
internal sealed class FileLogProcessor : IDisposable
{
    private readonly Channel<FileLogEntry> _channel;
    private readonly Task _worker;
    private readonly TimeProvider _time;
    private readonly TimeSpan _flushInterval;
    private readonly long _fileSizeLimit;
    private readonly long _directorySizeLimit;
    private readonly int _retained;
    private readonly string _directory;
    private readonly string _stem;
    private readonly string _extension;
    private readonly string _lockPath;
    private readonly string _application;
    private readonly string _instance;
    private readonly CancellationTokenSource _stop = new();
    private int _dropped;
    private int _reportedError;
    private int _disposed;
    private FileStream? _stream;
    private string? _currentPath;
    private DateOnly _openDate;
    private int _sequence;

    public FileLogProcessor(
        string directory,
        string stem,
        string extension,
        TimeProvider time,
        int flushIntervalSeconds,
        int retainedFileCount,
        int fileSizeLimitMb,
        int directorySizeLimitMb,
        int queueCapacity,
        string application,
        string instance)
    {
        _directory = directory;
        _stem = stem;
        _extension = extension;
        _time = time;
        _flushInterval = TimeSpan.FromSeconds(Math.Max(1, flushIntervalSeconds));
        _retained = Math.Max(1, retainedFileCount);
        _fileSizeLimit = fileSizeLimitMb <= 0 ? 0 : fileSizeLimitMb * 1024L * 1024L;
        _directorySizeLimit = directorySizeLimitMb <= 0 ? 0 : directorySizeLimitMb * 1024L * 1024L;
        _lockPath = FileLogNames.LockPath(directory, stem);
        _application = application;
        _instance = instance;
        // Wait mode plus TryWrite drops the new line when the channel is full and returns false,
        // which is what makes the drop countable. DropWrite discards the line and still returns true.
        _channel = Channel.CreateBounded<FileLogEntry>(new BoundedChannelOptions(Math.Max(1, queueCapacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
        _worker = Task.Run(RunAsync);
    }

    public void Enqueue(string line)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!_channel.Writer.TryWrite(FileLogEntry.ForLine(line)))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    public void Flush()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entry = FileLogEntry.ForFlush(done);
        var spins = 0;
        while (!_channel.Writer.TryWrite(entry))
        {
            if (Volatile.Read(ref _disposed) != 0 || _stop.IsCancellationRequested)
            {
                return;
            }

            if (++spins > 50)
            {
                Thread.Sleep(1);
            }

            if (spins > 5_000)
            {
                return;
            }
        }

        try
        {
            done.Task.Wait(TimeSpan.FromSeconds(30));
        }
        catch (AggregateException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        try
        {
            if (!_worker.Wait(TimeSpan.FromSeconds(8)))
            {
                _stop.Cancel();
                _worker.Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        var reader = _channel.Reader;
        var pending = new List<string>();
        var flushers = new List<TaskCompletionSource<bool>>();
        Task<bool>? readTask = null;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                readTask ??= reader.WaitToReadAsync(_stop.Token).AsTask();
                using var delaySource = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                var delayTask = Task.Delay(_flushInterval, _time, delaySource.Token);
                Task finished;
                try
                {
                    finished = await Task.WhenAny(readTask, delayTask).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (ReferenceEquals(finished, readTask))
                {
                    delaySource.Cancel();
                }

                if (ReferenceEquals(finished, readTask))
                {
                    bool more;
                    try
                    {
                        more = readTask.Result;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    readTask = null;
                    if (!more)
                    {
                        break;
                    }

                    Drain(reader, pending, flushers);
                }

                // Write as soon as lines are queued. Holding them only in memory lets the channel
                // drain and never counts drops while a write is blocked on the lock.
                if (pending.Count > 0)
                {
                    WriteBatch(pending);
                    pending.Clear();
                }
                else if (delayTask.IsCompletedSuccessfully || flushers.Count > 0)
                {
                    TryFlushStream();
                }

                Signal(flushers);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Drain(reader, pending, flushers);
            if (pending.Count > 0 || Volatile.Read(ref _dropped) > 0)
            {
                WriteBatch(pending);
            }

            TryFlushStream();
            CloseStream();
            Signal(flushers);
        }
    }

    private static void Drain(ChannelReader<FileLogEntry> reader, List<string> pending, List<TaskCompletionSource<bool>> flushers)
    {
        while (reader.TryRead(out var entry))
        {
            if (entry.Line is { } line)
            {
                pending.Add(line);
            }
            else if (entry.Flush is { } flush)
            {
                flushers.Add(flush);
            }
        }
    }

    private static void Signal(List<TaskCompletionSource<bool>> flushers)
    {
        foreach (var flush in flushers)
        {
            flush.TrySetResult(true);
        }

        flushers.Clear();
    }

    private void WriteBatch(List<string> lines)
    {
        var dropped = Interlocked.Exchange(ref _dropped, 0);
        if (dropped > 0)
        {
            lines.Insert(0, CompactLogFormatter.Format(
                _time.GetUtcNow(),
                LogLevel.Warning,
                "WorkerKit.Hosting.Logging.FileLogger",
                "File logger dropped " + dropped.ToString(CultureInfo.InvariantCulture) + " log entries.",
                "File logger dropped {DroppedCount} log entries.",
                null,
                [new KeyValuePair<string, object?>("DroppedCount", dropped)],
                [],
                _application,
                _instance,
                null));
        }

        if (lines.Count == 0)
        {
            return;
        }

        var delay = TimeSpan.FromMilliseconds(200);
        for (var attempt = 1; attempt <= 6; attempt++)
        {
            try
            {
                WriteLines(lines);
                Volatile.Write(ref _reportedError, 0);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Report(exception);
                if (_stop.IsCancellationRequested || attempt == 6)
                {
                    if (dropped > 0)
                    {
                        Interlocked.Add(ref _dropped, dropped);
                    }

                    return;
                }

                try
                {
                    // Keep retrying through dispose. Cancelling this wait drops a batch another process still has locked.
                    Task.Delay(delay, _time).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                var next = delay.TotalMilliseconds * 2;
                delay = TimeSpan.FromMilliseconds(Math.Min(next, 30_000));
            }
        }
    }

    private void WriteLines(List<string> lines)
    {
        Directory.CreateDirectory(_directory);
        using var lockStream = new FileStream(
            _lockPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            OperatingSystem.IsMacOS() ? FileShare.None : FileShare.ReadWrite);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            lockStream.Lock(0, 1);
        }

        try
        {
            foreach (var line in lines)
            {
                var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
                RollIfNeeded(bytes.Length);
                _stream!.Write(bytes);
            }

            _stream!.Flush(flushToDisk: true);
            ApplyLimits();
        }
        finally
        {
            if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            {
                try
                {
                    lockStream.Unlock(0, 1);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private void RollIfNeeded(int nextLength)
    {
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        if (_stream is null || _openDate != today)
        {
            Open(today, 0);
        }

        var length = _stream!.Seek(0, SeekOrigin.End);
        if (_fileSizeLimit > 0 && length > 0 && length + nextLength > _fileSizeLimit)
        {
            Open(today, NextSequence(today));
            _stream!.Seek(0, SeekOrigin.End);
        }
    }

    private void Open(DateOnly date, int sequence)
    {
        CloseStream();
        var name = sequence <= 0
            ? FileLogNames.Daily(_stem, _extension, date)
            : FileLogNames.Part(_stem, _extension, date, sequence);
        var path = Path.Combine(_directory, name);
        _stream = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
        _currentPath = path;
        _openDate = date;
        _sequence = sequence;
    }

    private int NextSequence(DateOnly date)
    {
        var max = 0;
        foreach (var file in Directory.EnumerateFiles(_directory))
        {
            if (FileLogNames.TryParse(Path.GetFileName(file), _stem, _extension, out var parsed)
                && parsed.Date == date)
            {
                max = Math.Max(max, parsed.Sequence);
            }
        }

        return max + 1;
    }

    private void ApplyLimits()
    {
        var own = new List<OwnedFile>();
        foreach (var file in Directory.EnumerateFiles(_directory))
        {
            if (!FileLogNames.TryParse(Path.GetFileName(file), _stem, _extension, out var parsed))
            {
                continue;
            }

            long length;
            try
            {
                length = new FileInfo(file).Length;
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            own.Add(new OwnedFile(file, parsed.Date, parsed.Sequence, length));
        }

        own.Sort(static (left, right) =>
        {
            var date = left.Date.CompareTo(right.Date);
            return date != 0 ? date : left.Sequence.CompareTo(right.Sequence);
        });

        var extra = own.Count - _retained;
        for (var index = 0; index < own.Count && extra > 0; index++)
        {
            if (IsCurrent(own[index].Path))
            {
                continue;
            }

            if (TryDelete(own[index].Path))
            {
                extra--;
            }
        }

        if (_directorySizeLimit <= 0)
        {
            return;
        }

        long total = 0;
        foreach (var file in own)
        {
            if (File.Exists(file.Path))
            {
                total += SafeLength(file.Path);
            }
        }

        for (var index = 0; index < own.Count && total > _directorySizeLimit; index++)
        {
            if (IsCurrent(own[index].Path) || !File.Exists(own[index].Path))
            {
                continue;
            }

            var length = SafeLength(own[index].Path);
            if (TryDelete(own[index].Path))
            {
                total -= length;
            }
        }
    }

    private bool IsCurrent(string path) =>
        _currentPath is not null && string.Equals(path, _currentPath, StringComparison.Ordinal);

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void TryFlushStream()
    {
        try
        {
            _stream?.Flush(flushToDisk: true);
        }
        catch (IOException exception)
        {
            Report(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            Report(exception);
        }
    }

    private void CloseStream()
    {
        if (_stream is null)
        {
            return;
        }

        try
        {
            _stream.Flush(flushToDisk: true);
            _stream.Dispose();
        }
        catch (IOException exception)
        {
            Report(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            Report(exception);
        }

        _stream = null;
    }

    private void Report(Exception exception)
    {
        if (Interlocked.Exchange(ref _reportedError, 1) != 0)
        {
            return;
        }

        try
        {
            Console.Error.WriteLine("WorkerKit file log: " + exception.Message);
        }
        catch (IOException)
        {
        }
    }

    private readonly record struct OwnedFile(string Path, DateOnly Date, int Sequence, long Length);

    private readonly struct FileLogEntry
    {
        public string? Line { get; private init; }

        public TaskCompletionSource<bool>? Flush { get; private init; }

        public static FileLogEntry ForLine(string line) => new() { Line = line };

        public static FileLogEntry ForFlush(TaskCompletionSource<bool> done) => new() { Flush = done };
    }
}

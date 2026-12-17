using System.Diagnostics;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Hosting.Logging;

/// <summary>
/// Built-in rolling file logger. The provider alias is <c>WorkerKitFile</c>.
/// </summary>
[ProviderAlias("WorkerKitFile")]
internal sealed class FileLoggerProvider : ILoggerProvider, ILogFlusher, ISupportExternalScope
{
    private readonly FileLogProcessor? _processor;
    private readonly bool _runOnly;
    private readonly bool _redact;
    private readonly IRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly string _application;
    private readonly string _instance;
    private IExternalScopeProvider? _scopes;

    public FileLoggerProvider(
        IOptions<LogFileOptions> options,
        IInstanceContext instance,
        IHostEnvironment environment,
        TimeProvider time,
        IRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(redactor);
        var value = options.Value;
        _runOnly = value.Scope.Equals("Run", StringComparison.OrdinalIgnoreCase);
        _redact = value.Redact;
        _redactor = redactor;
        _time = time;
        _application = environment.ApplicationName;
        _instance = instance.InstanceName;
        var resolved = instance.ResolvePath(string.IsNullOrWhiteSpace(value.Path) ? "logs/worker-.json" : value.Path);
        var names = FileLogNames.Split(resolved);
        try
        {
            Directory.CreateDirectory(names.Directory);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"Cannot create log directory '{names.Directory}'.", exception);
        }

        _processor = new FileLogProcessor(
            names.Directory,
            names.Stem,
            names.Extension,
            time,
            value.FlushIntervalSeconds,
            value.RetainedFileCount,
            value.FileSizeLimitMB,
            value.DirectorySizeLimitMB,
            value.QueueCapacity,
            _application,
            _instance);
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, this);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider)
    {
        _scopes = scopeProvider;
    }

    public void Flush() => _processor?.Flush();

    public void Dispose() => _processor?.Dispose();

    private sealed class FileLogger : ILogger
    {
        private readonly string _category;
        private readonly FileLoggerProvider _provider;

        public FileLogger(string category, FileLoggerProvider provider)
        {
            _category = category;
            _provider = provider;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => _provider._scopes?.Push(state) ?? NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && _provider._processor is not null;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel) || formatter is null)
            {
                return;
            }

            if (_provider._runOnly && ConsoleLogRouting.UseStandardError)
            {
                return;
            }

            var message = formatter(state, exception);
            var template = message;
            var properties = new List<KeyValuePair<string, object?>>();
            Collect(state, properties, ref template);
            var scopes = new List<KeyValuePair<string, object?>>();
            CollectScopes(scopes);
            var line = CompactLogFormatter.Format(
                _provider._time.GetUtcNow(),
                logLevel,
                _category,
                message,
                template,
                exception,
                properties,
                scopes,
                _provider._application,
                _provider._instance,
                Activity.Current);
            if (_provider._redact)
            {
                line = _provider._redactor.Redact(line);
            }

            _provider._processor!.Enqueue(line);
        }

        private void CollectScopes(List<KeyValuePair<string, object?>> scopes)
        {
            _provider._scopes?.ForEachScope(
                static (scope, collected) =>
                {
                    var ignored = "";
                    Collect(scope, collected, ref ignored);
                },
                scopes);
        }
    }

    private static void Collect(object? state, List<KeyValuePair<string, object?>> target, ref string template)
    {
        if (state is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            foreach (var pair in nullablePairs)
            {
                if (pair.Key == "{OriginalFormat}" && pair.Value is string format)
                {
                    template = format;
                }
                else if (pair.Key != "{OriginalFormat}")
                {
                    target.Add(pair);
                }
            }

            return;
        }

        if (state is IEnumerable<KeyValuePair<string, object>> pairs)
        {
            foreach (var pair in pairs)
            {
                if (pair.Key == "{OriginalFormat}" && pair.Value is string format)
                {
                    template = format;
                }
                else if (pair.Key != "{OriginalFormat}")
                {
                    target.Add(new KeyValuePair<string, object?>(pair.Key, pair.Value));
                }
            }
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}

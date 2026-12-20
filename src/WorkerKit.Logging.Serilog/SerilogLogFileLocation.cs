using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Logging;

namespace WorkerKit.Logging.Serilog;

/// <summary>Points <c>check-config</c> and the log-tail resource at the Serilog rolling files.</summary>
internal sealed class SerilogLogFileLocation : ILogFileLocation
{
    /// <summary>Writer name <c>check-config</c> prints for this package. The value is <c>serilog</c>.</summary>
    internal const string WriterName = "serilog";

    private readonly IOptions<LogFileOptions> _options;
    private readonly IInstanceContext _instance;

    public SerilogLogFileLocation(IOptions<LogFileOptions> options, IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(instance);
        _options = options;
        _instance = instance;
    }

    public bool IsEnabled => _options.Value.Enabled;

    public string Directory => Names().Directory;

    public string FilePattern
    {
        get
        {
            var names = Names();
            return SerilogLogFileNames.Pattern(names.Stem, names.Extension);
        }
    }

    public string Writer => WriterName;

    private (string Directory, string Stem, string Extension) Names()
    {
        var path = _options.Value.Path;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = "logs/worker-.json";
        }

        return SerilogLogFileNames.Split(_instance.ResolvePath(path));
    }
}

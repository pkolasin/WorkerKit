using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Logging;

internal sealed class BuiltInLogFileLocation : ILogFileLocation
{
    private readonly IOptions<LogFileOptions> _options;
    private readonly IInstanceContext _instance;

    public BuiltInLogFileLocation(IOptions<LogFileOptions> options, IInstanceContext instance)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(instance);
        _options = options;
        _instance = instance;
    }

    public bool IsEnabled => _options.Value.Enabled;

    public string Directory
    {
        get
        {
            var names = Names();
            return names.Directory;
        }
    }

    public string FilePattern
    {
        get
        {
            var names = Names();
            return FileLogNames.Pattern(names.Stem, names.Extension);
        }
    }

    public string Writer => ILogFileLocation.BuiltInWriter;

    private (string Directory, string Stem, string Extension) Names()
    {
        var path = _options.Value.Path;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = "logs/worker-.json";
        }

        return FileLogNames.Split(_instance.ResolvePath(path));
    }
}

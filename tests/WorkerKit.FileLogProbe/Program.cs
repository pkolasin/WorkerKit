using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorkerKit.Hosting;

if (args.Length >= 3 && args[0] == "hold")
{
    using var stream = new FileStream(args[1], FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
    if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
    {
        stream.Lock(0, 1);
    }

    File.WriteAllText(args[1] + ".ready", "held");
    Thread.Sleep(int.Parse(args[2]));
    if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
    {
        stream.Unlock(0, 1);
    }

    return 0;
}

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: FileLogProbe <directory> <count> <prefix>");
    return 1;
}

var root = args[0];
var count = int.Parse(args[1]);
var prefix = args[2];
using var host = WorkerHostBuilder.Create(
    ["--LogFile:QueueCapacity", "100000", "--hostBuilder:reloadConfigOnChange", "false"],
    contentRoot: root,
    environmentName: "Production",
    operatingSystemIntegration: false).Build();
var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe");
for (var index = 0; index < count; index++)
{
    logger.LogInformation("{Prefix} line {Index}", prefix, index);
}

return 0;

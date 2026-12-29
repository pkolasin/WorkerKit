using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting;
using WorkerKit.Hosting.DependencyInjection;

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

if (args.Length >= 3 && args[0] == "sigterm-run")
{
    var instanceDir = args[1];
    var drainMs = int.Parse(args[2]);
    var app = WorkerApp.CreateBuilder<Program>(
    [
        "run",
        "--instance-dir", instanceDir,
        "--LogFile:Enabled", "false",
        "--Ipc:Enabled", "false",
        "--Health:EnableHttpListener", "false",
        "--HostOptions:ShutdownTimeout", "00:00:15",
    ]);
    app.ConfigureHost(builder =>
    {
        builder.Services.AddHostedService(sp =>
            new SlowDrainService(sp.GetRequiredService<IHostApplicationLifetime>(), drainMs));
    });
    return await app.RunAsync();
}

if (args.Length >= 3 && args[0] == "sigterm-prebuilt")
{
    var instanceDir = args[1];
    var drainMs = int.Parse(args[2]);
    string[] hostArgs =
    [
        "run",
        "--instance-dir", instanceDir,
        "--LogFile:Enabled", "false",
        "--Ipc:Enabled", "false",
        "--Health:EnableHttpListener", "false",
        "--HostOptions:ShutdownTimeout", "00:00:15",
    ];
    var builder = Host.CreateApplicationBuilder(hostArgs);
    builder.AddWorkerKit(hostArgs);
    builder.Services.AddHostedService(sp =>
        new SlowDrainService(sp.GetRequiredService<IHostApplicationLifetime>(), drainMs));
    var commands = WorkerCommands.Create(hostArgs).AttachHostBuilder(builder);
    using var host = builder.Build();
    return await commands.RunAsync(host, hostArgs);
}

if (args.Length >= 3 && args[0] == "sigterm-cmd")
{
    var instanceDir = args[1];
    var cleanupMs = int.Parse(args[2]);
    var app = WorkerApp.CreateBuilder<Program>(
    [
        "slow-cmd",
        "--instance-dir", instanceDir,
    ]);
    app.ConfigureHost(builder =>
    {
        builder.Services.AddSingleton(new SlowCommandSettings(cleanupMs));
    });
    app.Commands.Add<SlowCleanupCommand>();
    return await app.RunAsync();
}

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: FileLogProbe <directory> <count> <prefix>");
    return 1;
}

var root = args[0];
var count = int.Parse(args[1]);
var prefix = args[2];
using var logHost = WorkerHostBuilder.Create(
    ["--LogFile:QueueCapacity", "100000", "--hostBuilder:reloadConfigOnChange", "false"],
    contentRoot: root,
    environmentName: "Production",
    operatingSystemIntegration: false).Build();
var logger = logHost.Services.GetRequiredService<ILoggerFactory>().CreateLogger("probe");
for (var index = 0; index < count; index++)
{
    logger.LogInformation("{Prefix} line {Index}", prefix, index);
}

return 0;

internal sealed record SlowCommandSettings(int CleanupMs);

internal sealed class SlowDrainService(IHostApplicationLifetime lifetime, int drainMs) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifetime.ApplicationStarted.Register(() =>
        {
            Console.WriteLine("READY");
            Console.Out.Flush();
        });
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Console.WriteLine("STOPPING");
        Console.Out.Flush();
        await Task.Delay(drainMs, cancellationToken);
        Console.WriteLine("DRAINED");
        Console.Out.Flush();
    }
}

internal sealed class SlowCleanupCommand(SlowCommandSettings settings) : IWorkerCommand
{
    public static CommandSpec Spec { get; } = new("slow-cmd", "Waits for cancellation then cleans up.");

    public async Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        // Yield once so System.CommandLine finishes registering ProcessTerminationHandler after starting the action task.
        await Task.Delay(50, cancellationToken);
        Console.WriteLine("READY");
        Console.Out.Flush();
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("CANCELED");
            Console.Out.Flush();
            await Task.Delay(settings.CleanupMs);
            Console.WriteLine("CLEANED_UP");
            Console.Out.Flush();
            return 0;
        }

        return 0;
    }
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.AspNetCore.Tests;

[CollectionDefinition("Console", DisableParallelization = true)]
public sealed class ConsoleCollection;

internal sealed class TempInstanceDir : IDisposable
{
    public TempInstanceDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wk-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch
        {
        }
    }
}

internal static class TestServerHelper
{
    public static async Task<(Uri BaseAddress, CancellationTokenSource Cts, Task<int> RunTask)> StartEphemeralAsync(WebApplication app)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Register(() => started.TrySetResult());

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var runTask = Task.Run(() => app.RunWorkerKitAsync(cts.Token));

        var completed = await Task.WhenAny(started.Task, runTask);
        if (completed == runTask)
        {
            var code = await runTask;
            throw new InvalidOperationException($"WebApplication exited before starting (exit code {code}).");
        }

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.FirstOrDefault()
            ?? throw new InvalidOperationException("Kestrel did not publish a bound address.");
        return (new Uri(address), cts, runTask);
    }

    public static async Task<int> StopAsync(CancellationTokenSource cts, Task<int> runTask)
    {
        cts.Cancel();
        var exitCode = await runTask.WaitAsync(TimeSpan.FromSeconds(15));
        cts.Dispose();
        return exitCode;
    }

    public static async Task<(int ExitCode, string StdOut, string StdErr)> CaptureConsoleAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        try
        {
            var code = await action();
            return (code, outWriter.ToString(), errWriter.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}

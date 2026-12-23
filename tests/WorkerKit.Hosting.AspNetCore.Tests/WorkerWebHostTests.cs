using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WorkerKit.Hosting.AspNetCore;

namespace WorkerKit.Hosting.AspNetCore.Tests;

public sealed class WorkerWebHostTests
{
    [Fact]
    public void CreateBuilder_defaults_ContentRootPath_to_BaseDirectory()
    {
        var builder = WorkerWebHost.CreateBuilder([]);

        Assert.Equal(
            Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(builder.Environment.ContentRootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    [Fact]
    public void AddWorkerKitWebHost_never_registers_HealthEndpointWorker()
    {
        using var dir = new TempInstanceDir();
        var builder = WorkerWebHost.CreateBuilder(["--instance-dir", dir.Path]);
        builder.AddWorkerKitWebHost(["--instance-dir", dir.Path], options =>
        {
            options.OperatingSystemIntegration = false;
            options.HttpHealthListener = true;
        });

        Assert.DoesNotContain(
            builder.Services,
            descriptor => descriptor.ServiceType == typeof(IHostedService)
                && string.Equals(descriptor.ImplementationType?.Name, "HealthEndpointWorker", StringComparison.Ordinal));
    }
}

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

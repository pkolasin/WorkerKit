using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WorkerKit.Hosting.AspNetCore.Tests;

[Collection("Console")]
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
    public void CreateBuilder_preserves_ASPNETCORE_ENVIRONMENT()
    {
        var previous = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Staging");
        try
        {
            var builder = WorkerWebHost.CreateBuilder([]);
            Assert.Equal("Staging", builder.Environment.EnvironmentName);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", previous);
        }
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

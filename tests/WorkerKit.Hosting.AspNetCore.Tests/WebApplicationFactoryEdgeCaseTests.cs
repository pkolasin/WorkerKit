using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WorkerKit.AspNetCoreFactoryHost;

namespace WorkerKit.Hosting.AspNetCore.Tests;

/// <summary>Hosted service that fails host startup with <see cref="InvalidOperationException"/>.</summary>
public sealed class FailingStartupService : IHostedService
{
    public const string Message = "Factory host startup failed on purpose.";

    public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException(Message);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

// These tests change process environment variables or rely on the content root, so they do not run in parallel.
[Collection("Console")]
public sealed class WebApplicationFactoryEdgeCaseTests
{
    [Fact]
    public async Task UseContentRoot_loads_configuration_from_that_directory()
    {
        using var dir = new TempInstanceDir();
        await File.WriteAllTextAsync(Path.Combine(dir.Path, "appsettings.json"), "{ \"FactoryProbe\": \"from-content-root\" }");

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseContentRoot(dir.Path));
        using var client = factory.CreateClient();

        var environment = factory.Services.GetRequiredService<IHostEnvironment>();
        Assert.Equal(Normalize(dir.Path), Normalize(environment.ContentRootPath));
        Assert.Equal("from-content-root", factory.Services.GetRequiredService<IConfiguration>()["FactoryProbe"]);
    }

    [Fact]
    public void CreateBuilder_honors_contentRoot_argument_and_environment_variables()
    {
        using var dir = new TempInstanceDir();
        var previousAspNetCore = Environment.GetEnvironmentVariable("ASPNETCORE_CONTENTROOT");
        var previousDotnet = Environment.GetEnvironmentVariable("DOTNET_CONTENTROOT");
        try
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_CONTENTROOT", null);
            Environment.SetEnvironmentVariable("DOTNET_CONTENTROOT", null);

            foreach (string[] args in new string[][]
            {
                ["--contentRoot", dir.Path],
                ["--contentRoot=" + dir.Path],
                ["--CONTENTROOT=" + dir.Path],
                ["/contentRoot=" + dir.Path],
            })
            {
                var builder = WorkerWebHost.CreateBuilder(args);
                Assert.Equal(Normalize(dir.Path), Normalize(builder.Environment.ContentRootPath));
            }

            var fromOptions = WorkerWebHost.CreateBuilder(new WebApplicationOptions
            {
                Args = ["--contentRoot=" + dir.Path],
            });
            Assert.Equal(Normalize(dir.Path), Normalize(fromOptions.Environment.ContentRootPath));

            Environment.SetEnvironmentVariable("ASPNETCORE_CONTENTROOT", dir.Path);
            Assert.Equal(Normalize(dir.Path), Normalize(WorkerWebHost.CreateBuilder([]).Environment.ContentRootPath));

            Environment.SetEnvironmentVariable("ASPNETCORE_CONTENTROOT", null);
            Environment.SetEnvironmentVariable("DOTNET_CONTENTROOT", dir.Path);
            Assert.Equal(Normalize(dir.Path), Normalize(WorkerWebHost.CreateBuilder([]).Environment.ContentRootPath));

            Environment.SetEnvironmentVariable("DOTNET_CONTENTROOT", null);
            Assert.Equal(
                Normalize(AppContext.BaseDirectory),
                Normalize(WorkerWebHost.CreateBuilder(["--contentRootish=x"]).Environment.ContentRootPath));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_CONTENTROOT", previousAspNetCore);
            Environment.SetEnvironmentVariable("DOTNET_CONTENTROOT", previousDotnet);
        }
    }

    [Fact]
    public async Task Uppercase_environment_switch_from_ASPNETCORE_ENVIRONMENT_is_accepted()
    {
        var previous = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Production");
        try
        {
            await using var factory = new WebApplicationFactory<Program>();
            using var client = factory.CreateClient();

            // When ASPNETCORE_ENVIRONMENT is set, WebApplicationFactory passes it as the uppercase switch --ENVIRONMENT=<value>.
            Assert.Equal(Environments.Production, factory.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);
            Assert.NotNull(factory.Services.GetRequiredService<FactoryMarker>());
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", previous);
        }
    }

    [Fact]
    public async Task UseSetting_overrides_reach_configuration()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder
                .UseSetting("DevPersona:Enabled", "true")
                .UseSetting("FactoryFlatKey", "flat-value"));
        using var client = factory.CreateClient();

        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        Assert.Equal("true", configuration["DevPersona:Enabled"]);
        Assert.Equal("flat-value", configuration["FactoryFlatKey"]);
    }

    [Fact]
    public async Task Startup_exception_propagates_from_WebApplicationFactory()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                services.AddHostedService<FailingStartupService>()));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var client = factory.CreateClient();
            await client.GetAsync("/ping");
        });

        Assert.Equal(FailingStartupService.Message, exception.Message);
    }

    [Fact]
    public async Task Startup_exception_propagates_when_the_critical_log_hits_a_disposed_logger_provider()
    {
        // Simulates the Windows EventLog provider, which can throw ObjectDisposedException ('EventLogInternal')
        // when RunCommand logs the startup failure after the host disposed its logger providers.
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.AddHostedService<FailingStartupService>();
                services.AddSingleton<ILoggerProvider, DisposedLoggerProvider>();
            }));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var client = factory.CreateClient();
            await client.GetAsync("/ping");
        });

        Assert.Equal(FailingStartupService.Message, exception.Message);
    }

    [Fact]
    public async Task ValidateOnStart_failure_propagates_from_WebApplicationFactory()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                services.AddOptions<FactoryProbeOptions>()
                    .Validate(_ => false, FactoryProbeOptions.FailureMessage)
                    .ValidateOnStart()));

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
        {
            using var client = factory.CreateClient();
            await client.GetAsync("/ping");
        });

        Assert.Contains(FactoryProbeOptions.FailureMessage, exception.Message, StringComparison.Ordinal);
        Assert.Contains(exception.Failures, failure => failure.Contains(FactoryProbeOptions.FailureMessage, StringComparison.Ordinal));
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

/// <summary>Options whose <c>ValidateOnStart()</c> registration always fails.</summary>
public sealed class FactoryProbeOptions
{
    public const string FailureMessage = "Custom startup validation failure";
}

/// <summary>Throws <see cref="ObjectDisposedException"/> from every critical write, like a disposed Windows EventLog provider.</summary>
public sealed class DisposedLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new DisposedLogger();

    public void Dispose()
    {
    }

    private sealed class DisposedLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Critical)
            {
                throw new ObjectDisposedException("EventLogInternal");
            }
        }
    }
}

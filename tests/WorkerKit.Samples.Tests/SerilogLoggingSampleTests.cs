using System.Text.Json;
using WorkerKit.Samples.SerilogLogging;
using WorkerKit.Testing;

namespace WorkerKit.Samples.Tests;

public sealed class SerilogLoggingSampleTests
{
    [Fact]
    public async Task Log_demo_json_keeps_stdout_valid_json_and_captures_in_custom_sink()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            await using var tester = WorkerAppTester.Create<SerilogLoggingSampleTests>()
                .ConfigureApp(app => app.AddSerilogSample())
                .Build();

            var result = await tester.RunCommandAsync("log-demo", "--json");
            Assert.Equal(0, result.ExitCode);

            using var doc = JsonDocument.Parse(result.StandardOutput);
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var root = doc.RootElement.GetProperty("data");
            Assert.True(root.GetProperty("customSinkCapturedCount").GetInt32() >= 2);
            Assert.True(root.GetProperty("logFileEnabled").GetBoolean());
            Assert.Equal("serilog", root.GetProperty("logFileWriter").GetString());
            Assert.False(root.GetProperty("seqEnabled").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("instanceName").GetString()));

            Assert.DoesNotContain("Serilog demo event emitted", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Serilog demo event emitted", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }
    }

    [Fact]
    public async Task Check_config_succeeds_with_default_settings()
    {
        await using var tester = WorkerAppTester.Create<SerilogLoggingSampleTests>()
            .ConfigureApp(app => app.AddSerilogSample())
            .Build();

        var result = await tester.RunCommandAsync("check-config");
        Assert.Equal(0, result.ExitCode);
    }
}

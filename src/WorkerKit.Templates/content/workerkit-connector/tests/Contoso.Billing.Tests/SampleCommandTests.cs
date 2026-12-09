using System.Text.Json;
using Contoso.Billing;
using WorkerKit.Hosting.Cli;
using WorkerKit.Testing;

namespace Contoso.Billing.Tests;

public sealed class SampleCommandTests
{
    [Fact]
    public async Task Sample_command_writes_the_id_as_text_and_json()
    {
        await using var tester = CreateTester();

        var text = await tester.RunCommandAsync("sample", "--id", " demo ");
        var json = await tester.RunCommandAsync("sample", "--id", " demo ", "--json");
        var document = json.ReadJson();

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Equal("demo", text.StandardOutput.Trim());
        Assert.DoesNotContain("\"ok\"", text.StandardOutput, StringComparison.Ordinal);

        Assert.Equal(ExitCodes.Success, json.ExitCode);
        Assert.True(document.Ok);
        Assert.Equal(JsonValueKind.Object, document.Data.ValueKind);
        Assert.Equal("demo", document.Data.GetProperty("id").GetString());
        Assert.Contains("\"ok\":true", json.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Blank_id_is_an_error_in_text_and_json()
    {
        await using var tester = CreateTester();

        var text = await tester.RunCommandAsync("sample", "--id", " ");
        var json = await tester.RunCommandAsync("sample", "--id", " ", "--json");
        var document = json.ReadJson();

        Assert.Equal(ExitCodes.Error, text.ExitCode);
        Assert.Contains("--id is required.", text.StandardError, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(text.StandardOutput));

        Assert.Equal(ExitCodes.Error, json.ExitCode);
        Assert.False(document.Ok);
        Assert.Equal(CommandErrorCodes.CommandFailed, document.ErrorCode);
        Assert.Contains("--id is required.", document.ErrorMessage, StringComparison.Ordinal);
    }

    private static WorkerAppTester CreateTester()
    {
        return WorkerAppTester.Create<SamplePollingWorker>(options => options.EnvPrefix = "CONTOSOBILLING")
            .ConfigureApp(app =>
            {
                app.Commands.Add<SampleCommand>();
                app.ConfigureHost(builder => builder.AddContosoBillingConnector());
            })
            .Build();
    }
}

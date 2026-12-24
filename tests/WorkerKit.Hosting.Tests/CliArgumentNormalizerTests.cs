using System.CommandLine;

namespace WorkerKit.Hosting.Tests;

public sealed class CliArgumentNormalizerTests
{
    private static ParseResult Parse(params string[] args) => WorkerCommands.Create([]).Parse(args);

    [Theory]
    [InlineData("--ENVIRONMENT=Production")]
    [InlineData("--CONTENTROOT=/tmp")]
    [InlineData("--ApplicationName=App")]
    [InlineData("/environment=Production")]
    public void Host_switches_are_accepted_case_insensitively(string argument)
    {
        var parse = Parse(argument);

        Assert.Empty(parse.Errors);
    }

    [Theory]
    [InlineData("--DevPersona:Enabled=true")]
    [InlineData("--DevPersona:Enabled", "true")]
    public void Configuration_overrides_with_a_colon_are_accepted_on_the_root_command(string first, string? second = null)
    {
        var parse = second is null ? Parse(first) : Parse(first, second);

        Assert.Empty(parse.Errors);
    }

    [Theory]
    [InlineData("--instance-dir")]
    [InlineData("--instance")]
    public void Global_options_before_a_subcommand_still_select_that_subcommand(string option)
    {
        var parse = Parse(option, "some-value", "modules", "--unknown-flag");

        Assert.NotEmpty(parse.Errors);
    }

    [Fact]
    public void Configuration_overrides_with_a_colon_are_accepted_on_run()
    {
        var parse = Parse("run", "--Worker:PollIntervalSeconds", "30");

        Assert.Empty(parse.Errors);
    }

    [Fact]
    public void Unknown_flat_switch_on_the_root_command_is_still_an_error_outside_TestServer()
    {
        var parse = Parse("--unknown-flag");

        Assert.NotEmpty(parse.Errors);
    }

    [Fact]
    public void Unknown_flat_setting_on_the_root_command_is_still_an_error_outside_TestServer()
    {
        var parse = Parse("--FlatKey=value");

        Assert.NotEmpty(parse.Errors);
    }

    [Theory]
    [InlineData("modules")]
    [InlineData("health")]
    [InlineData("version")]
    public void Configuration_override_syntax_does_not_hide_unknown_options_on_other_commands(string command)
    {
        var unknown = Parse(command, "--unknown-flag");
        Assert.NotEmpty(unknown.Errors);

        // Configuration overrides are accepted only on the root command and run.
        var colon = Parse(command, "--Section:Key=value");
        Assert.NotEmpty(colon.Errors);
    }

    [Fact]
    public void Original_arguments_are_not_modified()
    {
        string[] args = ["--ENVIRONMENT=Production", "--DevPersona:Enabled=true"];
        var copy = (string[])args.Clone();

        WorkerCommands.Create(args).Parse(args);

        Assert.Equal(copy, args);
    }
}

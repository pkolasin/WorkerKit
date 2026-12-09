namespace WorkerKit.Hosting.Cli;

/// <summary>Stable <c>error.code</c> values written when <c>--json</c> reports a failure.</summary>
public static class CommandErrorCodes
{
    /// <summary>Options validation failed. The value is <c>invalid_configuration</c>.</summary>
    public const string InvalidConfiguration = "invalid_configuration";

    /// <summary>The command returned a non-zero exit code or threw. The value is <c>command_failed</c>.</summary>
    public const string CommandFailed = "command_failed";
}

using WorkerKit.Abstractions.Identity;
using WorkerKit.Hosting.Cli.Help;

namespace WorkerKit.Hosting.Cli.Commands;

internal static class HelpCommand
{
    public static Command Create(Func<RootCommand> root, WorkerAppIdentity identity, Option<bool> json)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(json);
        var path = new Argument<string[]>("command")
        {
            Description = "Command path, for example: <command>. Empty lists all commands.",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var markdown = new Option<bool>("--markdown")
        {
            Description = "Print the full CLI reference as Markdown.",
        };

        var command = new Command("help", "Show help for a command, or list all commands with their options.");
        command.Add(path);
        command.Add(markdown);
        command.SetAction((parseResult, cancellationToken) => CommandPipeline.RunAsync(
            parseResult,
            json,
            cancellationToken,
            _ => Task.FromResult(Write(parseResult, root, identity, path, markdown))));
        return command;
    }

    private static int Write(
        ParseResult parseResult,
        Func<RootCommand> root,
        WorkerAppIdentity identity,
        Argument<string[]> path,
        Option<bool> markdown)
    {
        var tokens = parseResult.GetValue(path) ?? [];
        var output = parseResult.InvocationConfiguration.Output ?? Console.Out;
        if (CommandOutputScope.IsJson)
        {
            return WriteJson(parseResult, root, identity, tokens, markdown);
        }

        if (tokens.Length > 0)
        {
            // Same text as "<command> --help", including the caller's output writer.
            return root().Parse([.. tokens, "--help"]).Invoke(parseResult.InvocationConfiguration);
        }

        var model = CliModel.Describe(root(), identity);
        ICliWriter writer = parseResult.GetValue(markdown)
            ? new MarkdownCliWriter(identity)
            : new TextCliWriter(identity);
        writer.Write(model, output);
        return ExitCodes.Success;
    }

    private static int WriteJson(
        ParseResult parseResult,
        Func<RootCommand> root,
        WorkerAppIdentity identity,
        string[] tokens,
        Option<bool> markdown)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code;
        if (tokens.Length > 0)
        {
            code = root().Parse([.. tokens, "--help"]).Invoke(new InvocationConfiguration
            {
                Output = stdout,
                Error = stderr,
            });
        }
        else
        {
            var model = CliModel.Describe(root(), identity);
            ICliWriter writer = parseResult.GetValue(markdown)
                ? new MarkdownCliWriter(identity)
                : new TextCliWriter(identity);
            writer.Write(model, stdout);
            code = ExitCodes.Success;
        }

        if (code != 0)
        {
            var message = stderr.ToString().Trim();
            if (message.Length == 0)
            {
                message = stdout.ToString().Trim();
            }

            if (message.Length == 0)
            {
                message = "The command failed.";
            }

            if (CommandOutputScope.Current is JsonCommandOutput json)
            {
                json.SetFailure(CommandErrorCodes.CommandFailed, message);
            }

            return code;
        }

        var text = stdout.ToString();
        CommandOutputScope.Current?.WriteResult(text, CommandJsonContext.Default.String, static value => value);
        return ExitCodes.Success;
    }
}

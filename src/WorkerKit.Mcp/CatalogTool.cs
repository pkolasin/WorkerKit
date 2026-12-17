using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Mcp;

internal sealed class CatalogTool : McpServerTool
{
    private readonly ToolDefinition _definition;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger _logger;

    public CatalogTool(ToolDefinition definition, IServiceScopeFactory scopes, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(logger);
        _definition = definition;
        _scopes = scopes;
        _logger = logger;
    }

    public override IReadOnlyList<object> Metadata { get; } = [];

    public override Tool ProtocolTool => _definition.ProtocolTool;

    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = Stopwatch.GetTimestamp();
        var outcome = "error";
        try
        {
            var completed = await InvokeCoreAsync(request, cancellationToken).ConfigureAwait(false);
            outcome = completed.Outcome;
            return completed.Result;
        }
        finally
        {
            var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _logger.LogInformation(
                "MCP tool {ToolName} risk {Risk} outcome {Outcome} completed in {DurationMilliseconds} ms.",
                _definition.Name,
                _definition.Risk,
                outcome,
                elapsed);
        }
    }

    private async Task<(CallToolResult Result, string Outcome)> InvokeCoreAsync(
        RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken)
    {
        var arguments = request.Params?.Arguments;
        if (!TryReadFlag(arguments, "confirm", _definition.RequiresConfirm, out var confirm, out var flagError)
            || !TryReadFlag(arguments, "dry_run", _definition.ExposesDryRun, out var dryRun, out flagError))
        {
            return (McpResults.Failure(CommandErrorCodes.CommandFailed, flagError!), "rejected");
        }

        if (_definition.RequiresConfirm && confirm != true)
        {
            return (
                McpResults.Failure(
                    CommandErrorCodes.CommandFailed,
                    $"Tool '{_definition.Name}' is destructive and requires confirm set to true."),
                "rejected");
        }

        if (dryRun == true && _definition.DryRunOption is null)
        {
            return (
                McpResults.Failure(
                    CommandErrorCodes.CommandFailed,
                    $"Tool '{_definition.Name}' supports dry run but has no --dry-run option."),
                "rejected");
        }

        JsonCommandArgs args;
        try
        {
            args = JsonCommandArgs.Bind(_definition, ArgumentsElement(arguments), dryRun);
        }
        catch (CommandJsonException exception)
        {
            return (McpResults.Failure(CommandErrorCodes.CommandFailed, exception.Message), "rejected");
        }

        await using var scope = _scopes.CreateAsyncScope();
        var redactor = scope.ServiceProvider.GetService<IRedactor>();
        var output = new McpCommandOutput();
        int code;
        try
        {
            code = await _definition.Registration.InvokeAsync(scope, args, output, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var message = redactor?.Redact(exception.Message) ?? exception.Message;
            return (McpResults.Failure(CommandErrorCodes.CommandFailed, message), "error");
        }

        var json = output.Capture(code);
        if (redactor is not null)
        {
            json = redactor.Redact(json);
        }

        return (McpResults.FromJson(json, isError: code != 0), code == 0 ? "success" : "error");
    }

    private static bool TryReadFlag(
        IDictionary<string, JsonElement>? arguments,
        string name,
        bool expected,
        out bool? value,
        out string? error)
    {
        value = null;
        error = null;
        if (arguments is null || !arguments.TryGetValue(name, out var element))
        {
            return true;
        }

        if (!expected)
        {
            error = $"Unexpected parameter '{name}'.";
            return false;
        }

        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = element.GetBoolean();
            return true;
        }

        error = $"Invalid value for '{name}': expected true or false.";
        return false;
    }

    private static JsonElement ArgumentsElement(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return default;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var pair in arguments)
            {
                writer.WritePropertyName(pair.Key);
                pair.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }
}

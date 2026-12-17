using ModelContextProtocol.Protocol;

namespace WorkerKit.Mcp;

internal sealed class ToolDefinition
{
    public required WorkerCommandRegistration Registration { get; init; }

    public required string Name { get; init; }

    public required CommandRisk Risk { get; init; }

    public required Tool ProtocolTool { get; init; }

    public required IReadOnlyList<ExposedParameter> Parameters { get; init; }

    public required bool RequiresConfirm { get; init; }

    public required bool ExposesDryRun { get; init; }

    public CommandOption<bool>? DryRunOption { get; init; }
}

internal sealed class ExposedParameter
{
    public required CommandParameter Parameter { get; init; }

    public required string PropertyName { get; init; }
}

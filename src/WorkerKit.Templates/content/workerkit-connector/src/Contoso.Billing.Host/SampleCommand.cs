using System.Text.Json.Serialization;

namespace Contoso.Billing;

public sealed class SampleHandler(ICommandOutput output)
{
    public Task<int> ExecuteAsync(string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(id))
        {
            output.WriteError("--id is required.");
            return Task.FromResult(1);
        }

        var result = new SampleResult { Id = id.Trim() };
        // Text mode writes the id. --json serializes SampleResult into data and does not reflect.
        output.WriteResult(result, SampleJsonContext.Default.SampleResult, text: static item => item.Id);
        return Task.FromResult(0);
    }
}

public sealed class SampleCommand(SampleHandler handler) : IWorkerCommand
{
    public static CommandOption<string> ItemId { get; } = new("--id", "Id of the sample item.")
    {
        Required = true,
    };

    public static CommandSpec Spec { get; } = new CommandSpec("sample", "Print one sample item id.")
    {
        ItemId,
    }.ForAgents(CommandRisk.ReadOnly);

    public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
    {
        return handler.ExecuteAsync(args.Get(ItemId) ?? "", cancellationToken);
    }
}

/// <summary>Structured result for <see cref="SampleCommand"/>. JSON mode writes this object as <c>data</c>.</summary>
public sealed class SampleResult
{
    /// <summary>Trimmed item id.</summary>
    public string Id { get; set; } = "";
}

/// <summary>Source-generated metadata for <see cref="SampleResult"/>. Serialization does not reflect.</summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Serialization,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SampleResult))]
public partial class SampleJsonContext : JsonSerializerContext
{
}

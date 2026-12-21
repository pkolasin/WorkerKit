using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace WorkerKit.Mcp;

internal static class McpResults
{
    public static CallToolResult Success(string json) => FromJson(json, isError: false);

    public static CallToolResult Failure(string code, string message) => FromJson(FailureJson(code, message), isError: true);

    public static string FailureJson(string code, string message) =>
        "{\"ok\":false,\"error\":{\"code\":"
        + JsonSerializer.Serialize(code, McpJsonContext.Default.String)
        + ",\"message\":"
        + JsonSerializer.Serialize(message, McpJsonContext.Default.String)
        + "}}";

    public static CallToolResult FromJson(string json, bool isError)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonElement? structured = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            structured = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            structured = null;
        }

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = json }],
            StructuredContent = structured,
            IsError = isError,
        };
    }
}

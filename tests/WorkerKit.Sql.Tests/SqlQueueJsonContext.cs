using System.Text.Json.Serialization;

namespace WorkerKit.Sql.Tests;

[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(SqlQueueTestPayload))]
internal sealed partial class SqlQueueTestJsonContext : JsonSerializerContext
{
}

internal sealed record SqlQueueTestPayload(string Text);

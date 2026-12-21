using System.Text.Json.Serialization;

namespace WorkerKit.Sql.Queues;

/// <summary>AOT serializer context for queue header dictionaries.</summary>
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class SqlQueueJsonContext : JsonSerializerContext
{
}

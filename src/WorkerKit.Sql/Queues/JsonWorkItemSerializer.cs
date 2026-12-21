using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Sql.Queues;

/// <summary>
/// Serializes queue payloads with <see cref="System.Text.Json"/> and a <see cref="JsonTypeInfo{T}"/> so Native AOT does not need reflection.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class JsonWorkItemSerializer<T> : IWorkItemSerializer<T>
{
    private readonly JsonTypeInfo<T> _typeInfo;

    /// <summary>Stores the source-generated type info used to serialize and deserialize.</summary>
    /// <param name="typeInfo">AOT type info for <typeparamref name="T"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is null.</exception>
    public JsonWorkItemSerializer(JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        _typeInfo = typeInfo;
    }

    /// <inheritdoc />
    public string Serialize(T payload) => JsonSerializer.Serialize(payload, _typeInfo);

    /// <inheritdoc />
    public T Deserialize(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var value = JsonSerializer.Deserialize(data, _typeInfo);
        if (value is null && default(T) is not null)
        {
            throw new InvalidOperationException("The queue payload deserialized to null.");
        }

        return value!;
    }
}

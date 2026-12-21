namespace WorkerKit.Sql.Queues;

/// <summary>
/// AOT-safe payload serializer for <see cref="SqlWorkQueue{T}"/>.
/// Implementations must not use runtime reflection.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public interface IWorkItemSerializer<T>
{
    /// <summary>Serializes <paramref name="payload"/> to text stored in the queue table.</summary>
    /// <param name="payload">Payload to store.</param>
    /// <returns>The serialized payload.</returns>
    string Serialize(T payload);

    /// <summary>Deserializes a payload previously written by <see cref="Serialize"/>.</summary>
    /// <param name="data">Serialized payload text.</param>
    /// <returns>The payload.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    T Deserialize(string data);
}

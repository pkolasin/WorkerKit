using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// Fluent, reflection-free builder for a JSON Merge Patch document (RFC 7396, <c>application/merge-patch+json</c>).
/// A property that is not mentioned is left unchanged by the server, <see cref="Clear"/> writes JSON <c>null</c>
/// to remove the property, and <c>Set</c> writes a new value.
/// </summary>
public sealed class JsonMergePatch
{
    private static readonly JsonWriterOptions JsonWriterOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<KeyValuePair<string, Action<Utf8JsonWriter>>> _members = [];

    /// <summary>Creates an empty merge patch.</summary>
    public JsonMergePatch()
    {
    }

    /// <summary>Creates an empty merge patch.</summary>
    /// <returns>A new <see cref="JsonMergePatch"/>.</returns>
    public static JsonMergePatch Create() => new();

    /// <summary>Number of properties in the patch.</summary>
    public int Count => _members.Count;

    /// <summary>True when the patch contains no properties.</summary>
    public bool IsEmpty => _members.Count == 0;

    /// <summary>Sets <paramref name="propertyName"/> to a string, or to JSON <c>null</c> when <paramref name="value"/> is null.</summary>
    public JsonMergePatch Set(string propertyName, string? value) =>
        Put(propertyName, writer => WriteNullableString(writer, value));

    /// <summary>Sets <paramref name="propertyName"/> to a Boolean.</summary>
    public JsonMergePatch Set(string propertyName, bool value) =>
        Put(propertyName, writer => writer.WriteBooleanValue(value));

    /// <summary>Sets <paramref name="propertyName"/> to a 32-bit integer.</summary>
    public JsonMergePatch Set(string propertyName, int value) =>
        Put(propertyName, writer => writer.WriteNumberValue(value));

    /// <summary>Sets <paramref name="propertyName"/> to a 64-bit integer.</summary>
    public JsonMergePatch Set(string propertyName, long value) =>
        Put(propertyName, writer => writer.WriteNumberValue(value));

    /// <summary>Sets <paramref name="propertyName"/> to a double-precision number.</summary>
    public JsonMergePatch Set(string propertyName, double value) =>
        Put(propertyName, writer => writer.WriteNumberValue(value));

    /// <summary>Sets <paramref name="propertyName"/> to a decimal number.</summary>
    public JsonMergePatch Set(string propertyName, decimal value) =>
        Put(propertyName, writer => writer.WriteNumberValue(value));

    /// <summary>Sets <paramref name="propertyName"/> to an ISO 8601 round-trip timestamp.</summary>
    public JsonMergePatch Set(string propertyName, DateTimeOffset value) =>
        Put(propertyName, writer => writer.WriteStringValue(value.ToString("O", CultureInfo.InvariantCulture)));

    /// <summary>Sets <paramref name="propertyName"/> to a GUID in the <c>D</c> format.</summary>
    public JsonMergePatch Set(string propertyName, Guid value) =>
        Put(propertyName, writer => writer.WriteStringValue(value));

    /// <summary>Sets <paramref name="propertyName"/> to a nested merge patch object.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null. Use <see cref="Clear"/> to write JSON <c>null</c>.</exception>
    public JsonMergePatch Set(string propertyName, JsonMergePatch value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Put(propertyName, value.WriteTo);
    }

    /// <summary>Sets <paramref name="propertyName"/> to <paramref name="value"/> serialized with <paramref name="typeInfo"/>.</summary>
    /// <remarks>A null <paramref name="value"/> is written as JSON <c>null</c>, which removes the property on the server.</remarks>
    public JsonMergePatch Set<T>(string propertyName, T value, JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        return Put(propertyName, writer => writer.WriteRawValue(bytes, skipInputValidation: true));
    }

    /// <summary>Writes <c>"propertyName": null</c>, which asks the server to remove the property.</summary>
    public JsonMergePatch Clear(string propertyName) =>
        Put(propertyName, writer => writer.WriteNullValue());

    /// <summary>Serializes the patch to UTF-8 JSON.</summary>
    public byte[] ToUtf8Bytes()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, JsonWriterOptions))
        {
            WriteTo(writer);
        }

        return stream.ToArray();
    }

    /// <summary>Serializes the patch to a JSON string.</summary>
    public string ToJsonString() => Encoding.UTF8.GetString(ToUtf8Bytes());

    internal void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        foreach (var (name, write) in _members)
        {
            writer.WritePropertyName(name);
            write(writer);
        }

        writer.WriteEndObject();
    }

    internal static void WriteNullableString(Utf8JsonWriter writer, string? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }

    private JsonMergePatch Put(string propertyName, Action<Utf8JsonWriter> write)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        for (var i = 0; i < _members.Count; i++)
        {
            if (string.Equals(_members[i].Key, propertyName, StringComparison.Ordinal))
            {
                _members[i] = new KeyValuePair<string, Action<Utf8JsonWriter>>(propertyName, write);
                return this;
            }
        }

        _members.Add(new KeyValuePair<string, Action<Utf8JsonWriter>>(propertyName, write));
        return this;
    }
}

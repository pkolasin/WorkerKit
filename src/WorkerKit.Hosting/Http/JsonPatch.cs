using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// Fluent, reflection-free builder for a JSON Patch document (RFC 6902, <c>application/json-patch+json</c>).
/// Paths are JSON Pointers (RFC 6901): the empty string or a string that starts with <c>/</c>.
/// </summary>
public sealed class JsonPatch
{
    private static readonly JsonWriterOptions JsonWriterOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<Operation> _operations = [];

    /// <summary>Creates an empty JSON Patch document.</summary>
    public JsonPatch()
    {
    }

    /// <summary>Creates an empty JSON Patch document.</summary>
    /// <returns>A new <see cref="JsonPatch"/>.</returns>
    public static JsonPatch Create() => new();

    /// <summary>Number of operations in the document.</summary>
    public int Count => _operations.Count;

    /// <summary>True when the document contains no operations.</summary>
    public bool IsEmpty => _operations.Count == 0;

    /// <summary>Adds an <c>add</c> operation with a string value, or JSON <c>null</c> when <paramref name="value"/> is null.</summary>
    public JsonPatch Add(string path, string? value) => AddValue("add", path, writer => JsonMergePatch.WriteNullableString(writer, value));

    /// <summary>Adds an <c>add</c> operation with a Boolean value.</summary>
    public JsonPatch Add(string path, bool value) => AddValue("add", path, writer => writer.WriteBooleanValue(value));

    /// <summary>Adds an <c>add</c> operation with a 32-bit integer value.</summary>
    public JsonPatch Add(string path, int value) => AddValue("add", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds an <c>add</c> operation with a 64-bit integer value.</summary>
    public JsonPatch Add(string path, long value) => AddValue("add", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds an <c>add</c> operation with a double-precision number value.</summary>
    public JsonPatch Add(string path, double value) => AddValue("add", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds an <c>add</c> operation with a decimal number value.</summary>
    public JsonPatch Add(string path, decimal value) => AddValue("add", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds an <c>add</c> operation with an ISO 8601 round-trip timestamp.</summary>
    public JsonPatch Add(string path, DateTimeOffset value) => AddValue("add", path, writer => WriteTimestamp(writer, value));

    /// <summary>Adds an <c>add</c> operation with a GUID in the <c>D</c> format.</summary>
    public JsonPatch Add(string path, Guid value) => AddValue("add", path, writer => writer.WriteStringValue(value));

    /// <summary>Adds an <c>add</c> operation whose value is serialized with <paramref name="typeInfo"/>.</summary>
    public JsonPatch Add<T>(string path, T value, JsonTypeInfo<T> typeInfo) => AddValue("add", path, SerializeValue(value, typeInfo));

    /// <summary>Adds an <c>add</c> operation with JSON <c>null</c>.</summary>
    public JsonPatch AddNull(string path) => AddValue("add", path, writer => writer.WriteNullValue());

    /// <summary>Adds a <c>remove</c> operation.</summary>
    public JsonPatch Remove(string path)
    {
        ValidatePointer(path, nameof(path));
        _operations.Add(new Operation("remove", path, null, null));
        return this;
    }

    /// <summary>Adds a <c>replace</c> operation with a string value, or JSON <c>null</c> when <paramref name="value"/> is null.</summary>
    public JsonPatch Replace(string path, string? value) => AddValue("replace", path, writer => JsonMergePatch.WriteNullableString(writer, value));

    /// <summary>Adds a <c>replace</c> operation with a Boolean value.</summary>
    public JsonPatch Replace(string path, bool value) => AddValue("replace", path, writer => writer.WriteBooleanValue(value));

    /// <summary>Adds a <c>replace</c> operation with a 32-bit integer value.</summary>
    public JsonPatch Replace(string path, int value) => AddValue("replace", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>replace</c> operation with a 64-bit integer value.</summary>
    public JsonPatch Replace(string path, long value) => AddValue("replace", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>replace</c> operation with a double-precision number value.</summary>
    public JsonPatch Replace(string path, double value) => AddValue("replace", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>replace</c> operation with a decimal number value.</summary>
    public JsonPatch Replace(string path, decimal value) => AddValue("replace", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>replace</c> operation with an ISO 8601 round-trip timestamp.</summary>
    public JsonPatch Replace(string path, DateTimeOffset value) => AddValue("replace", path, writer => WriteTimestamp(writer, value));

    /// <summary>Adds a <c>replace</c> operation with a GUID in the <c>D</c> format.</summary>
    public JsonPatch Replace(string path, Guid value) => AddValue("replace", path, writer => writer.WriteStringValue(value));

    /// <summary>Adds a <c>replace</c> operation whose value is serialized with <paramref name="typeInfo"/>.</summary>
    public JsonPatch Replace<T>(string path, T value, JsonTypeInfo<T> typeInfo) => AddValue("replace", path, SerializeValue(value, typeInfo));

    /// <summary>Adds a <c>replace</c> operation with JSON <c>null</c>.</summary>
    public JsonPatch ReplaceNull(string path) => AddValue("replace", path, writer => writer.WriteNullValue());

    /// <summary>Adds a <c>move</c> operation from <paramref name="from"/> to <paramref name="path"/>.</summary>
    public JsonPatch Move(string from, string path) => AddFrom("move", from, path);

    /// <summary>Adds a <c>copy</c> operation from <paramref name="from"/> to <paramref name="path"/>.</summary>
    public JsonPatch Copy(string from, string path) => AddFrom("copy", from, path);

    /// <summary>Adds a <c>test</c> operation with a string value, or JSON <c>null</c> when <paramref name="value"/> is null.</summary>
    public JsonPatch Test(string path, string? value) => AddValue("test", path, writer => JsonMergePatch.WriteNullableString(writer, value));

    /// <summary>Adds a <c>test</c> operation with a Boolean value.</summary>
    public JsonPatch Test(string path, bool value) => AddValue("test", path, writer => writer.WriteBooleanValue(value));

    /// <summary>Adds a <c>test</c> operation with a 32-bit integer value.</summary>
    public JsonPatch Test(string path, int value) => AddValue("test", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>test</c> operation with a 64-bit integer value.</summary>
    public JsonPatch Test(string path, long value) => AddValue("test", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>test</c> operation with a double-precision number value.</summary>
    public JsonPatch Test(string path, double value) => AddValue("test", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>test</c> operation with a decimal number value.</summary>
    public JsonPatch Test(string path, decimal value) => AddValue("test", path, writer => writer.WriteNumberValue(value));

    /// <summary>Adds a <c>test</c> operation with an ISO 8601 round-trip timestamp.</summary>
    public JsonPatch Test(string path, DateTimeOffset value) => AddValue("test", path, writer => WriteTimestamp(writer, value));

    /// <summary>Adds a <c>test</c> operation with a GUID in the <c>D</c> format.</summary>
    public JsonPatch Test(string path, Guid value) => AddValue("test", path, writer => writer.WriteStringValue(value));

    /// <summary>Adds a <c>test</c> operation whose value is serialized with <paramref name="typeInfo"/>.</summary>
    public JsonPatch Test<T>(string path, T value, JsonTypeInfo<T> typeInfo) => AddValue("test", path, SerializeValue(value, typeInfo));

    /// <summary>Adds a <c>test</c> operation with JSON <c>null</c>.</summary>
    public JsonPatch TestNull(string path) => AddValue("test", path, writer => writer.WriteNullValue());

    /// <summary>Serializes the document to UTF-8 JSON.</summary>
    public byte[] ToUtf8Bytes()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, JsonWriterOptions))
        {
            writer.WriteStartArray();
            foreach (var operation in _operations)
            {
                writer.WriteStartObject();
                writer.WriteString("op", operation.Op);
                if (operation.From is not null)
                {
                    writer.WriteString("from", operation.From);
                }

                writer.WriteString("path", operation.Path);
                if (operation.WriteValue is not null)
                {
                    writer.WritePropertyName("value");
                    operation.WriteValue(writer);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return stream.ToArray();
    }

    /// <summary>Serializes the document to a JSON string.</summary>
    public string ToJsonString() => Encoding.UTF8.GetString(ToUtf8Bytes());

    /// <summary>
    /// Returns true when <paramref name="pointer"/> is a valid RFC 6901 JSON Pointer:
    /// empty, or starting with <c>/</c>, with every <c>~</c> followed by <c>0</c> or <c>1</c>.
    /// </summary>
    public static bool IsValidPointer(string? pointer)
    {
        if (pointer is null || (pointer.Length > 0 && pointer[0] != '/'))
        {
            return false;
        }

        for (var i = 0; i < pointer.Length; i++)
        {
            if (pointer[i] == '~' && (i + 1 >= pointer.Length || (pointer[i + 1] != '0' && pointer[i + 1] != '1')))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidatePointer(string? pointer, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(pointer, parameterName);
        if (!IsValidPointer(pointer))
        {
            throw new ArgumentException(
                "A JSON Pointer must be empty or start with '/', and every '~' must be followed by '0' or '1'.",
                parameterName);
        }
    }

    private static void WriteTimestamp(Utf8JsonWriter writer, DateTimeOffset value) =>
        writer.WriteStringValue(value.ToString("O", CultureInfo.InvariantCulture));

    private static Action<Utf8JsonWriter> SerializeValue<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        return writer => writer.WriteRawValue(bytes, skipInputValidation: true);
    }

    private JsonPatch AddValue(string op, string path, Action<Utf8JsonWriter> writeValue)
    {
        ValidatePointer(path, nameof(path));
        _operations.Add(new Operation(op, path, null, writeValue));
        return this;
    }

    private JsonPatch AddFrom(string op, string from, string path)
    {
        ValidatePointer(from, nameof(from));
        ValidatePointer(path, nameof(path));
        _operations.Add(new Operation(op, path, from, null));
        return this;
    }

    private sealed record Operation(string Op, string Path, string? From, Action<Utf8JsonWriter>? WriteValue);
}

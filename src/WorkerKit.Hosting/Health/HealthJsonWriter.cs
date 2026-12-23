using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WorkerKit.Hosting.Health;

/// <summary>
/// Writes the HTTP health JSON with <see cref="Utf8JsonWriter"/>.
/// The output matches the previous web-defaults serializer: camelCase keys already stored on the payload,
/// default JavaScript escaping, and compact formatting.
/// </summary>
internal static class HealthJsonWriter
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.Default,
        Indented = false,
    };

    public static string Serialize(
        HealthReport report,
        string instanceName,
        string version,
        IRedactor? redactor = null,
        bool includeDetails = true)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("status", report.Status.ToString());
            writer.WriteString("instance", instanceName);
            writer.WriteString("version", version);
            if (!includeDetails)
            {
                writer.WriteEndObject();
            }
            else
            {
                writer.WritePropertyName("entries");
                writer.WriteStartObject();
                foreach (var (name, entry) in report.Entries)
                {
                    writer.WritePropertyName(name);
                    writer.WriteStartObject();
                    writer.WriteString("status", entry.Status.ToString());
                    writer.WriteString("description", Redact(redactor, entry.Description));
                    writer.WriteString("duration", entry.Duration.ToString("c", CultureInfo.InvariantCulture));
                    writer.WritePropertyName("data");
                    if (entry.Data.Count == 0)
                    {
                        writer.WriteStartObject();
                        writer.WriteEndObject();
                    }
                    else
                    {
                        WriteValue(writer, entry.Data, redactor);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string? Redact(IRedactor? redactor, string? text)
    {
        if (redactor is null || string.IsNullOrEmpty(text))
        {
            return text;
        }

        return redactor.Redact(text);
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value, IRedactor? redactor)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case string text:
                writer.WriteStringValue(Redact(redactor, text));
                return;
            case bool flag:
                writer.WriteBooleanValue(flag);
                return;
            case byte number:
                writer.WriteNumberValue(number);
                return;
            case sbyte number:
                writer.WriteNumberValue(number);
                return;
            case short number:
                writer.WriteNumberValue(number);
                return;
            case ushort number:
                writer.WriteNumberValue(number);
                return;
            case int number:
                writer.WriteNumberValue(number);
                return;
            case uint number:
                writer.WriteNumberValue(number);
                return;
            case long number:
                writer.WriteNumberValue(number);
                return;
            case ulong number:
                writer.WriteNumberValue(number);
                return;
            case float number:
                writer.WriteNumberValue(number);
                return;
            case double number:
                writer.WriteNumberValue(number);
                return;
            case decimal number:
                writer.WriteNumberValue(number);
                return;
            case DateTimeOffset instant:
                writer.WriteStringValue(instant);
                return;
            case DateTime instant:
                writer.WriteStringValue(instant);
                return;
            case DateOnly day:
                writer.WriteStringValue(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                return;
            case TimeSpan duration:
                writer.WriteStringValue(duration.ToString("c", CultureInfo.InvariantCulture));
                return;
            case Guid id:
                writer.WriteStringValue(id);
                return;
            case JsonElement element when redactor is not null:
                WriteElement(writer, element, redactor);
                return;
            case JsonElement element:
                element.WriteTo(writer);
                return;
            case IDictionary dictionary:
                WriteDictionary(writer, dictionary, redactor);
                return;
            case IReadOnlyDictionary<string, object?> readOnly:
                WriteObject(writer, readOnly, redactor);
                return;
            case IEnumerable sequence:
                writer.WriteStartArray();
                foreach (var item in sequence)
                {
                    WriteValue(writer, item, redactor);
                }

                writer.WriteEndArray();
                return;
            default:
                writer.WriteStringValue(Redact(redactor, Convert.ToString(value, CultureInfo.InvariantCulture)));
                return;
        }
    }

    private static void WriteElement(Utf8JsonWriter writer, JsonElement element, IRedactor redactor)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                writer.WriteStringValue(Redact(redactor, element.GetString()));
                return;
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    WriteElement(writer, property.Value, redactor);
                }

                writer.WriteEndObject();
                return;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteElement(writer, item, redactor);
                }

                writer.WriteEndArray();
                return;
            default:
                element.WriteTo(writer);
                return;
        }
    }

    private static void WriteObject(Utf8JsonWriter writer, IReadOnlyDictionary<string, object?> values, IRedactor? redactor)
    {
        writer.WriteStartObject();
        foreach (var (key, item) in values)
        {
            writer.WritePropertyName(key);
            WriteValue(writer, item, redactor);
        }

        writer.WriteEndObject();
    }

    private static void WriteDictionary(Utf8JsonWriter writer, IDictionary dictionary, IRedactor? redactor)
    {
        writer.WriteStartObject();
        foreach (DictionaryEntry pair in dictionary)
        {
            writer.WritePropertyName(Convert.ToString(pair.Key, CultureInfo.InvariantCulture) ?? "");
            WriteValue(writer, pair.Value, redactor);
        }

        writer.WriteEndObject();
    }
}

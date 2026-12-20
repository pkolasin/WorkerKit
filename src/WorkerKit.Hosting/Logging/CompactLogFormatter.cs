using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace WorkerKit.Hosting.Logging;

/// <summary>Writes one compact JSON log line. The line has no trailing newline.</summary>
internal static class CompactLogFormatter
{
    public static string Format(
        DateTimeOffset timestamp,
        LogLevel level,
        string category,
        string message,
        string template,
        Exception? exception,
        IReadOnlyList<KeyValuePair<string, object?>> state,
        IReadOnlyList<KeyValuePair<string, object?>> scopes,
        string application,
        string instance,
        Activity? activity)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("@t", timestamp.ToUniversalTime().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("@m", message);
            writer.WriteString("@mt", template);
            writer.WriteString("@i", EventId(template));
            if (level != LogLevel.Information && level != LogLevel.None)
            {
                writer.WriteString("@l", LevelName(level));
            }

            if (exception is not null)
            {
                writer.WriteString("@x", exception.ToString());
            }

            if (activity is { TraceId: var trace } && trace != default)
            {
                writer.WriteString("@tr", trace.ToHexString());
                writer.WriteString("@sp", activity.SpanId.ToHexString());
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            WritePairs(writer, state, seen);
            WriteProperty(writer, "SourceContext", category, seen);
            WritePairs(writer, scopes, seen);
            WriteProperty(writer, "Application", application, seen);
            WriteProperty(writer, "Instance", instance, seen);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string EventId(string template)
    {
        unchecked
        {
            uint hash = 0;
            for (var index = 0; index < template.Length; index++)
            {
                hash += template[index];
                hash += hash << 10;
                hash ^= hash >> 6;
            }

            hash += hash << 3;
            hash ^= hash >> 11;
            hash += hash << 15;
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }
    }

    public static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace => "Verbose",
        LogLevel.Debug => "Debug",
        LogLevel.Warning => "Warning",
        LogLevel.Error => "Error",
        LogLevel.Critical => "Fatal",
        _ => "Information",
    };

    private static void WritePairs(
        Utf8JsonWriter writer,
        IReadOnlyList<KeyValuePair<string, object?>> pairs,
        HashSet<string> seen)
    {
        foreach (var pair in pairs)
        {
            if (pair.Key.Length == 0 || pair.Key == "{OriginalFormat}")
            {
                continue;
            }

            WriteProperty(writer, pair.Key, pair.Value, seen);
        }
    }

    private static void WriteProperty(Utf8JsonWriter writer, string name, object? value, HashSet<string> seen)
    {
        if (name.Length > 0 && name[0] == '@')
        {
            name = "@" + name;
        }

        if (!seen.Add(name))
        {
            return;
        }

        writer.WritePropertyName(name);
        WriteValue(writer, value);
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case string text:
                writer.WriteStringValue(text);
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
            case DateTime date:
                writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateTimeOffset date:
                writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateOnly date:
                writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture));
                return;
            case TimeOnly time:
                writer.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture));
                return;
            case Guid id:
                writer.WriteStringValue(id.ToString("D"));
                return;
            case IEnumerable<KeyValuePair<string, object?>> map:
                writer.WriteStartObject();
                foreach (var pair in map)
                {
                    writer.WritePropertyName(pair.Key);
                    WriteValue(writer, pair.Value);
                }

                writer.WriteEndObject();
                return;
            case System.Collections.IDictionary dictionary:
                writer.WriteStartObject();
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                {
                    writer.WritePropertyName(entry.Key?.ToString() ?? "");
                    WriteValue(writer, entry.Value);
                }

                writer.WriteEndObject();
                return;
            case System.Collections.IEnumerable sequence:
                writer.WriteStartArray();
                foreach (var item in sequence)
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                return;
            default:
                writer.WriteStringValue(value.ToString());
                return;
        }
    }
}

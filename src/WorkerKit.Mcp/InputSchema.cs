using System.Text.Json;

namespace WorkerKit.Mcp;

internal static class InputSchema
{
    public static JsonElement Create(
        IReadOnlyList<ExposedParameter> parameters,
        bool requiresConfirm,
        bool exposesDryRun,
        CommandOption<bool>? dryRunOption)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "object");
            writer.WritePropertyName("properties");
            writer.WriteStartObject();
            var required = new List<string>();
            foreach (var exposed in parameters)
            {
                if (exposed.Parameter.IsSensitive)
                {
                    continue;
                }

                if (ReferenceEquals(exposed.Parameter, dryRunOption))
                {
                    continue;
                }

                WriteProperty(writer, exposed.PropertyName, exposed.Parameter.Description, exposed.Parameter.ValueType, exposed.Parameter.AllowedValues);
                if (exposed.Parameter.IsRequired)
                {
                    required.Add(exposed.PropertyName);
                }
            }

            if (requiresConfirm)
            {
                WriteProperty(writer, "confirm", "Must be true to run this destructive command.", typeof(bool), null);
                required.Add("confirm");
            }

            if (exposesDryRun)
            {
                var description = dryRunOption is null
                    ? "When true, the call is rejected because this command has no --dry-run option."
                    : dryRunOption.Description;
                WriteProperty(writer, "dry_run", description, typeof(bool), null);
                if (dryRunOption is { IsRequired: true })
                {
                    required.Add("dry_run");
                }
            }

            writer.WriteEndObject();
            if (required.Count > 0)
            {
                writer.WritePropertyName("required");
                writer.WriteStartArray();
                foreach (var name in required)
                {
                    writer.WriteStringValue(name);
                }

                writer.WriteEndArray();
            }

            writer.WriteBoolean("additionalProperties", false);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static void WriteProperty(
        Utf8JsonWriter writer,
        string name,
        string description,
        Type type,
        IReadOnlyList<string>? allowed)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WriteString("description", description + Hint(type));
        WriteType(writer, type, allowed);
        writer.WriteEndObject();
    }

    private static void WriteType(Utf8JsonWriter writer, Type type, IReadOnlyList<string>? allowed)
    {
        if (type.IsArray && type != typeof(string))
        {
            writer.WriteString("type", "array");
            writer.WritePropertyName("items");
            writer.WriteStartObject();
            WriteType(writer, type.GetElementType() ?? typeof(string), allowed);
            writer.WriteEndObject();
            return;
        }

        if (allowed is not null)
        {
            writer.WriteString("type", "string");
            writer.WritePropertyName("enum");
            writer.WriteStartArray();
            foreach (var name in allowed)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            return;
        }

        writer.WriteString("type", SchemaType(type));
    }

    private static string SchemaType(Type type)
    {
        if (type == typeof(bool))
        {
            return "boolean";
        }

        if (type == typeof(int) || type == typeof(long))
        {
            return "integer";
        }

        if (type == typeof(double) || type == typeof(decimal))
        {
            return "number";
        }

        return "string";
    }

    private static string Hint(Type type)
    {
        var item = type.IsArray && type != typeof(string) ? type.GetElementType() : type;
        if (item == typeof(TimeSpan))
        {
            return " Value is an invariant time span, such as 01:02:03.";
        }

        if (item == typeof(DateOnly))
        {
            return " Value is an invariant date, yyyy-MM-dd.";
        }

        if (item == typeof(DateTimeOffset))
        {
            return " Value is an invariant date and time.";
        }

        if (item == typeof(FileInfo))
        {
            return " Value is a file path.";
        }

        if (item == typeof(DirectoryInfo))
        {
            return " Value is a directory path.";
        }

        return "";
    }
}

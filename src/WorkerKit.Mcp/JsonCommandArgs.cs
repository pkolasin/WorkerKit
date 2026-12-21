using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace WorkerKit.Mcp;

/// <summary>JSON object bound onto one <see cref="CommandSpec"/>.</summary>
internal sealed class JsonCommandArgs : ICommandArgs
{
    private readonly Dictionary<CommandParameter, object?> _values = [];
    private readonly HashSet<CommandParameter> _set = [];

    public static JsonCommandArgs Bind(ToolDefinition tool, JsonElement arguments, bool? dryRun)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var args = new JsonCommandArgs();
        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            arguments = default;
        }
        else if (arguments.ValueKind != JsonValueKind.Object)
        {
            throw new CommandJsonException("Tool arguments must be a JSON object.");
        }

        var known = new Dictionary<string, ExposedParameter>(StringComparer.Ordinal);
        foreach (var exposed in tool.Parameters)
        {
            known.Add(exposed.PropertyName, exposed);
        }

        if (arguments.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in arguments.EnumerateObject())
            {
                if (property.NameEquals("confirm"))
                {
                    if (!tool.RequiresConfirm)
                    {
                        throw new CommandJsonException("Unexpected parameter 'confirm'.");
                    }

                    continue;
                }

                if (property.NameEquals("dry_run"))
                {
                    if (!tool.ExposesDryRun)
                    {
                        throw new CommandJsonException("Unexpected parameter 'dry_run'.");
                    }

                    continue;
                }

                if (!known.TryGetValue(property.Name, out var exposed))
                {
                    throw new CommandJsonException($"Unexpected parameter '{property.Name}'.");
                }

                if (exposed.Parameter.IsSensitive)
                {
                    throw new CommandJsonException(
                        $"Parameter '{property.Name}' is sensitive and is not accepted as a tool input.");
                }

                args.Set(exposed.Parameter, Convert(exposed, property.Value));
            }
        }

        if (dryRun is { } preview && tool.DryRunOption is { } option)
        {
            args.Set(option, preview);
        }

        foreach (var exposed in tool.Parameters)
        {
            if (args._set.Contains(exposed.Parameter))
            {
                continue;
            }

            if (exposed.Parameter.IsSensitive)
            {
                if (exposed.Parameter.IsRequired)
                {
                    throw new CommandJsonException(
                        $"Parameter '{exposed.PropertyName}' is sensitive and is not accepted as a tool input.");
                }

                continue;
            }

            if (exposed.Parameter.IsRequired)
            {
                throw new CommandJsonException($"Missing required parameter '{exposed.PropertyName}'.");
            }
        }

        return args;
    }

    [return: MaybeNull]
    public T Get<T>(CommandOption<T> option) => Read(option);

    [return: MaybeNull]
    public T Get<T>(CommandArgument<T> argument) => Read(argument);

    public bool IsSet<T>(CommandOption<T> option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return _set.Contains(option);
    }

    private void Set(CommandParameter parameter, object? value)
    {
        _values[parameter] = value;
        _set.Add(parameter);
    }

    [return: MaybeNull]
    private T Read<T>(CommandValue<T> parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        if (_values.TryGetValue(parameter, out var value))
        {
            if (value is object?[] pending && typeof(T).IsArray)
            {
                return parameter.CreateBoundArray(pending);
            }

            return value is null ? default : (T)value;
        }

        if (parameter.TryGetDefault(out var fallback))
        {
            return fallback;
        }

        return default;
    }

    private static object? Convert(ExposedParameter exposed, JsonElement element)
    {
        if (!TryConvert(exposed.Parameter.ValueType, element, exposed.Parameter.AllowedValues, out var value, out var error))
        {
            throw new CommandJsonException($"Invalid value for '{exposed.PropertyName}': {error}");
        }

        return value;
    }

    private static bool TryConvert(
        Type type,
        JsonElement element,
        IReadOnlyList<string>? allowed,
        out object? value,
        out string error)
    {
        if (type.IsArray && type != typeof(string))
        {
            return TryArray(type, element, allowed, out value, out error);
        }

        if (allowed is not null)
        {
            return TryEnum(type, element, allowed, out value, out error);
        }

        if (type == typeof(string))
        {
            return One(element, JsonValueKind.String, "a string", out value, out error, static element => element.GetString());
        }

        if (type == typeof(bool))
        {
            return TryBool(element, out value, out error);
        }

        if (type == typeof(int))
        {
            return TryInt(element, out value, out error);
        }

        if (type == typeof(long))
        {
            return TryLong(element, out value, out error);
        }

        if (type == typeof(double))
        {
            return TryDouble(element, out value, out error);
        }

        if (type == typeof(decimal))
        {
            return TryDecimal(element, out value, out error);
        }

        if (type == typeof(TimeSpan))
        {
            return TryText(
                element,
                "a time span",
                static (string text, out TimeSpan parsed) => TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out parsed),
                static text => $"'{text}' is not a time span.",
                out value,
                out error);
        }

        if (type == typeof(DateOnly))
        {
            return TryText(
                element,
                "a date",
                static (string text, out DateOnly parsed) => DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed),
                static text => $"'{text}' is not a date.",
                out value,
                out error);
        }

        if (type == typeof(DateTimeOffset))
        {
            return TryText(
                element,
                "a date and time",
                static (string text, out DateTimeOffset parsed) =>
                    DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed),
                static text => $"'{text}' is not a date and time.",
                out value,
                out error);
        }

        if (type == typeof(FileInfo))
        {
            return TryPath(element, "a file path", static text => new FileInfo(text), out value, out error);
        }

        if (type == typeof(DirectoryInfo))
        {
            return TryPath(element, "a directory path", static text => new DirectoryInfo(text), out value, out error);
        }

        value = null;
        error = $"type {type.Name} is not supported.";
        return false;
    }

    private static bool TryArray(Type type, JsonElement element, IReadOnlyList<string>? allowed, out object? value, out string error)
    {
        var itemType = type.GetElementType() ?? typeof(object);
        if (element.ValueKind != JsonValueKind.Array)
        {
            value = null;
            error = "expected a JSON array.";
            return false;
        }

        var convertedItems = new List<object?>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            if (!TryConvert(itemType, item, allowed, out var converted, out error))
            {
                value = null;
                return false;
            }

            convertedItems.Add(converted);
        }

        value = convertedItems.ToArray();
        error = "";
        return true;
    }

    private static bool TryEnum(Type type, JsonElement element, IReadOnlyList<string> allowed, out object? value, out string error)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            value = null;
            error = "expected a string.";
            return false;
        }

        var text = element.GetString() ?? "";
        var match = allowed.FirstOrDefault(name => string.Equals(name, text, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            value = null;
            error = $"'{text}' is not an allowed value.";
            return false;
        }

        var parsed = Enum.Parse(type, match, ignoreCase: false);
        if (!Enum.IsDefined(type, parsed))
        {
            value = null;
            error = $"'{text}' is not an allowed value.";
            return false;
        }

        value = parsed;
        error = "";
        return true;
    }

    private static bool TryBool(JsonElement element, out object? value, out string error)
    {
        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = element.GetBoolean();
            error = "";
            return true;
        }

        if (element.ValueKind == JsonValueKind.String
            && bool.TryParse(element.GetString(), out var parsed))
        {
            value = parsed;
            error = "";
            return true;
        }

        value = null;
        error = "expected true or false.";
        return false;
    }

    private static bool TryInt(JsonElement element, out object? value, out string error)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number))
        {
            value = number;
            error = "";
            return true;
        }

        return TryText(element, "an integer", static (string text, out int parsed) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed),
            static text => $"'{text}' is not an integer.",
            out value,
            out error);
    }

    private static bool TryLong(JsonElement element, out object? value, out string error)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var number))
        {
            value = number;
            error = "";
            return true;
        }

        return TryText(element, "an integer", static (string text, out long parsed) =>
            long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed),
            static text => $"'{text}' is not an integer.",
            out value,
            out error);
    }

    private static bool TryDouble(JsonElement element, out object? value, out string error)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var number))
        {
            value = number;
            error = "";
            return true;
        }

        return TryText(element, "a number", static (string text, out double parsed) =>
            double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out parsed),
            static text => $"'{text}' is not a number.",
            out value,
            out error);
    }

    private static bool TryDecimal(JsonElement element, out object? value, out string error)
    {
        if (element.ValueKind == JsonValueKind.Number
            && decimal.TryParse(element.GetRawText(), NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            value = number;
            error = "";
            return true;
        }

        return TryText(element, "a decimal number", static (string text, out decimal parsed) =>
            decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed),
            static text => $"'{text}' is not a decimal number.",
            out value,
            out error);
    }

    private static bool TryPath<T>(JsonElement element, string expected, Func<string, T> create, out object? value, out string error)
    {
        if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
        {
            value = null;
            error = $"expected {expected}.";
            return false;
        }

        value = create(element.GetString()!);
        error = "";
        return true;
    }

    private static bool TryText<T>(
        JsonElement element,
        string expected,
        TryParse<T> parse,
        Func<string, string> invalid,
        out object? value,
        out string error)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            value = null;
            error = $"expected {expected}.";
            return false;
        }

        var text = element.GetString() ?? "";
        if (!parse(text, out var parsed))
        {
            value = null;
            error = invalid(text);
            return false;
        }

        value = parsed;
        error = "";
        return true;
    }

    private static bool One(JsonElement element, JsonValueKind kind, string expected, out object? value, out string error, Func<JsonElement, object?> read)
    {
        if (element.ValueKind == JsonValueKind.Null && kind == JsonValueKind.String)
        {
            value = null;
            error = "";
            return true;
        }

        if (element.ValueKind != kind)
        {
            value = null;
            error = $"expected {expected}.";
            return false;
        }

        value = read(element);
        error = "";
        return true;
    }

    private delegate bool TryParse<T>(string text, out T value);
}

internal sealed class CommandJsonException : Exception
{
    public CommandJsonException(string message)
        : base(message)
    {
    }
}

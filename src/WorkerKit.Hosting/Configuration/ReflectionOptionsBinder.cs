using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

namespace WorkerKit.Hosting.Configuration;

/// <summary>
/// Binds an arbitrary options instance from configuration.
/// Used only by <c>AddValidatedOptions</c>, which is already marked as requiring unreferenced code.
/// </summary>
internal static class ReflectionOptionsBinder
{
    [RequiresUnreferencedCode("Binds configuration by reflecting over the options type.")]
    [RequiresDynamicCode("Binds configuration by reflecting over the options type.")]
    public static void Bind(IConfiguration section, object options)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(options);
        BindObject(section, options);
    }

    [RequiresUnreferencedCode("Binds configuration by reflecting over the options type.")]
    [RequiresDynamicCode("Binds configuration by reflecting over the options type.")]
    private static void BindObject(IConfiguration section, object target)
    {
        foreach (var property in target.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (property.GetIndexParameters().Length > 0 || property.SetMethod is null || !property.SetMethod.IsPublic)
            {
                continue;
            }

            var child = section.GetSection(property.Name);
            if (!child.Exists() && child.GetChildren().Any() is false && section[property.Name] is null)
            {
                continue;
            }

            var value = ReadValue(child, property.PropertyType, property.GetValue(target));
            if (value is not null || !property.PropertyType.IsValueType || Nullable.GetUnderlyingType(property.PropertyType) is not null)
            {
                property.SetValue(target, value);
            }
        }
    }

    [RequiresUnreferencedCode("Binds configuration by reflecting over the options type.")]
    [RequiresDynamicCode("Binds configuration by reflecting over the options type.")]
    private static object? ReadValue(IConfigurationSection section, Type type, object? current)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (section.Value is { } text && IsSimple(underlying))
        {
            return ConvertSimple(text, underlying, section.Path);
        }

        if (underlying.IsArray)
        {
            return ReadArray(section, underlying.GetElementType()!);
        }

        if (typeof(IList).IsAssignableFrom(underlying) && underlying.IsGenericType)
        {
            return ReadList(section, underlying);
        }

        if (underlying.IsClass && underlying != typeof(string))
        {
            var instance = current ?? Activator.CreateInstance(underlying)
                ?? throw new InvalidOperationException($"Cannot create configuration type '{underlying}'.");
            BindObject(section, instance);
            return instance;
        }

        if (section.Value is { } fallback)
        {
            return ConvertSimple(fallback, underlying, section.Path);
        }

        return current;
    }

    [RequiresUnreferencedCode("Binds configuration by reflecting over the options type.")]
    [RequiresDynamicCode("Binds configuration by reflecting over the options type.")]
    private static Array ReadArray(IConfigurationSection section, Type elementType)
    {
        var values = section.GetChildren().Select(child => ReadValue(child, elementType, null)).ToArray();
        var array = Array.CreateInstance(elementType, values.Length);
        for (var index = 0; index < values.Length; index++)
        {
            array.SetValue(values[index], index);
        }

        return array;
    }

    [RequiresUnreferencedCode("Binds configuration by reflecting over the options type.")]
    [RequiresDynamicCode("Binds configuration by reflecting over the options type.")]
    private static object ReadList(IConfigurationSection section, Type listType)
    {
        var elementType = listType.GetGenericArguments()[0];
        var list = (IList)(Activator.CreateInstance(listType)
            ?? throw new InvalidOperationException($"Cannot create configuration type '{listType}'."));
        foreach (var child in section.GetChildren())
        {
            list.Add(ReadValue(child, elementType, null));
        }

        return list;
    }

    private static bool IsSimple(Type type) =>
        type.IsPrimitive
        || type.IsEnum
        || type == typeof(string)
        || type == typeof(decimal)
        || type == typeof(TimeSpan)
        || type == typeof(DateTime)
        || type == typeof(DateTimeOffset)
        || type == typeof(DateOnly)
        || type == typeof(TimeOnly)
        || type == typeof(Guid)
        || type == typeof(Uri);

    private static object ConvertSimple(string text, Type type, string path)
    {
        try
        {
            if (type == typeof(string))
            {
                return text;
            }

            if (type.IsEnum)
            {
                return Enum.Parse(type, text, ignoreCase: true);
            }

            if (type == typeof(bool))
            {
                return bool.Parse(text);
            }

            if (type == typeof(TimeSpan))
            {
                return TimeSpan.Parse(text, CultureInfo.InvariantCulture);
            }

            if (type == typeof(DateOnly))
            {
                return DateOnly.Parse(text, CultureInfo.InvariantCulture);
            }

            if (type == typeof(TimeOnly))
            {
                return TimeOnly.Parse(text, CultureInfo.InvariantCulture);
            }

            if (type == typeof(Guid))
            {
                return Guid.Parse(text);
            }

            if (type == typeof(Uri))
            {
                return new Uri(text, UriKind.RelativeOrAbsolute);
            }

            if (type == typeof(DateTime))
            {
                return DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            }

            if (type == typeof(DateTimeOffset))
            {
                return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            }

            return Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            throw new InvalidOperationException($"Failed to bind configuration value '{path}' to '{type}'.", exception);
        }
    }
}

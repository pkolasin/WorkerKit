namespace WorkerKit.Abstractions.Commands;

/// <summary>Creates typed arrays for command values without <see cref="Array.CreateInstance(Type, int)"/>.</summary>
internal static class BoundArrays
{
    public static T Create<T>(IReadOnlyList<object?> items)
    {
        if (typeof(T) == typeof(string[]))
        {
            return (T)(object)Copy<string>(items);
        }

        if (typeof(T) == typeof(bool[]))
        {
            return (T)(object)Copy<bool>(items);
        }

        if (typeof(T) == typeof(int[]))
        {
            return (T)(object)Copy<int>(items);
        }

        if (typeof(T) == typeof(long[]))
        {
            return (T)(object)Copy<long>(items);
        }

        if (typeof(T) == typeof(double[]))
        {
            return (T)(object)Copy<double>(items);
        }

        if (typeof(T) == typeof(decimal[]))
        {
            return (T)(object)Copy<decimal>(items);
        }

        if (typeof(T) == typeof(TimeSpan[]))
        {
            return (T)(object)Copy<TimeSpan>(items);
        }

        if (typeof(T) == typeof(DateOnly[]))
        {
            return (T)(object)Copy<DateOnly>(items);
        }

        if (typeof(T) == typeof(DateTimeOffset[]))
        {
            return (T)(object)Copy<DateTimeOffset>(items);
        }

        if (typeof(T) == typeof(FileInfo[]))
        {
            return (T)(object)Copy<FileInfo>(items);
        }

        if (typeof(T) == typeof(DirectoryInfo[]))
        {
            return (T)(object)Copy<DirectoryInfo>(items);
        }

        throw new InvalidOperationException($"Type {typeof(T).Name} is not a supported command array.");
    }

    public static TEnum[] CopyEnum<TEnum>(IReadOnlyList<object?> items)
        where TEnum : struct
    {
        var array = new TEnum[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            array[index] = (TEnum)items[index]!;
        }

        return array;
    }

    private static TElement[] Copy<TElement>(IReadOnlyList<object?> items)
    {
        var array = new TElement[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            array[index] = (TElement)items[index]!;
        }

        return array;
    }
}

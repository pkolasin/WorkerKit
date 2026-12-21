namespace WorkerKit.Sql;

/// <summary>Name and CLR type of one column in a temporary staging table.</summary>
public sealed class BulkColumnDefinition
{
    /// <summary>Stores <paramref name="name"/> and the underlying type of <paramref name="clrType"/>.</summary>
    /// <param name="name">Column name.</param>
    /// <param name="clrType">CLR type. <see cref="Nullable{T}"/> is stored as <c>T</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="clrType"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public BulkColumnDefinition(string name, Type clrType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(clrType);
        Name = name;
        ClrType = Nullable.GetUnderlyingType(clrType) ?? clrType;
    }

    /// <summary>Column name.</summary>
    public string Name { get; }

    /// <summary>CLR type used to choose the provider type. Nullable value types are unwrapped.</summary>
    public Type ClrType { get; }

    /// <summary>Optional provider SQL type, for example <c>char(64)</c> or <c>timestamptz</c>.</summary>
    public string? SqlType { get; init; }

    /// <summary>Optional length used when <see cref="SqlType"/> is a type name without a length.</summary>
    public int? Length { get; init; }

    /// <summary>When false, the staging column is <c>NOT NULL</c>. The initializer is true.</summary>
    public bool IsNullable { get; init; } = true;

    /// <summary>When true, the column is part of the staging table primary key.</summary>
    public bool IsStagePrimaryKey { get; init; }
}

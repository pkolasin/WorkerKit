using System.Diagnostics.CodeAnalysis;

namespace WorkerKit.Sql;

/// <summary>Maps one property of <typeparamref name="T"/> onto a staging column.</summary>
/// <typeparam name="T">Row type.</typeparam>
public sealed class BulkColumn<T>
{
    // The compiler does not copy trimming annotations from an auto-property to its backing field.
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    private readonly Type _clrType;

    /// <summary>Stores the column name, the CLR type, and the value selector.</summary>
    /// <param name="name">Column name.</param>
    /// <param name="clrType">CLR type of the value. <see cref="Nullable{T}"/> is stored as <c>T</c>.</param>
    /// <param name="value">Reads the column value from one row. Null is written as a database null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="clrType"/>, or <paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public BulkColumn(string name, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] Type clrType, Func<T, object?> value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(clrType);
        ArgumentNullException.ThrowIfNull(value);
        Name = name;
        _clrType = Nullable.GetUnderlyingType(clrType) ?? clrType;
        Value = value;
    }

    /// <summary>Column name.</summary>
    public string Name { get; }

    /// <summary>CLR type used to choose the provider type.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    public Type ClrType => _clrType;

    /// <summary>Reads the column value from one row.</summary>
    public Func<T, object?> Value { get; }

    /// <summary>Optional provider SQL type, for example <c>char(64)</c> or <c>timestamptz</c>.</summary>
    public string? SqlType { get; init; }

    /// <summary>Optional length used when <see cref="SqlType"/> is a type name without a length.</summary>
    public int? Length { get; init; }

    /// <summary>When false, the staging column is <c>NOT NULL</c>. The initializer is true.</summary>
    public bool IsNullable { get; init; } = true;

    /// <summary>When true, the column is part of the staging table primary key.</summary>
    public bool IsStagePrimaryKey { get; init; }

    /// <summary>Definition used to create the temporary table.</summary>
    public BulkColumnDefinition Definition => new(Name, ClrType)
    {
        SqlType = SqlType,
        Length = Length,
        IsNullable = IsNullable,
        IsStagePrimaryKey = IsStagePrimaryKey,
    };

    /// <summary>Builds a column from a typed selector.</summary>
    /// <typeparam name="TValue">CLR type of the column.</typeparam>
    /// <param name="name">Column name.</param>
    /// <param name="value">Reads the column value from one row.</param>
    /// <returns>The column map.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public static BulkColumn<T> For<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(string name, Func<T, TValue> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new BulkColumn<T>(name, typeof(TValue), row => value(row));
    }
}

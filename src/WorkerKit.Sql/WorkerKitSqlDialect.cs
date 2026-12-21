using System.Buffers.Binary;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace WorkerKit.Sql;

/// <summary>
/// Shared dialect for SQL Server, PostgreSQL, and SQLite.
/// Provider packages subclass this type and override the members that differ.
/// The provider is fixed for the instance. Provider packages register the dialect; core services select it when <see cref="IWorkerKitSqlDialect"/> is first resolved.
/// </summary>
public abstract partial class WorkerKitSqlDialect : IWorkerKitSqlDialect
{
    private readonly WorkerKitSqlProvider _provider;

    /// <summary>Stores <paramref name="provider"/>.</summary>
    /// <param name="provider">Provider this instance renders.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="provider"/> is not a defined <see cref="WorkerKitSqlProvider"/> value.</exception>
    protected WorkerKitSqlDialect(WorkerKitSqlProvider provider)
    {
        if (!Enum.IsDefined(provider))
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        _provider = provider;
    }

    /// <summary>Provider passed to the constructor.</summary>
    public WorkerKitSqlProvider Provider => _provider;

    /// <summary>Provider boolean type.</summary>
    public abstract string BooleanTypeName { get; }

    /// <summary>True when insert-if-missing retries a unique violation.</summary>
    public abstract bool RequiresDuplicateKeyRetry { get; }

    /// <summary>SQL expression for the current UTC time.</summary>
    public abstract string UtcNowExpression { get; }

    /// <summary>Opening quote for an identifier.</summary>
    protected abstract char IdentifierOpen { get; }

    /// <summary>Closing quote for an identifier.</summary>
    protected abstract char IdentifierClose { get; }

    /// <summary>True when a temporary table name starts with <c>#</c>.</summary>
    protected virtual bool TemporaryNameHasHashPrefix => false;

    /// <summary>Keyword between <c>CREATE</c> and <c>TABLE</c> for a temporary table. PostgreSQL and SQLite use <c>TEMP </c>.</summary>
    protected virtual string TemporaryTableKeyword => "TEMP ";

    /// <summary>Lock hint appended to the destination table in insert-missing SQL.</summary>
    protected virtual string InsertMissingLockHint => "";

    /// <inheritdoc />
    public string QuoteIdentifier(string identifier) => SqlText.Quote(identifier, IdentifierOpen, IdentifierClose);

    /// <inheritdoc />
    public string QuoteAlias(string alias) => QuoteIdentifier(alias);

    /// <inheritdoc />
    public string BooleanPredicate(string column, string parameterName) =>
        $"{QuoteIdentifier(column)} = {SqlText.Parameter(parameterName)}";

    /// <inheritdoc />
    public abstract string ListPredicate(string column, string parameterName);

    /// <inheritdoc />
    public abstract string ListPredicateExpression(string expression, string parameterName);

    /// <inheritdoc />
    public virtual string NotInPredicate(string column, string parameterName) =>
        NotInPredicateExpression(QuoteIdentifier(column), parameterName);

    /// <inheritdoc />
    public abstract string NotInPredicateExpression(string expression, string parameterName);

    /// <inheritdoc />
    public abstract string CountExpression(string alias = "Count");

    /// <inheritdoc />
    public WorkerKitSqlErrorKind Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return ClassifyWalk(exception, 0);
    }

    /// <inheritdoc />
    public int? GetErrorCode(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return GetErrorCodeWalk(exception, 0);
    }

    /// <inheritdoc />
    public string? GetErrorCodeText(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return GetErrorCodeTextWalk(exception, 0);
    }

    /// <inheritdoc />
    public bool IsTransient(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (Classify(exception) is WorkerKitSqlErrorKind.Deadlock
            or WorkerKitSqlErrorKind.LockTimeout
            or WorkerKitSqlErrorKind.Timeout
            or WorkerKitSqlErrorKind.SerializationFailure
            or WorkerKitSqlErrorKind.Connection)
        {
            return true;
        }

        return IsTransientWalk(exception, 0);
    }

    /// <inheritdoc />
    public bool IsUniqueViolation(Exception exception) => Classify(exception) == WorkerKitSqlErrorKind.UniqueViolation;

    /// <inheritdoc />
    public bool IsDeadlock(Exception exception) => Classify(exception) == WorkerKitSqlErrorKind.Deadlock;

    /// <summary>Stable <c>pg_advisory_xact_lock</c> key for <paramref name="schemaName"/>.</summary>
    /// <param name="schemaName">Logical schema name.</param>
    /// <returns>The two key arguments.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="schemaName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="schemaName"/> is empty or longer than 200 characters.</exception>
    public static (int Key1, int Key2) AdvisoryLockKey(string schemaName)
    {
        var normalized = SqlText.NormalizeSchemaName(schemaName);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("WorkerKit.Schema:" + normalized));
        return (
            BinaryPrimitives.ReadInt32LittleEndian(bytes),
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
    }

    /// <inheritdoc />
    public abstract DbConnection CreateConnection(string connectionString);

    /// <inheritdoc />
    public virtual Task PrepareConnectionAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public virtual async Task<DbTransaction> BeginWriteTransactionAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public virtual DbTransaction? BindTransaction(DbTransaction? transaction) => transaction;

    /// <inheritdoc />
    public virtual string CreateTemporaryTableName()
    {
        var token = Guid.NewGuid().ToString("N")[..16];
        return TemporaryNameHasHashPrefix ? "#wk" + token : "wk" + token;
    }

    /// <summary>Maps a CLR type onto a temporary-table column type.</summary>
    /// <param name="clrType">CLR type of the column.</param>
    /// <returns>The provider type name.</returns>
    protected abstract string FormatTemporaryColumnType(Type clrType);

    /// <summary>Maps a staging column onto a provider type, honoring <see cref="BulkColumnDefinition.SqlType"/> and <see cref="BulkColumnDefinition.Length"/>.</summary>
    /// <param name="column">Column definition.</param>
    /// <returns>The provider type name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="column"/> is null.</exception>
    /// <exception cref="ArgumentException"><see cref="BulkColumnDefinition.SqlType"/> contains a statement separator, or it names a variable-length type without a length.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="BulkColumnDefinition.Length"/> is zero or negative.</exception>
    protected string FormatTemporaryColumn(BulkColumnDefinition column)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (!string.IsNullOrWhiteSpace(column.SqlType))
        {
            var sqlType = column.SqlType.Trim();
            if (sqlType.IndexOfAny([';', '-', '/', '*']) >= 0)
            {
                throw new ArgumentException("SqlType must not contain statement separators.", nameof(column));
            }

            if (sqlType.IndexOf('(') < 0)
            {
                if (column.Length is int length)
                {
                    if (length <= 0)
                    {
                        throw new ArgumentOutOfRangeException(nameof(column), "Length must be greater than zero.");
                    }

                    return sqlType + "(" + length + ")";
                }

                EnsureBareSqlTypeHasLength(sqlType);
            }

            return sqlType;
        }

        return FormatTemporaryColumnType(column.ClrType);
    }

    /// <summary>Casts an id expression to <see cref="long"/> and aliases it.</summary>
    /// <param name="quotedColumn">Quoted column or <c>inserted.column</c> expression.</param>
    /// <param name="quotedAlias">Quoted alias.</param>
    /// <returns>The cast expression.</returns>
    protected abstract string CastId(string quotedColumn, string quotedAlias);

    /// <summary>Classifies one exception for this provider. Inner exceptions are walked by <see cref="Classify"/>.</summary>
    /// <param name="exception">Exception to classify.</param>
    /// <returns>The kind, or <see cref="WorkerKitSqlErrorKind.None"/>.</returns>
    protected abstract WorkerKitSqlErrorKind ClassifyProviderException(Exception exception);

    /// <summary>Reads the provider error code from one exception.</summary>
    /// <param name="exception">Exception to inspect.</param>
    /// <returns>The code, or null.</returns>
    protected abstract int? GetProviderErrorCode(Exception exception);

    /// <summary>Reads the provider error code as text from one exception.</summary>
    /// <param name="exception">Exception to inspect.</param>
    /// <returns>The code text, or null. The default implementation formats <see cref="GetProviderErrorCode"/> with <see cref="CultureInfo.InvariantCulture"/>.</returns>
    protected virtual string? GetProviderErrorCodeText(Exception exception)
    {
        var code = GetProviderErrorCode(exception);
        return code is int value ? value.ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Quotes a temporary table name.</summary>
    /// <param name="name">Temporary table name.</param>
    /// <returns>The quoted name.</returns>
    protected string QuoteTemporary(string name) =>
        SqlText.QuoteTemporary(name, IdentifierOpen, IdentifierClose, TemporaryNameHasHashPrefix);

    /// <summary>Formats a parameter name with a leading <c>@</c>.</summary>
    /// <param name="name">Parameter name, with or without a leading <c>@</c>.</param>
    /// <returns>The parameter token.</returns>
    protected static string ParameterName(string name) => SqlText.Parameter(name);

    /// <summary>Trims and validates a logical schema name.</summary>
    /// <param name="schemaName">Logical schema name.</param>
    /// <returns>The trimmed name.</returns>
    protected static string NormalizeSchemaName(string schemaName) => SqlText.NormalizeSchemaName(schemaName);

    private WorkerKitSqlErrorKind ClassifyWalk(Exception exception, int depth)
    {
        if (depth > 16)
        {
            return WorkerKitSqlErrorKind.None;
        }

        if (exception is TimeoutException)
        {
            return WorkerKitSqlErrorKind.Timeout;
        }

        var kind = ClassifyProviderException(exception);
        if (kind != WorkerKitSqlErrorKind.None)
        {
            return kind;
        }

        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                kind = ClassifyWalk(inner, depth + 1);
                if (kind != WorkerKitSqlErrorKind.None)
                {
                    return kind;
                }
            }
        }

        return exception.InnerException is null
            ? WorkerKitSqlErrorKind.None
            : ClassifyWalk(exception.InnerException, depth + 1);
    }

    private int? GetErrorCodeWalk(Exception exception, int depth)
    {
        if (depth > 16)
        {
            return null;
        }

        var code = GetProviderErrorCode(exception);
        if (code is not null)
        {
            return code;
        }

        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                code = GetErrorCodeWalk(inner, depth + 1);
                if (code is not null)
                {
                    return code;
                }
            }
        }

        return exception.InnerException is null ? null : GetErrorCodeWalk(exception.InnerException, depth + 1);
    }

    private string? GetErrorCodeTextWalk(Exception exception, int depth)
    {
        if (depth > 16)
        {
            return null;
        }

        var code = GetProviderErrorCodeText(exception);
        if (code is not null)
        {
            return code;
        }

        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                code = GetErrorCodeTextWalk(inner, depth + 1);
                if (code is not null)
                {
                    return code;
                }
            }
        }

        return exception.InnerException is null ? null : GetErrorCodeTextWalk(exception.InnerException, depth + 1);
    }

    private void EnsureBareSqlTypeHasLength(string sqlType)
    {
        var name = sqlType.Trim();
        if (!RequiresBareSqlTypeLength(name))
        {
            return;
        }

        throw new ArgumentException(
            $"SqlType '{sqlType}' requires a length. Pass Length, include a length or max in SqlType (such as nvarchar(max)), or omit SqlType to use the default column type.",
            "column");
    }

    private bool RequiresBareSqlTypeLength(string sqlType)
    {
        if (sqlType.Equals("nvarchar", StringComparison.OrdinalIgnoreCase)
            || sqlType.Equals("nchar", StringComparison.OrdinalIgnoreCase)
            || sqlType.Equals("varbinary", StringComparison.OrdinalIgnoreCase)
            || sqlType.Equals("binary", StringComparison.OrdinalIgnoreCase)
            || sqlType.Equals("char", StringComparison.OrdinalIgnoreCase)
            || sqlType.Equals("character", StringComparison.OrdinalIgnoreCase)
            || sqlType.Equals("bpchar", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Provider == WorkerKitSqlProvider.SqlServer
            && sqlType.Equals("varchar", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTransientWalk(Exception exception, int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        if (exception is DbException { IsTransient: true })
        {
            return true;
        }

        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                if (IsTransientWalk(inner, depth + 1))
                {
                    return true;
                }
            }
        }

        return exception.InnerException is not null && IsTransientWalk(exception.InnerException, depth + 1);
    }
}

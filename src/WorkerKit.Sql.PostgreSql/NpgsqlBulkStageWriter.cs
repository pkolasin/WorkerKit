using Npgsql;
using NpgsqlTypes;

namespace WorkerKit.Sql.PostgreSql;

/// <summary>Stages rows with PostgreSQL binary <c>COPY</c>.</summary>
public sealed class NpgsqlBulkStageWriter : IWorkerKitBulkStageWriter
{
    /// <inheritdoc />
    public Task WriteAsync<T>(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken) =>
        WriteAsync(dialect, connection, transaction, temporaryTable, columns, rows, options: null, cancellationToken);

    /// <inheritdoc />
    public async Task WriteAsync<T>(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkCopyOptions? options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryTable);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (connection is not NpgsqlConnection npgsql)
        {
            throw new InvalidOperationException("NpgsqlBulkStageWriter requires an open NpgsqlConnection.");
        }

        var table = dialect.QuoteIdentifier(temporaryTable);
        var names = string.Join(", ", columns.Select(column => dialect.QuoteIdentifier(column.Name)));
        var columnTypes = new NpgsqlDbType?[columns.Count];
        for (var index = 0; index < columns.Count; index++)
        {
            if (NpgsqlCopyMapping.TryMapSqlType(columns[index].SqlType, out var mapped))
            {
                columnTypes[index] = mapped;
            }
        }

        await using var writer = await npgsql.BeginBinaryImportAsync(
            $"COPY {table} ({names}) FROM STDIN (FORMAT BINARY)",
            cancellationToken).ConfigureAwait(false);
        if (options is { CommandTimeoutSeconds: > 0 })
        {
            writer.Timeout = TimeSpan.FromSeconds(options.CommandTimeoutSeconds);
        }

        foreach (var row in rows)
        {
            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            for (var index = 0; index < columns.Count; index++)
            {
                await WriteValueAsync(writer, columns[index].Value(row), columnTypes[index], cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteValueAsync(
        NpgsqlBinaryImporter writer,
        object? value,
        NpgsqlDbType? sqlType,
        CancellationToken cancellationToken)
    {
        if (value is null)
        {
            await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var dbType = sqlType ?? NpgsqlCopyMapping.MapClrType(value.GetType());
        var converted = NpgsqlCopyMapping.ConvertValue(value, dbType);
        await WriteConvertedAsync(writer, converted, dbType, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteConvertedAsync(
        NpgsqlBinaryImporter writer,
        object value,
        NpgsqlDbType dbType,
        CancellationToken cancellationToken)
    {
        switch (value)
        {
            case string text:
                await writer.WriteAsync(text, TextLikeOr(dbType, NpgsqlDbType.Text), cancellationToken).ConfigureAwait(false);
                break;
            case int number:
                await writer.WriteAsync(number, IntegerLikeOr(dbType, NpgsqlDbType.Integer), cancellationToken).ConfigureAwait(false);
                break;
            case long number:
                await writer.WriteAsync(number, IntegerLikeOr(dbType, NpgsqlDbType.Bigint), cancellationToken).ConfigureAwait(false);
                break;
            case short number:
                await writer.WriteAsync(number, IntegerLikeOr(dbType, NpgsqlDbType.Smallint), cancellationToken).ConfigureAwait(false);
                break;
            case bool flag:
                await writer.WriteAsync(flag, dbType == NpgsqlDbType.Boolean ? dbType : NpgsqlDbType.Boolean, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case DateTime instant:
                await writer.WriteAsync(instant, TimestampLikeOr(dbType), cancellationToken).ConfigureAwait(false);
                break;
            case DateTimeOffset instant:
                await writer.WriteAsync(instant, dbType == NpgsqlDbType.TimestampTz ? dbType : NpgsqlDbType.TimestampTz, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case DateOnly date:
                await writer.WriteAsync(date, dbType == NpgsqlDbType.Date ? dbType : NpgsqlDbType.Date, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case Guid id:
                await writer.WriteAsync(id, dbType == NpgsqlDbType.Uuid ? dbType : NpgsqlDbType.Uuid, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case decimal number:
                await writer.WriteAsync(number, dbType == NpgsqlDbType.Numeric ? dbType : NpgsqlDbType.Numeric, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case double number:
                await writer.WriteAsync(number, dbType == NpgsqlDbType.Double ? dbType : NpgsqlDbType.Double, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case float number:
                await writer.WriteAsync(number, dbType == NpgsqlDbType.Real ? dbType : NpgsqlDbType.Real, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case byte[] bytes:
                await writer.WriteAsync(bytes, dbType == NpgsqlDbType.Bytea ? dbType : NpgsqlDbType.Bytea, cancellationToken)
                    .ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"Cannot copy a value of type '{value.GetType().FullName}'.");
        }
    }

    private static NpgsqlDbType TextLikeOr(NpgsqlDbType dbType, NpgsqlDbType fallback) =>
        dbType is NpgsqlDbType.Text
            or NpgsqlDbType.Varchar
            or NpgsqlDbType.Char
            or NpgsqlDbType.Jsonb
            or NpgsqlDbType.Json
            or NpgsqlDbType.Xml
            or NpgsqlDbType.Citext
            ? dbType
            : fallback;

    private static NpgsqlDbType IntegerLikeOr(NpgsqlDbType dbType, NpgsqlDbType fallback) =>
        dbType is NpgsqlDbType.Smallint or NpgsqlDbType.Integer or NpgsqlDbType.Bigint ? dbType : fallback;

    private static NpgsqlDbType TimestampLikeOr(NpgsqlDbType dbType) =>
        dbType is NpgsqlDbType.Timestamp or NpgsqlDbType.TimestampTz ? dbType : NpgsqlDbType.Timestamp;
}

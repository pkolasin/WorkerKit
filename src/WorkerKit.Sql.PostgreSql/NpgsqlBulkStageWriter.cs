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
        _ = options;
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
        await using var writer = await npgsql.BeginBinaryImportAsync(
            $"COPY {table} ({names}) FROM STDIN (FORMAT BINARY)",
            cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            foreach (var column in columns)
            {
                await WriteValueAsync(writer, column.Value(row), cancellationToken).ConfigureAwait(false);
            }
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteValueAsync(
        NpgsqlBinaryImporter writer,
        object? value,
        CancellationToken cancellationToken)
    {
        if (value is null)
        {
            await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (value)
        {
            case string text:
                await writer.WriteAsync(text, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                break;
            case int number:
                await writer.WriteAsync(number, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                break;
            case long number:
                await writer.WriteAsync(number, NpgsqlDbType.Bigint, cancellationToken).ConfigureAwait(false);
                break;
            case short number:
                await writer.WriteAsync(number, NpgsqlDbType.Smallint, cancellationToken).ConfigureAwait(false);
                break;
            case byte number:
                await writer.WriteAsync((short)number, NpgsqlDbType.Smallint, cancellationToken).ConfigureAwait(false);
                break;
            case bool flag:
                await writer.WriteAsync(flag, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
                break;
            case DateTime instant:
                await writer.WriteAsync(instant, NpgsqlDbType.Timestamp, cancellationToken).ConfigureAwait(false);
                break;
            case DateTimeOffset instant:
                await writer.WriteAsync(instant, NpgsqlDbType.TimestampTz, cancellationToken).ConfigureAwait(false);
                break;
            case DateOnly date:
                await writer.WriteAsync(date, NpgsqlDbType.Date, cancellationToken).ConfigureAwait(false);
                break;
            case Guid id:
                await writer.WriteAsync(id, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                break;
            case decimal number:
                await writer.WriteAsync(number, NpgsqlDbType.Numeric, cancellationToken).ConfigureAwait(false);
                break;
            case double number:
                await writer.WriteAsync(number, NpgsqlDbType.Double, cancellationToken).ConfigureAwait(false);
                break;
            case float number:
                await writer.WriteAsync(number, NpgsqlDbType.Real, cancellationToken).ConfigureAwait(false);
                break;
            case byte[] bytes:
                await writer.WriteAsync(bytes, NpgsqlDbType.Bytea, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"Cannot copy a value of type '{value.GetType().FullName}'.");
        }
    }
}

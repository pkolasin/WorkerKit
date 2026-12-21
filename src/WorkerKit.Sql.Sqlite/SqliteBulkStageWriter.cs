namespace WorkerKit.Sql.Sqlite;

/// <summary>Stages rows with a prepared <c>INSERT</c> loop. SQLite has no bulk-copy protocol.</summary>
public sealed class SqliteBulkStageWriter : IWorkerKitBulkStageWriter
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
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        var owned = transaction is null;
        var write = transaction ?? await dialect.BeginWriteTransactionAsync(connection, cancellationToken).ConfigureAwait(false);
        try
        {
            var table = dialect.QuoteIdentifier(temporaryTable);
            var names = string.Join(", ", columns.Select(column => dialect.QuoteIdentifier(column.Name)));
            var parameters = string.Join(", ", columns.Select((_, index) => "@p" + index));
            await using var command = connection.CreateCommand();
            command.Transaction = dialect.BindTransaction(write);
            command.CommandText = $"INSERT INTO {table} ({names}) VALUES ({parameters});";
            command.CommandTimeout = options?.CommandTimeoutSeconds ?? 0;
            for (var index = 0; index < columns.Count; index++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@p" + index;
                command.Parameters.Add(parameter);
            }

            foreach (var row in rows)
            {
                for (var index = 0; index < columns.Count; index++)
                {
                    command.Parameters[index].Value = Box(columns[index].Value(row));
                }

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (owned)
            {
                await write.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (owned)
            {
                await write.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            if (owned)
            {
                await write.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static object Box(object? value)
    {
        if (value is null)
        {
            return DBNull.Value;
        }

        if (value is DateOnly date)
        {
            return date.ToString("yyyy-MM-dd");
        }

        if (value is DateTime instant)
        {
            return instant.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
        }

        if (value is DateTimeOffset instantOffset)
        {
            return instantOffset.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff");
        }

        if (value is Guid id)
        {
            return id.ToString();
        }

        if (value is bool flag)
        {
            return flag ? 1 : 0;
        }

        return value;
    }
}

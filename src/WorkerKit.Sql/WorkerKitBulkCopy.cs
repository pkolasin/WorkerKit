using System.Data;

namespace WorkerKit.Sql;

/// <summary>
/// Copies rows into a temporary table and inserts or upserts them into a permanent table.
/// Provider packages supply <see cref="IWorkerKitBulkStageWriter"/> for the staging write.
/// Upsert inserts missing keys in key order inside a short transaction and re-selects after a unique violation or a deadlock.
/// </summary>
public sealed class WorkerKitBulkCopy : IWorkerKitBulkCopy
{
    private readonly IWorkerKitSqlDialect _dialect;
    private readonly IWorkerKitBulkStageWriter _stageWriter;

    /// <summary>Stores <paramref name="dialect"/> and <paramref name="stageWriter"/>.</summary>
    /// <param name="dialect">Dialect that renders the staging SQL and classifies conflicts.</param>
    /// <param name="stageWriter">Provider writer that copies rows into the temporary table.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dialect"/> or <paramref name="stageWriter"/> is null.</exception>
    public WorkerKitBulkCopy(IWorkerKitSqlDialect dialect, IWorkerKitBulkStageWriter stageWriter)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(stageWriter);
        _dialect = dialect;
        _stageWriter = stageWriter;
    }

    /// <inheritdoc />
    public async Task CopyToTemporaryAsync<T>(
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken = default)
    {
        RequireOpen(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryTable);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        await _stageWriter.WriteAsync(_dialect, connection, transaction, temporaryTable, columns, rows, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> BulkInsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        string idColumn,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken = default)
    {
        RequireOpen(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationTable);
        ArgumentException.ThrowIfNullOrWhiteSpace(idColumn);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return [];
        }

        var stage = _dialect.CreateTemporaryTableName();
        await CreateStageAsync(connection, stage, columns, cancellationToken).ConfigureAwait(false);
        try
        {
            await CopyToTemporaryAsync(connection, null, stage, columns, rows, cancellationToken).ConfigureAwait(false);
            var names = columns.Select(column => column.Name).ToArray();
            var sql = _dialect.BuildBulkInsertReturningIdsSql(destinationTable, stage, idColumn, names);
            return await SqlCommands.QueryScalarsAsync<long>(connection, null, sql, null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await DropQuietAsync(connection, stage, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task BulkUpsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken = default)
    {
        await UpsertAsync(connection, destinationTable, idColumn: null, keyColumns, columns, rows, returningIds: false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> BulkUpsertReturningIdsAsync<T>(
        DbConnection connection,
        string destinationTable,
        string idColumn,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idColumn);
        return await UpsertAsync(connection, destinationTable, idColumn, keyColumns, columns, rows, returningIds: true, cancellationToken)
            .ConfigureAwait(false) ?? [];
    }

    private async Task<IReadOnlyList<long>?> UpsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        string? idColumn,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        bool returningIds,
        CancellationToken cancellationToken)
    {
        RequireOpen(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationTable);
        ArgumentNullException.ThrowIfNull(keyColumns);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return returningIds ? [] : null;
        }

        var stage = _dialect.CreateTemporaryTableName();
        var names = columns.Select(column => column.Name).ToArray();
        await CreateStageAsync(connection, stage, columns, cancellationToken).ConfigureAwait(false);
        try
        {
            await CopyToTemporaryAsync(connection, null, stage, columns, rows, cancellationToken).ConfigureAwait(false);
            var insert = _dialect.BuildInsertMissingSql(destinationTable, stage, names, keyColumns);
            var conflicted = await InsertMissingAsync(connection, insert, cancellationToken).ConfigureAwait(false);
            if (conflicted)
            {
                var staged = await CountStagedKeysAsync(connection, stage, keyColumns, cancellationToken).ConfigureAwait(false);
                var matched = await CountMatchedKeysAsync(connection, destinationTable, stage, keyColumns, cancellationToken).ConfigureAwait(false);
                if (matched < staged)
                {
                    throw new InvalidOperationException(
                        $"Bulk upsert stored {matched} of {staged} staged keys in '{destinationTable}' after a unique violation or deadlock.");
                }
            }

            if (!returningIds || idColumn is null)
            {
                return null;
            }

            var selected = _dialect.BuildReselectIdsSql(destinationTable, stage, idColumn, keyColumns);
            var ids = await SqlCommands.QueryScalarsAsync<long>(connection, null, selected, null, cancellationToken).ConfigureAwait(false);
            var expected = await CountStagedKeysAsync(connection, stage, keyColumns, cancellationToken).ConfigureAwait(false);
            if (ids.Count < expected)
            {
                throw new InvalidOperationException(
                    $"Bulk upsert re-selected {ids.Count} of {expected} staged keys in '{destinationTable}'.");
            }

            return ids;
        }
        finally
        {
            await DropQuietAsync(connection, stage, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> InsertMissingAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteInShortTransactionAsync(connection, sql, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception exception) when (IsConflict(exception))
        {
        }

        try
        {
            await ExecuteInShortTransactionAsync(connection, sql, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception exception) when (IsConflict(exception))
        {
            return true;
        }
    }

    private async Task ExecuteInShortTransactionAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = _dialect.BindTransaction(transaction);
        command.CommandText = sql;
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool IsConflict(Exception exception) =>
        _dialect.IsUniqueViolation(exception) || _dialect.IsDeadlock(exception);

    private async Task<int> CountStagedKeysAsync(
        DbConnection connection,
        string stage,
        IReadOnlyList<string> keyColumns,
        CancellationToken cancellationToken)
    {
        var sql = _dialect.BuildCountStagedKeysSql(stage, keyColumns);
        return await SqlCommands.ExecuteScalarAsync<int>(connection, null, sql, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> CountMatchedKeysAsync(
        DbConnection connection,
        string destination,
        string stage,
        IReadOnlyList<string> keyColumns,
        CancellationToken cancellationToken)
    {
        var sql = _dialect.BuildCountMatchedKeysSql(destination, stage, keyColumns);
        return await SqlCommands.ExecuteScalarAsync<int>(connection, null, sql, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task CreateStageAsync<T>(
        DbConnection connection,
        string stage,
        IReadOnlyList<BulkColumn<T>> columns,
        CancellationToken cancellationToken)
    {
        var definitions = columns.Select(column => column.Definition).ToArray();
        var sql = _dialect.BuildCreateTemporaryTableSql(stage, definitions);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DropQuietAsync(DbConnection connection, string stage, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = _dialect.BuildDropTemporaryTableSql(stage);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
    }

    private static void RequireOpen(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException("The connection must be open.");
        }
    }
}

using System.Data;
using System.Data.Common;

namespace WorkerKit.Sql;

/// <summary>
/// Copies rows into a temporary table and inserts or upserts them into a permanent table.
/// Provider packages supply <see cref="IWorkerKitBulkStageWriter"/> for the staging write.
/// Upsert inserts missing keys in key order. A caller transaction is never committed or replaced.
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
    public Task CopyToTemporaryAsync<T>(
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken) =>
        CopyToTemporaryAsync(connection, transaction, temporaryTable, columns, rows, options: null, cancellationToken);

    /// <summary>Writes rows into an existing temporary table using <paramref name="options"/>.</summary>
    /// <typeparam name="T">Row type.</typeparam>
    /// <param name="connection">Open connection.</param>
    /// <param name="transaction">Caller transaction, or null.</param>
    /// <param name="temporaryTable">Temporary table name.</param>
    /// <param name="columns">Column maps.</param>
    /// <param name="rows">Rows to write.</param>
    /// <param name="options">Copy options, or null.</param>
    /// <param name="cancellationToken">Token that cancels the copy.</param>
    /// <returns>A task that completes when the copy finishes.</returns>
    public async Task CopyToTemporaryAsync<T>(
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkCopyOptions? options,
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

        await _stageWriter.WriteAsync(
                _dialect,
                connection,
                transaction,
                temporaryTable,
                columns,
                rows,
                options,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<long>> BulkInsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        string idColumn,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken) =>
        BulkInsertAsync(connection, destinationTable, idColumn, columns, rows, transaction: null, options: null, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> BulkInsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        string idColumn,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        DbTransaction? transaction,
        BulkCopyOptions? options,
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
        await CreateStageAsync(connection, transaction, stage, columns, options, cancellationToken).ConfigureAwait(false);
        try
        {
            await CopyToTemporaryAsync(connection, transaction, stage, columns, rows, options, cancellationToken)
                .ConfigureAwait(false);
            var names = columns.Select(column => column.Name).ToArray();
            var sql = _dialect.BuildBulkInsertReturningIdsSql(destinationTable, stage, idColumn, names);
            return await SqlCommands.QueryScalarsAsync<long>(
                    connection,
                    _dialect.BindTransaction(transaction),
                    sql,
                    null,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await DropQuietAsync(connection, transaction, stage, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<int> BulkInsertCountAsync<T>(
        DbConnection connection,
        string destinationTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        DbTransaction? transaction,
        BulkCopyOptions? options,
        CancellationToken cancellationToken = default)
    {
        RequireOpen(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationTable);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return 0;
        }

        var stage = _dialect.CreateTemporaryTableName();
        await CreateStageAsync(connection, transaction, stage, columns, options, cancellationToken).ConfigureAwait(false);
        try
        {
            await CopyToTemporaryAsync(connection, transaction, stage, columns, rows, options, cancellationToken)
                .ConfigureAwait(false);
            var names = columns.Select(column => column.Name).ToArray();
            var sql = _dialect.BuildBulkInsertSql(destinationTable, stage, names);
            return await SqlCommands.ExecuteAsync(
                    connection,
                    _dialect.BindTransaction(transaction),
                    sql,
                    null,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await DropQuietAsync(connection, transaction, stage, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task BulkUpsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken) =>
        BulkUpsertAsync(
            connection,
            destinationTable,
            keyColumns,
            columns,
            rows,
            BulkUpsertMode.InsertMissing,
            transaction: null,
            options: null,
            cancellationToken);

    /// <inheritdoc />
    public async Task BulkUpsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkUpsertMode mode,
        DbTransaction? transaction,
        BulkCopyOptions? options,
        CancellationToken cancellationToken = default)
    {
        await UpsertAsync(
                connection,
                destinationTable,
                idColumn: null,
                keyColumns,
                columns,
                rows,
                mode,
                transaction,
                options,
                returning: ReturningKind.None,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<long>> BulkUpsertReturningIdsAsync<T>(
        DbConnection connection,
        string destinationTable,
        string idColumn,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken) =>
        BulkUpsertReturningIdsAsync(
            connection,
            destinationTable,
            idColumn,
            keyColumns,
            columns,
            rows,
            BulkUpsertMode.InsertMissing,
            transaction: null,
            options: null,
            cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> BulkUpsertReturningIdsAsync<T>(
        DbConnection connection,
        string destinationTable,
        string idColumn,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkUpsertMode mode,
        DbTransaction? transaction,
        BulkCopyOptions? options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idColumn);
        var result = await UpsertAsync(
                connection,
                destinationTable,
                idColumn,
                keyColumns,
                columns,
                rows,
                mode,
                transaction,
                options,
                returning: ReturningKind.Ids,
                cancellationToken)
            .ConfigureAwait(false);
        return result.Ids;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BulkUpsertKeyId<IReadOnlyList<object?>>>> BulkUpsertReturningKeyIdsAsync<T>(
        DbConnection connection,
        string destinationTable,
        string idColumn,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkUpsertMode mode,
        DbTransaction? transaction,
        BulkCopyOptions? options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idColumn);
        var result = await UpsertAsync(
                connection,
                destinationTable,
                idColumn,
                keyColumns,
                columns,
                rows,
                mode,
                transaction,
                options,
                returning: ReturningKind.KeyIds,
                cancellationToken)
            .ConfigureAwait(false);
        return result.KeyIds;
    }

    private async Task<UpsertResult> UpsertAsync<T>(
        DbConnection connection,
        string destinationTable,
        string? idColumn,
        IReadOnlyList<string> keyColumns,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkUpsertMode mode,
        DbTransaction? transaction,
        BulkCopyOptions? options,
        ReturningKind returning,
        CancellationToken cancellationToken)
    {
        RequireOpen(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationTable);
        ArgumentNullException.ThrowIfNull(keyColumns);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return UpsertResult.Empty;
        }

        var stage = _dialect.CreateTemporaryTableName();
        var names = columns.Select(column => column.Name).ToArray();
        await CreateStageAsync(connection, transaction, stage, columns, options, cancellationToken).ConfigureAwait(false);
        try
        {
            await CopyToTemporaryAsync(connection, transaction, stage, columns, rows, options, cancellationToken)
                .ConfigureAwait(false);
            var sql = mode == BulkUpsertMode.InsertMissing && transaction is null && _dialect.RequiresDuplicateKeyRetry
                ? _dialect.BuildInsertMissingSql(destinationTable, stage, names, keyColumns)
                : _dialect.BuildBulkUpsertSql(
                    destinationTable,
                    stage,
                    names,
                    keyColumns,
                    updateMatched: mode == BulkUpsertMode.UpdateMatched);
            if (transaction is null && mode == BulkUpsertMode.InsertMissing && _dialect.RequiresDuplicateKeyRetry)
            {
                var conflicted = await InsertMissingAsync(connection, sql, options, cancellationToken).ConfigureAwait(false);
                if (conflicted)
                {
                    var staged = await CountStagedKeysAsync(connection, transaction, stage, keyColumns, cancellationToken)
                        .ConfigureAwait(false);
                    var matched = await CountMatchedKeysAsync(
                            connection,
                            transaction,
                            destinationTable,
                            stage,
                            keyColumns,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (matched < staged)
                    {
                        throw new InvalidOperationException(
                            $"Bulk upsert stored {matched} of {staged} staged keys in '{destinationTable}' after a unique violation or deadlock.");
                    }
                }
            }
            else
            {
                await ExecuteUpsertAsync(connection, transaction, sql, options, cancellationToken).ConfigureAwait(false);
            }

            if (returning == ReturningKind.None || idColumn is null)
            {
                return UpsertResult.Empty;
            }

            if (returning == ReturningKind.Ids)
            {
                var selected = _dialect.BuildReselectIdsSql(destinationTable, stage, idColumn, keyColumns);
                var ids = await SqlCommands.QueryScalarsAsync<long>(
                        connection,
                        _dialect.BindTransaction(transaction),
                        selected,
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
                var expected = await CountStagedKeysAsync(connection, transaction, stage, keyColumns, cancellationToken)
                    .ConfigureAwait(false);
                if (ids.Count < expected)
                {
                    throw new InvalidOperationException(
                        $"Bulk upsert re-selected {ids.Count} of {expected} staged keys in '{destinationTable}'.");
                }

                return new UpsertResult(ids, []);
            }

            var keySql = _dialect.BuildReselectKeyIdsSql(destinationTable, stage, idColumn, keyColumns);
            var pairs = await ReadKeyIdsAsync(connection, transaction, keySql, keyColumns.Count, cancellationToken)
                .ConfigureAwait(false);
            return new UpsertResult([], pairs);
        }
        finally
        {
            await DropQuietAsync(connection, transaction, stage, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ExecuteUpsertAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        BulkCopyOptions? options,
        CancellationToken cancellationToken)
    {
        if (transaction is null)
        {
            await ExecuteInShortTransactionAsync(connection, sql, options, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_dialect.Provider == WorkerKitSqlProvider.SqlServer)
        {
            await ExecuteWithSavepointAsync(connection, transaction, sql, options, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteSqlAsync(connection, transaction, sql, options, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> InsertMissingAsync(
        DbConnection connection,
        string sql,
        BulkCopyOptions? options,
        CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteInShortTransactionAsync(connection, sql, options, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception exception) when (IsConflict(exception))
        {
        }

        try
        {
            await ExecuteInShortTransactionAsync(connection, sql, options, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception exception) when (IsConflict(exception))
        {
            return true;
        }
    }

    private async Task ExecuteInShortTransactionAsync(
        DbConnection connection,
        string sql,
        BulkCopyOptions? options,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken).ConfigureAwait(false);
        await ExecuteSqlAsync(connection, transaction, sql, options, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteWithSavepointAsync(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        BulkCopyOptions? options,
        CancellationToken cancellationToken)
    {
        const string savepoint = "wk_bulk";
        await ExecuteSqlAsync(connection, transaction, "SAVE TRANSACTION " + savepoint + ";", options, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await ExecuteSqlAsync(connection, transaction, sql, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsConflict(exception))
        {
            await ExecuteSqlAsync(
                    connection,
                    transaction,
                    "ROLLBACK TRANSACTION " + savepoint + ";",
                    options,
                    cancellationToken)
                .ConfigureAwait(false);
            await ExecuteSqlAsync(connection, transaction, sql, options, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ExecuteSqlAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        BulkCopyOptions? options,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = _dialect.BindTransaction(transaction);
        command.CommandText = sql;
        command.CommandTimeout = options?.CommandTimeoutSeconds ?? 0;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool IsConflict(Exception exception) =>
        _dialect.IsUniqueViolation(exception) || _dialect.IsDeadlock(exception);

    private async Task<int> CountStagedKeysAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string stage,
        IReadOnlyList<string> keyColumns,
        CancellationToken cancellationToken)
    {
        var sql = _dialect.BuildCountStagedKeysSql(stage, keyColumns);
        return await SqlCommands.ExecuteScalarAsync<int>(
                connection,
                _dialect.BindTransaction(transaction),
                sql,
                null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> CountMatchedKeysAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string destination,
        string stage,
        IReadOnlyList<string> keyColumns,
        CancellationToken cancellationToken)
    {
        var sql = _dialect.BuildCountMatchedKeysSql(destination, stage, keyColumns);
        return await SqlCommands.ExecuteScalarAsync<int>(
                connection,
                _dialect.BindTransaction(transaction),
                sql,
                null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task CreateStageAsync<T>(
        DbConnection connection,
        DbTransaction? transaction,
        string stage,
        IReadOnlyList<BulkColumn<T>> columns,
        BulkCopyOptions? options,
        CancellationToken cancellationToken)
    {
        var definitions = columns.Select(column => column.Definition).ToArray();
        var sql = _dialect.BuildCreateTemporaryTableSql(stage, definitions);
        await ExecuteSqlAsync(connection, transaction, sql, options, cancellationToken).ConfigureAwait(false);
    }

    private async Task DropQuietAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string stage,
        CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteSqlAsync(
                    connection,
                    transaction,
                    _dialect.BuildDropTemporaryTableSql(stage),
                    options: null,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
    }

    private async Task<IReadOnlyList<BulkUpsertKeyId<IReadOnlyList<object?>>>> ReadKeyIdsAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        int keyCount,
        CancellationToken cancellationToken)
    {
        await using var command = SqlCommands.Create(connection, _dialect.BindTransaction(transaction), sql, null);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<BulkUpsertKeyId<IReadOnlyList<object?>>>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var keys = new object?[keyCount];
            for (var index = 0; index < keyCount; index++)
            {
                keys[index] = reader.IsDBNull(index) ? null : reader.GetValue(index);
            }

            var id = Convert.ToInt64(reader.GetValue(keyCount));
            rows.Add(new BulkUpsertKeyId<IReadOnlyList<object?>>(keys, id));
        }

        return rows;
    }

    private static void RequireOpen(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException("The connection must be open.");
        }
    }

    private enum ReturningKind
    {
        None,
        Ids,
        KeyIds,
    }

    private sealed record UpsertResult(
        IReadOnlyList<long> Ids,
        IReadOnlyList<BulkUpsertKeyId<IReadOnlyList<object?>>> KeyIds)
    {
        public static UpsertResult Empty { get; } = new([], []);
    }
}

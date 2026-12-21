namespace WorkerKit.Sql;

/// <summary>
/// Inserts a row when its key is missing and returns the surrogate id.
/// PostgreSQL and SQLite use <c>ON CONFLICT DO NOTHING</c> and re-read when the statement returns no id.
/// SQL Server inserts and, on errors 2601 or 2627, re-reads the existing id.
/// Inside a caller transaction, SQL Server uses <c>WHERE NOT EXISTS</c> with <c>UPDLOCK, HOLDLOCK</c> so a duplicate key does not abort the transaction.
/// </summary>
public static class WorkerKitInsert
{
    /// <summary>
    /// Runs <see cref="IWorkerKitSqlDialect.BuildInsertIfMissingSql"/> and returns the id.
    /// When the insert does not return an id, runs <see cref="IWorkerKitSqlDialect.BuildSelectIdByKeySql"/>.
    /// </summary>
    /// <param name="dialect">Dialect that renders the statements and classifies unique violations.</param>
    /// <param name="connection">Open connection.</param>
    /// <param name="transaction">Optional caller transaction. SQL Server uses the hold-lock insert when this is set.</param>
    /// <param name="insert">Table, columns, and key. <see cref="InsertIfMissingSql.IdColumn"/> is required.</param>
    /// <param name="parameters">Parameter names and values that match <see cref="InsertIfMissingSql.Columns"/>. Enum values are bound as their underlying integer.</param>
    /// <param name="cancellationToken">Token that cancels the commands.</param>
    /// <returns>The existing or new id, or null when the key is not present after the conflict.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException"><see cref="InsertIfMissingSql.IdColumn"/> is null.</exception>
    public static async Task<long?> InsertIfMissingAsync(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        InsertIfMissingSql insert,
        IReadOnlyList<KeyValuePair<string, object?>> parameters,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(insert);
        ArgumentNullException.ThrowIfNull(parameters);
        if (string.IsNullOrWhiteSpace(insert.IdColumn))
        {
            throw new ArgumentException("InsertIfMissingAsync requires InsertIfMissingSql.IdColumn.", nameof(insert));
        }

        var sql = transaction is null
            ? dialect.BuildInsertIfMissingSql(insert)
            : dialect.BuildInsertIfMissingInTransactionSql(insert);
        try
        {
            var inserted = await SqlCommands.ExecuteScalarAsync<long?>(
                connection,
                dialect.BindTransaction(transaction),
                sql,
                parameters,
                cancellationToken).ConfigureAwait(false);
            if (inserted is not null)
            {
                return inserted;
            }
        }
        catch (Exception exception) when (dialect.RequiresDuplicateKeyRetry && dialect.IsUniqueViolation(exception))
        {
            if (transaction is not null)
            {
                throw new InvalidOperationException(
                    "SQL Server reported a duplicate key inside a transaction. Use the hold-lock insert path so the existing id can be read.",
                    exception);
            }
        }

        return await SqlCommands.ExecuteScalarAsync<long?>(
            connection,
            dialect.BindTransaction(transaction),
            dialect.BuildSelectIdByKeySql(insert),
            parameters,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Inserts the row when the key is missing.
    /// The statement does not return an id. <see cref="InsertIfMissingSql.IdColumn"/> may be null.
    /// </summary>
    /// <param name="dialect">Dialect that renders the statements and classifies unique violations.</param>
    /// <param name="connection">Open connection.</param>
    /// <param name="transaction">Optional caller transaction. SQL Server uses the hold-lock insert when this is set.</param>
    /// <param name="insert">Table, columns, and key.</param>
    /// <param name="parameters">Parameter names and values that match <see cref="InsertIfMissingSql.Columns"/>.</param>
    /// <param name="cancellationToken">Token that cancels the commands.</param>
    /// <returns>True when a row was inserted. False when the key already existed.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    public static async Task<bool> TryInsertIfMissingAsync(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        InsertIfMissingSql insert,
        IReadOnlyList<KeyValuePair<string, object?>> parameters,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(insert);
        ArgumentNullException.ThrowIfNull(parameters);
        var statement = new InsertIfMissingSql(insert.Table, insert.Columns, insert.KeyColumns, idColumn: null)
        {
            IdAlias = insert.IdAlias,
        };
        var sql = transaction is null
            ? dialect.BuildInsertIfMissingSql(statement)
            : dialect.BuildInsertIfMissingInTransactionSql(statement);
        try
        {
            var affected = await SqlCommands.ExecuteAsync(
                connection,
                dialect.BindTransaction(transaction),
                sql,
                parameters,
                cancellationToken).ConfigureAwait(false);
            return affected > 0;
        }
        catch (Exception exception) when (dialect.RequiresDuplicateKeyRetry && dialect.IsUniqueViolation(exception))
        {
            if (transaction is not null)
            {
                throw new InvalidOperationException(
                    "SQL Server reported a duplicate key inside a transaction. Use the hold-lock insert path.",
                    exception);
            }

            return false;
        }
    }
}

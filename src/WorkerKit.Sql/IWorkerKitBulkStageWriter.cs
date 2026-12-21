namespace WorkerKit.Sql;

/// <summary>
/// Writes staged rows into a temporary table.
/// Provider packages register an implementation: SQL Server uses <c>SqlBulkCopy</c>, PostgreSQL uses binary <c>COPY</c>, and SQLite uses a prepared <c>INSERT</c> loop.
/// </summary>
public interface IWorkerKitBulkStageWriter
{
    /// <summary>Writes <paramref name="rows"/> into an existing temporary table.</summary>
    /// <typeparam name="T">Row type.</typeparam>
    /// <param name="dialect">Dialect that quotes the temporary table and column names.</param>
    /// <param name="connection">Open provider connection.</param>
    /// <param name="transaction">Transaction the write enlists in, or null.</param>
    /// <param name="temporaryTable">Temporary table that already exists and has the mapped columns.</param>
    /// <param name="columns">Column maps. The list is not empty.</param>
    /// <param name="rows">Rows to write. An empty list completes without adding rows.</param>
    /// <param name="cancellationToken">Token that cancels the write.</param>
    /// <returns>A task that completes when the rows are staged.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException">A name is empty or <paramref name="columns"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">The connection is closed or is not the provider connection this writer supports.</exception>
    Task WriteAsync<T>(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken);

    /// <summary>Writes <paramref name="rows"/> into an existing temporary table using <paramref name="options"/>.</summary>
    /// <typeparam name="T">Row type.</typeparam>
    /// <param name="dialect">Dialect that quotes the temporary table and column names.</param>
    /// <param name="connection">Open provider connection.</param>
    /// <param name="transaction">Transaction the write enlists in, or null.</param>
    /// <param name="temporaryTable">Temporary table that already exists and has the mapped columns.</param>
    /// <param name="columns">Column maps. The list is not empty.</param>
    /// <param name="rows">Rows to write.</param>
    /// <param name="options">Provider copy options, or null for defaults.</param>
    /// <param name="cancellationToken">Token that cancels the write.</param>
    /// <returns>A task that completes when the rows are staged.</returns>
    Task WriteAsync<T>(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkCopyOptions? options,
        CancellationToken cancellationToken = default);
}

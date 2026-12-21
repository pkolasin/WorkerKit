using System.Data;

namespace WorkerKit.Sql;

/// <summary>
/// Provider-specific SQL for a connector that stores work in SQL Server, PostgreSQL, or SQLite.
/// Identifiers are quoted. PostgreSQL and SQLite aliases are quoted because an unquoted alias is folded to lower case.
/// Boolean predicates bind a <see cref="bool"/> rather than a <c>1</c>/<c>0</c> or <c>true</c>/<c>false</c> literal.
/// </summary>
public interface IWorkerKitSqlDialect
{
    /// <summary>Provider this dialect renders.</summary>
    WorkerKitSqlProvider Provider { get; }

    /// <summary>Provider boolean type: <c>bit</c> on SQL Server, <c>boolean</c> on PostgreSQL, and <c>integer</c> on SQLite.</summary>
    string BooleanTypeName { get; }

    /// <summary>
    /// True when insert-if-missing is a plain insert and a unique violation means the row is already there.
    /// SQL Server is true. PostgreSQL and SQLite are false because the statement uses <c>ON CONFLICT DO NOTHING</c>.
    /// </summary>
    bool RequiresDuplicateKeyRetry { get; }

    /// <summary>SQL expression for the current UTC time.</summary>
    string UtcNowExpression { get; }

    /// <summary>Quotes a table or column identifier. A schema prefix is <c>schema.table</c>.</summary>
    /// <param name="identifier">Unquoted identifier.</param>
    /// <returns>The quoted identifier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="identifier"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="identifier"/> is empty or is not a simple name.</exception>
    string QuoteIdentifier(string identifier);

    /// <summary>
    /// Quotes a result alias so the reader keeps the caller's casing.
    /// PostgreSQL and SQLite fold an unquoted alias to lower case.
    /// </summary>
    /// <param name="alias">Alias text.</param>
    /// <returns>The quoted alias.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="alias"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="alias"/> is empty or is not a simple name.</exception>
    string QuoteAlias(string alias);

    /// <summary>
    /// Equality predicate that binds a <see cref="bool"/> parameter.
    /// The SQL does not contain a boolean literal.
    /// </summary>
    /// <param name="column">Column name.</param>
    /// <param name="parameterName">Parameter name, with or without a leading <c>@</c>.</param>
    /// <returns><c>column = @parameter</c> with the column quoted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="column"/> or <paramref name="parameterName"/> is null.</exception>
    /// <exception cref="ArgumentException">A name is empty or is not a simple name.</exception>
    string BooleanPredicate(string column, string parameterName);

    /// <summary>
    /// Membership predicate for a bound list.
    /// SQL Server returns <c>column IN @parameter</c>.
    /// PostgreSQL returns <c>column = ANY(@parameter)</c> and the caller binds an array.
    /// SQLite returns <c>column IN (SELECT value FROM json_each(@parameter))</c> and the caller binds a JSON array.
    /// </summary>
    /// <param name="column">Column name.</param>
    /// <param name="parameterName">Parameter name, with or without a leading <c>@</c>.</param>
    /// <returns>The provider-specific predicate.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="column"/> or <paramref name="parameterName"/> is null.</exception>
    /// <exception cref="ArgumentException">A name is empty or is not a simple name.</exception>
    string ListPredicate(string column, string parameterName);

    /// <summary>
    /// Membership predicate for a bound list against a raw SQL expression.
    /// The expression is not quoted, so callers can pass fragments such as <c>RTRIM(code)</c>.
    /// </summary>
    /// <param name="expression">SQL expression. It is not quoted.</param>
    /// <param name="parameterName">Parameter name, with or without a leading <c>@</c>.</param>
    /// <returns>The provider-specific predicate.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="expression"/> or <paramref name="parameterName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="expression"/> is empty or white space, or <paramref name="parameterName"/> is not a simple name.</exception>
    string ListPredicateExpression(string expression, string parameterName);

    /// <summary>
    /// Negative membership predicate for a bound list.
    /// SQL Server returns <c>column NOT IN @parameter</c>.
    /// PostgreSQL returns <c>NOT (column = ANY(@parameter))</c>.
    /// SQLite returns <c>column NOT IN (SELECT value FROM json_each(@parameter))</c>.
    /// </summary>
    /// <param name="column">Column name.</param>
    /// <param name="parameterName">Parameter name, with or without a leading <c>@</c>.</param>
    /// <returns>The provider-specific predicate.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="column"/> or <paramref name="parameterName"/> is null.</exception>
    /// <exception cref="ArgumentException">A name is empty or is not a simple name.</exception>
    string NotInPredicate(string column, string parameterName);

    /// <summary>
    /// Negative membership predicate for a bound list against a raw SQL expression.
    /// The expression is not quoted.
    /// </summary>
    /// <param name="expression">SQL expression. It is not quoted.</param>
    /// <param name="parameterName">Parameter name, with or without a leading <c>@</c>.</param>
    /// <returns>The provider-specific predicate.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="expression"/> or <paramref name="parameterName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="expression"/> is empty or white space, or <paramref name="parameterName"/> is not a simple name.</exception>
    string NotInPredicateExpression(string expression, string parameterName);

    /// <summary>
    /// <c>COUNT</c> cast to a 32-bit integer and aliased.
    /// SQL Server <c>COUNT_BIG</c> and PostgreSQL <c>count</c> both return a 64-bit integer unless they are cast.
    /// </summary>
    /// <param name="alias">Result alias. The default is <c>Count</c>.</param>
    /// <returns>The select expression, including <c>AS</c> and the quoted alias.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="alias"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="alias"/> is empty or is not a simple name.</exception>
    string CountExpression(string alias = "Count");

    /// <summary>Classifies <paramref name="exception"/>, including inner exceptions, for this provider.</summary>
    /// <param name="exception">Exception thrown by the provider.</param>
    /// <returns>The first classified kind, or <see cref="WorkerKitSqlErrorKind.None"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    WorkerKitSqlErrorKind Classify(Exception exception);

    /// <summary>Returns the provider error code when <paramref name="exception"/> carries one.</summary>
    /// <param name="exception">Exception thrown by the provider.</param>
    /// <returns>SQL Server <c>Number</c>, SQLite <c>SqliteErrorCode</c>, or null when this provider has no integer code.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    int? GetErrorCode(Exception exception);

    /// <summary>
    /// Returns the provider error code as text when <paramref name="exception"/> carries one.
    /// PostgreSQL SQLSTATE values such as <c>40P01</c> and <c>23505</c> are strings, so <see cref="GetErrorCode"/> returns null for that provider.
    /// SQL Server and SQLite return the invariant decimal form of <see cref="GetErrorCode"/>.
    /// </summary>
    /// <param name="exception">Exception thrown by the provider.</param>
    /// <returns>PostgreSQL <c>SqlState</c>, the invariant SQL Server or SQLite integer code, or null when this provider has no code.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    string? GetErrorCodeText(Exception exception);

    /// <summary>
    /// True when the operation can be retried: deadlock, lock timeout, command timeout, serialization failure, a PostgreSQL <c>08</c> connection error, or <see cref="System.Data.Common.DbException.IsTransient"/>.
    /// A unique violation is false.
    /// </summary>
    /// <param name="exception">Exception thrown by the provider.</param>
    /// <returns>True when <see cref="Classify"/> is a transient kind or a <see cref="System.Data.Common.DbException"/> reports <see cref="System.Data.Common.DbException.IsTransient"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    bool IsTransient(Exception exception);

    /// <summary>True when <paramref name="exception"/> is a unique-constraint or unique-index violation.</summary>
    /// <param name="exception">Exception thrown by the provider.</param>
    /// <returns>True when <see cref="Classify"/> is <see cref="WorkerKitSqlErrorKind.UniqueViolation"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    bool IsUniqueViolation(Exception exception);

    /// <summary>True when <paramref name="exception"/> is a deadlock.</summary>
    /// <param name="exception">Exception thrown by the provider.</param>
    /// <returns>True when <see cref="Classify"/> is <see cref="WorkerKitSqlErrorKind.Deadlock"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    bool IsDeadlock(Exception exception);

    /// <summary>
    /// Claims up to <see cref="WorkLeaseSql.MaxParameter"/> available rows whose lease is null or expired.
    /// SQL Server locks the candidates with <c>READPAST</c> and <c>UPDLOCK</c> and returns them with <c>OUTPUT</c>.
    /// PostgreSQL locks them with <c>FOR UPDATE SKIP LOCKED</c> and returns them with <c>RETURNING</c>.
    /// SQLite claims with <c>UPDATE ... WHERE Id IN (SELECT ... LIMIT @Max) RETURNING</c>. SQLite is single-writer.
    /// Both SQL Server and PostgreSQL statements increment the attempt and set the lease and the worker. SQLite does the same.
    /// </summary>
    /// <param name="lease">Table, columns, and parameter names.</param>
    /// <returns>The claim statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lease"/> is null.</exception>
    /// <exception cref="ArgumentException">A name is empty, or no returning column was set.</exception>
    string BuildClaimSql(WorkLeaseSql lease);

    /// <summary>
    /// Reclaims one row by id when its lease is null or expired, and increments the attempt.
    /// A row another worker still holds is skipped.
    /// </summary>
    /// <param name="lease">Table, columns, and parameter names.</param>
    /// <returns>The claim-by-id statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lease"/> is null.</exception>
    /// <exception cref="ArgumentException">A name is empty, or no returning column was set.</exception>
    string BuildClaimByIdSql(WorkLeaseSql lease);

    /// <summary>
    /// Extends the lease of one row when <see cref="WorkLeaseSql.WorkerParameter"/> still holds it and the lease has not expired.
    /// The attempt column is not changed.
    /// </summary>
    /// <param name="lease">Table, columns, and parameter names.</param>
    /// <returns>The renew statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lease"/> is null.</exception>
    /// <exception cref="ArgumentException">A name is empty, or no returning column was set.</exception>
    string BuildRenewLeaseSql(WorkLeaseSql lease);

    /// <summary>
    /// Inserts one row when the key is missing.
    /// PostgreSQL and SQLite append <c>ON CONFLICT DO NOTHING</c>.
    /// SQL Server is a plain insert whose <c>OUTPUT</c> reads <c>inserted</c> and <see cref="InsertIfMissingSql.IdColumn"/>. <see cref="RequiresDuplicateKeyRetry"/> tells the caller to re-read after errors 2601 and 2627.
    /// The returned id is cast to <see cref="long"/>.
    /// </summary>
    /// <param name="insert">Table, columns, and key.</param>
    /// <returns>The insert statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="insert"/> is null.</exception>
    /// <exception cref="ArgumentException">A key column is not one of the inserted columns, or a name is empty.</exception>
    string BuildInsertIfMissingSql(InsertIfMissingSql insert);

    /// <summary>
    /// Insert-if-missing statement for a caller transaction.
    /// SQL Server uses <c>WHERE NOT EXISTS</c> with <c>UPDLOCK, HOLDLOCK</c> so a duplicate key does not abort the transaction.
    /// PostgreSQL and SQLite return the same statement as <see cref="BuildInsertIfMissingSql"/>.
    /// </summary>
    /// <param name="insert">Table, columns, and key.</param>
    /// <returns>The insert statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="insert"/> is null.</exception>
    /// <exception cref="ArgumentException">A key column is not one of the inserted columns, or a name is empty.</exception>
    string BuildInsertIfMissingInTransactionSql(InsertIfMissingSql insert);

    /// <summary>Selects the surrogate id of the row whose key matches the bound parameters.</summary>
    /// <param name="insert">Table and key. <see cref="InsertIfMissingSql.Columns"/> is not used.</param>
    /// <returns>The select statement. The id is cast to <see cref="long"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="insert"/> is null.</exception>
    /// <exception cref="ArgumentException">A name is empty.</exception>
    string BuildSelectIdByKeySql(InsertIfMissingSql insert);

    /// <summary>
    /// Splits a migration script into batches.
    /// SQL Server splits on a line whose trimmed text is <c>GO</c> and does not send that line.
    /// PostgreSQL and SQLite return one batch and reject a <c>GO</c> separator.
    /// </summary>
    /// <param name="script">Migration script.</param>
    /// <returns>Batches in source order. Empty batches are omitted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="script"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The script contains <c>GO</c> and this provider does not use SQLCMD batches.</exception>
    IReadOnlyList<string> SplitBatches(string script);

    /// <summary>
    /// Command text that takes the schema lock.
    /// SQL Server calls <c>sp_getapplock</c>. PostgreSQL calls <c>pg_advisory_xact_lock</c>.
    /// SQLite relies on <c>BEGIN IMMEDIATE</c> from <see cref="BeginWriteTransactionAsync"/>.
    /// <see cref="AcquireSchemaLockAsync(DbConnection, DbTransaction, string, CancellationToken)"/> binds the parameters and runs it.
    /// </summary>
    /// <returns>The lock statement.</returns>
    string BuildSchemaLockSql();

    /// <summary>
    /// Takes the exclusive schema lock on <paramref name="transaction"/>.
    /// SQL Server waits in <c>sp_getapplock</c> with the transaction as the lock owner.
    /// PostgreSQL waits in <c>pg_advisory_xact_lock</c>, which releases when the transaction ends.
    /// SQLite treats the immediate write transaction as the lock.
    /// </summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="transaction">Transaction that owns the lock.</param>
    /// <param name="schemaName">Logical schema name. It is not a database identifier. At most 200 characters.</param>
    /// <param name="cancellationToken">Token that cancels the lock command.</param>
    /// <returns>A task that completes when the lock is held.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/>, <paramref name="transaction"/>, or <paramref name="schemaName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="schemaName"/> is empty or longer than 200 characters.</exception>
    /// <exception cref="InvalidOperationException">SQL Server returns a negative <c>sp_getapplock</c> code.</exception>
    Task AcquireSchemaLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        CancellationToken cancellationToken);

    /// <summary>
    /// Takes the exclusive schema lock on <paramref name="transaction"/> and waits up to <paramref name="lockTimeout"/>.
    /// Null waits until the lock is granted.
    /// </summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="transaction">Transaction that owns the lock.</param>
    /// <param name="schemaName">Logical schema name.</param>
    /// <param name="lockTimeout">Maximum wait, or null for an infinite wait.</param>
    /// <param name="cancellationToken">Token that cancels the lock command.</param>
    /// <returns>A task that completes when the lock is held.</returns>
    Task AcquireSchemaLockAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes a session-scoped schema lock that survives transaction boundaries.
    /// Used when a migration runs outside a transaction.
    /// </summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="schemaName">Logical schema name.</param>
    /// <param name="lockTimeout">Maximum wait, or null for an infinite wait.</param>
    /// <param name="cancellationToken">Token that cancels the lock command.</param>
    /// <returns>A task that completes when the lock is held.</returns>
    Task AcquireSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        TimeSpan? lockTimeout,
        CancellationToken cancellationToken);

    /// <summary>Releases a session-scoped schema lock taken by <see cref="AcquireSchemaSessionLockAsync"/>.</summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="schemaName">Logical schema name.</param>
    /// <param name="cancellationToken">Token that cancels the unlock command.</param>
    /// <returns>A task that completes when the lock is released.</returns>
    Task ReleaseSchemaSessionLockAsync(
        DbConnection connection,
        string schemaName,
        CancellationToken cancellationToken);

    /// <summary>Creates an unopened connection for <see cref="Provider"/>.</summary>
    /// <param name="connectionString">Provider connection string.</param>
    /// <returns>A provider connection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connectionString"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or white space.</exception>
    DbConnection CreateConnection(string connectionString);

    /// <summary>Applies provider settings after <paramref name="connection"/> opens. The default implementation does nothing.</summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="cancellationToken">Token that cancels the setup commands.</param>
    /// <returns>A task that completes when the connection is ready.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    Task PrepareConnectionAsync(DbConnection connection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Begins a write transaction.
    /// The default implementation starts <see cref="IsolationLevel.ReadCommitted"/>.
    /// SQLite starts <c>BEGIN IMMEDIATE</c> and may take an in-process write gate.
    /// </summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="cancellationToken">Token that cancels starting the transaction.</param>
    /// <returns>The write transaction. The caller commits or rolls it back and disposes it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    Task<DbTransaction> BeginWriteTransactionAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the transaction a provider command must enlist in.
    /// The default implementation returns <paramref name="transaction"/>.
    /// SQLite unwraps the write-gate wrapper because <c>SqliteCommand</c> requires a <c>SqliteTransaction</c>.
    /// </summary>
    /// <param name="transaction">Transaction returned by <see cref="BeginWriteTransactionAsync"/>, or null.</param>
    /// <returns>The transaction to assign to <see cref="DbCommand.Transaction"/>.</returns>
    DbTransaction? BindTransaction(DbTransaction? transaction);

    /// <summary>
    /// New temporary table name for one staging operation.
    /// SQL Server names start with <c>#</c>. PostgreSQL and SQLite names do not.
    /// </summary>
    /// <returns>The table name, without quotes.</returns>
    string CreateTemporaryTableName();

    /// <summary>Creates a temporary table with nullable columns chosen from <paramref name="columns"/>.</summary>
    /// <param name="tableName">Name from <see cref="CreateTemporaryTableName"/> or the caller's temporary name.</param>
    /// <param name="columns">Column names and CLR types.</param>
    /// <returns>The <c>CREATE</c> statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tableName"/> or <paramref name="columns"/> is null.</exception>
    /// <exception cref="ArgumentException">The name is not valid for this provider, the column list is empty, a CLR type has no mapping, or <see cref="BulkColumnDefinition.SqlType"/> requires a length that was not supplied.</exception>
    string BuildCreateTemporaryTableSql(string tableName, IReadOnlyList<BulkColumnDefinition> columns);

    /// <summary>Drops a temporary table if it exists.</summary>
    /// <param name="tableName">Temporary table name.</param>
    /// <returns>The <c>DROP</c> statement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tableName"/> is null.</exception>
    /// <exception cref="ArgumentException">The name is not valid for this provider.</exception>
    string BuildDropTemporaryTableSql(string tableName);

    /// <summary>
    /// Inserts every staged row into <paramref name="destinationTable"/> and returns the new ids cast to <see cref="long"/>.
    /// The destination id is an identity or generated column and is not part of <paramref name="columns"/>.
    /// </summary>
    /// <param name="destinationTable">Permanent table.</param>
    /// <param name="stageTable">Temporary table that already holds the rows.</param>
    /// <param name="idColumn">Identity or generated id column.</param>
    /// <param name="columns">Data columns, in insert order.</param>
    /// <returns>The insert statement.</returns>
    /// <exception cref="ArgumentNullException">A parameter is null.</exception>
    /// <exception cref="ArgumentException">A name is empty or <paramref name="columns"/> is empty.</exception>
    string BuildBulkInsertReturningIdsSql(
        string destinationTable,
        string stageTable,
        string idColumn,
        IReadOnlyList<string> columns);

    /// <summary>Inserts every staged row into <paramref name="destinationTable"/> without returning ids.</summary>
    /// <param name="destinationTable">Permanent table.</param>
    /// <param name="stageTable">Temporary table that already holds the rows.</param>
    /// <param name="columns">Data columns, in insert order.</param>
    /// <returns>The insert statement.</returns>
    string BuildBulkInsertSql(
        string destinationTable,
        string stageTable,
        IReadOnlyList<string> columns);

    /// <summary>
    /// Inserts staged rows whose key is not already in <paramref name="destinationTable"/>, ordered by <paramref name="keyColumns"/>.
    /// The statement runs inside a short transaction. A unique violation or deadlock is the signal to re-select.
    /// </summary>
    /// <param name="destinationTable">Permanent table.</param>
    /// <param name="stageTable">Temporary table that already holds the rows.</param>
    /// <param name="columns">Data columns.</param>
    /// <param name="keyColumns">Unique key. Each one must also be in <paramref name="columns"/>.</param>
    /// <returns>The insert statement.</returns>
    /// <exception cref="ArgumentNullException">A parameter is null.</exception>
    /// <exception cref="ArgumentException">A list is empty, a key column is missing, or a name is empty.</exception>
    string BuildInsertMissingSql(
        string destinationTable,
        string stageTable,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> keyColumns);

    /// <summary>
    /// Inserts missing staged keys and, when <paramref name="updateMatched"/> is true, updates matched rows.
    /// PostgreSQL and SQLite use <c>ON CONFLICT</c>. SQL Server uses <c>MERGE</c>.
    /// </summary>
    /// <param name="destinationTable">Permanent table.</param>
    /// <param name="stageTable">Temporary table.</param>
    /// <param name="columns">Data columns.</param>
    /// <param name="keyColumns">Unique key.</param>
    /// <param name="updateMatched">When true, matched rows are updated from the stage table.</param>
    /// <returns>The upsert statement.</returns>
    string BuildBulkUpsertSql(
        string destinationTable,
        string stageTable,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> keyColumns,
        bool updateMatched);

    /// <summary>
    /// Selects the ids of destination rows whose key is present in the stage table.
    /// The id is cast to <see cref="long"/> and the rows are ordered by the key.
    /// </summary>
    /// <param name="destinationTable">Permanent table.</param>
    /// <param name="stageTable">Temporary table.</param>
    /// <param name="idColumn">Id column.</param>
    /// <param name="keyColumns">Join key.</param>
    /// <returns>The select statement.</returns>
    /// <exception cref="ArgumentNullException">A parameter is null.</exception>
    /// <exception cref="ArgumentException">The key list is empty or a name is empty.</exception>
    string BuildReselectIdsSql(
        string destinationTable,
        string stageTable,
        string idColumn,
        IReadOnlyList<string> keyColumns);

    /// <summary>Selects the key columns and the id of destination rows whose key is present in the stage table.</summary>
    /// <param name="destinationTable">Permanent table.</param>
    /// <param name="stageTable">Temporary table.</param>
    /// <param name="idColumn">Id column.</param>
    /// <param name="keyColumns">Join key.</param>
    /// <returns>The select statement. Key columns keep their names. The id is aliased as <c>Id</c>.</returns>
    string BuildReselectKeyIdsSql(
        string destinationTable,
        string stageTable,
        string idColumn,
        IReadOnlyList<string> keyColumns);

    /// <summary>Counts distinct staged keys. The count is cast to <see cref="int"/>.</summary>
    /// <param name="stageTable">Temporary table.</param>
    /// <param name="keyColumns">Key columns.</param>
    /// <returns>The select statement. The alias is <c>Count</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stageTable"/> or <paramref name="keyColumns"/> is null.</exception>
    /// <exception cref="ArgumentException">The key list is empty or a name is empty.</exception>
    string BuildCountStagedKeysSql(string stageTable, IReadOnlyList<string> keyColumns);

    /// <summary>Counts distinct staged keys that already exist in <paramref name="destinationTable"/>. The count is cast to <see cref="int"/>.</summary>
    /// <param name="destinationTable">Permanent table.</param>
    /// <param name="stageTable">Temporary table.</param>
    /// <param name="keyColumns">Join key.</param>
    /// <returns>The select statement. The alias is <c>Count</c>.</returns>
    /// <exception cref="ArgumentNullException">A parameter is null.</exception>
    /// <exception cref="ArgumentException">The key list is empty or a name is empty.</exception>
    string BuildCountMatchedKeysSql(string destinationTable, string stageTable, IReadOnlyList<string> keyColumns);

    /// <summary>Creates <c>worker_kit_schema_version</c> when it is missing.</summary>
    /// <returns>The create statement.</returns>
    string BuildEnsureSchemaVersionTableSql();

    /// <summary>Reads the applied version for <c>@SchemaName</c>. The column is a 32-bit integer.</summary>
    /// <returns>The select statement.</returns>
    string BuildGetSchemaVersionSql();

    /// <summary>Inserts or updates the applied version for <c>@SchemaName</c> and <c>@Version</c>.</summary>
    /// <returns>The upsert statement.</returns>
    string BuildUpsertSchemaVersionSql();

    /// <summary>Creates the per-migration history table when it is missing.</summary>
    /// <param name="tableName">History table name. A schema prefix is <c>schema.table</c>.</param>
    /// <returns>The create statement.</returns>
    string BuildEnsureSchemaMigrationTableSql(string tableName);

    /// <summary>Reads applied migrations for <c>@SchemaName</c> ordered by version.</summary>
    /// <param name="tableName">History table name.</param>
    /// <returns>The select statement.</returns>
    string BuildGetSchemaMigrationsSql(string tableName);

    /// <summary>Inserts one applied migration row.</summary>
    /// <param name="tableName">History table name.</param>
    /// <returns>The insert statement.</returns>
    string BuildInsertSchemaMigrationSql(string tableName);

    /// <summary>Returns 1 when the history table exists, otherwise 0. The statement does not create the table.</summary>
    /// <param name="tableName">History table name.</param>
    /// <returns>The select statement.</returns>
    string BuildSchemaMigrationTableExistsSql(string tableName);

    /// <summary>Returns 1 when <c>worker_kit_schema_version</c> exists, otherwise 0. The statement does not create the table.</summary>
    /// <returns>The select statement.</returns>
    string BuildSchemaVersionTableExistsSql();
}

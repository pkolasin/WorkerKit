using System.Data.Common;

namespace WorkerKit.Sql;

/// <summary>
/// Applies <see cref="SchemaMigration"/> scripts in version order while holding the provider schema lock.
/// SQL Server takes <c>sp_getapplock</c> and runs each <c>GO</c> batch on that transaction.
/// PostgreSQL takes <c>pg_advisory_xact_lock</c> and runs the script as one batch.
/// Applied scripts are recorded in the history table with a SHA-256 checksum.
/// A version that is already recorded is skipped after the checksum is verified. The runner does not downgrade.
/// </summary>
public sealed class SchemaMigrationRunner
{
    private readonly IWorkerKitSqlDialect _dialect;
    private readonly ISchemaVersionStore _store;
    private readonly IDbConnectionFactory _connections;
    private readonly SchemaMigrationOptions _options;

    /// <summary>Stores the dialect, the version store, and the connection factory.</summary>
    /// <param name="dialect">Dialect that locks and splits batches.</param>
    /// <param name="store">Version table used inside the lock transaction.</param>
    /// <param name="connections">Opens the connection. The provider was chosen when this factory was resolved.</param>
    /// <exception cref="ArgumentNullException">A parameter is null.</exception>
    public SchemaMigrationRunner(
        IWorkerKitSqlDialect dialect,
        ISchemaVersionStore store,
        IDbConnectionFactory connections)
        : this(dialect, store, connections, options: null)
    {
    }

    /// <summary>Stores the dialect, the version store, the connection factory, and migration options.</summary>
    /// <param name="dialect">Dialect that locks and splits batches.</param>
    /// <param name="store">Version table used inside the lock transaction.</param>
    /// <param name="connections">Opens the connection.</param>
    /// <param name="options">History table and lock timeout. Null uses <see cref="SchemaMigrationOptions"/> defaults.</param>
    /// <exception cref="ArgumentNullException">A required parameter is null.</exception>
    public SchemaMigrationRunner(
        IWorkerKitSqlDialect dialect,
        ISchemaVersionStore store,
        IDbConnectionFactory connections,
        SchemaMigrationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(connections);
        _dialect = dialect;
        _store = store;
        _connections = connections;
        _options = options ?? new SchemaMigrationOptions();
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.HistoryTableName);
    }

    /// <summary>
    /// Applies every migration whose version is greater than the stored version.
    /// The lock is held until the run finishes. Transactional scripts run inside a transaction.
    /// </summary>
    /// <param name="schemaName">Logical schema name stored in the version table.</param>
    /// <param name="migrations">Migrations to consider. Duplicate version numbers are rejected.</param>
    /// <param name="cancellationToken">Token that cancels a command. A cancelled migration rolls the transaction back.</param>
    /// <returns>A task that completes when the stored version is at least the highest applied version.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="schemaName"/> or <paramref name="migrations"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="schemaName"/> is empty or longer than 200 characters, or two migrations share a version.</exception>
    /// <exception cref="SchemaMigrationChecksumException">A recorded checksum does not match the supplied script.</exception>
    public async Task MigrateAsync(
        string schemaName,
        IReadOnlyList<SchemaMigration> migrations,
        CancellationToken cancellationToken)
    {
        var name = SqlText.NormalizeSchemaName(schemaName);
        var ordered = OrderMigrations(migrations);
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sessionLock = ordered.Any(migration => !migration.Transactional);
        if (sessionLock)
        {
            await _dialect.AcquireSchemaSessionLockAsync(connection, name, _options.LockTimeout, cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            await MigrateOwnedAsync(connection, name, ordered, sessionLock, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (sessionLock)
            {
                await _dialect.ReleaseSchemaSessionLockAsync(connection, name, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Applies pending migrations on <paramref name="connection"/> and <paramref name="transaction"/>.
    /// The caller owns the connection and the transaction. This method does not open, close, commit, or roll back.
    /// </summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="transaction">Caller transaction that will hold the schema lock.</param>
    /// <param name="schemaName">Logical schema name.</param>
    /// <param name="migrations">Migrations to consider.</param>
    /// <param name="cancellationToken">Token that cancels a command.</param>
    /// <returns>A task that completes when pending transactional migrations have been applied.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="InvalidOperationException">A pending migration has <see cref="SchemaMigration.Transactional"/> set to false.</exception>
    /// <exception cref="SchemaMigrationChecksumException">A recorded checksum does not match the supplied script.</exception>
    public async Task MigrateAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        IEnumerable<SchemaMigration> migrations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        var name = SqlText.NormalizeSchemaName(schemaName);
        var ordered = OrderMigrations(migrations);
        await _dialect.AcquireSchemaLockAsync(connection, transaction, name, _options.LockTimeout, cancellationToken)
            .ConfigureAwait(false);
        await EnsureHistoryAsync(connection, transaction, name, ordered, cancellationToken).ConfigureAwait(false);
        var applied = await ReadHistoryAsync(connection, transaction, name, cancellationToken).ConfigureAwait(false);
        VerifyChecksums(name, ordered, applied);
        foreach (var migration in ordered)
        {
            if (applied.ContainsKey(migration.Version))
            {
                continue;
            }

            if (!migration.Transactional)
            {
                throw new InvalidOperationException(
                    $"Migration {migration.Version} is not transactional and cannot run on a caller transaction.");
            }

            await ApplyMigrationAsync(connection, transaction, name, migration, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Returns migrations that are not yet recorded, without mutating the database.
    /// </summary>
    /// <param name="schemaName">Logical schema name.</param>
    /// <param name="migrations">Migrations to consider.</param>
    /// <param name="cancellationToken">Token that cancels a command.</param>
    /// <returns>Pending migrations in version order.</returns>
    /// <exception cref="SchemaMigrationChecksumException">A recorded checksum does not match the supplied script.</exception>
    public async Task<IReadOnlyList<PendingSchemaMigration>> GetPendingMigrationsAsync(
        string schemaName,
        IEnumerable<SchemaMigration> migrations,
        CancellationToken cancellationToken)
    {
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await GetPendingMigrationsAsync(connection, transaction: null, schemaName, migrations, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Returns migrations that are not yet recorded, without mutating the database.
    /// </summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="transaction">Optional transaction.</param>
    /// <param name="schemaName">Logical schema name.</param>
    /// <param name="migrations">Migrations to consider.</param>
    /// <param name="cancellationToken">Token that cancels a command.</param>
    /// <returns>Pending migrations in version order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    /// <exception cref="SchemaMigrationChecksumException">A recorded checksum does not match the supplied script.</exception>
    public async Task<IReadOnlyList<PendingSchemaMigration>> GetPendingMigrationsAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string schemaName,
        IEnumerable<SchemaMigration> migrations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var name = SqlText.NormalizeSchemaName(schemaName);
        var ordered = OrderMigrations(migrations);
        var applied = await ReadAppliedWithoutCreateAsync(connection, transaction, name, cancellationToken)
            .ConfigureAwait(false);
        VerifyChecksums(name, ordered, applied.History);
        var pending = new List<PendingSchemaMigration>();
        foreach (var migration in ordered)
        {
            if (applied.History.ContainsKey(migration.Version) || migration.Version <= applied.LegacyVersion)
            {
                continue;
            }

            pending.Add(new PendingSchemaMigration(migration.Version, migration.Name, migration.Checksum));
        }

        return pending;
    }

    private async Task MigrateOwnedAsync(
        DbConnection connection,
        string schemaName,
        SchemaMigration[] ordered,
        bool sessionLock,
        CancellationToken cancellationToken)
    {
        DbTransaction? transaction = null;
        if (!sessionLock)
        {
            transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken).ConfigureAwait(false);
            await _dialect.AcquireSchemaLockAsync(connection, transaction, schemaName, _options.LockTimeout, cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            if (sessionLock)
            {
                transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken).ConfigureAwait(false);
            }

            await EnsureHistoryAsync(connection, transaction!, schemaName, ordered, cancellationToken).ConfigureAwait(false);
            var applied = await ReadHistoryAsync(connection, transaction!, schemaName, cancellationToken).ConfigureAwait(false);
            VerifyChecksums(schemaName, ordered, applied);

            foreach (var migration in ordered)
            {
                if (applied.ContainsKey(migration.Version))
                {
                    continue;
                }

                if (migration.Transactional)
                {
                    if (transaction is null)
                    {
                        transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    await ApplyMigrationAsync(connection, transaction, schemaName, migration, cancellationToken)
                        .ConfigureAwait(false);
                    if (sessionLock)
                    {
                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                        await transaction.DisposeAsync().ConfigureAwait(false);
                        transaction = null;
                    }
                }
                else
                {
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                        await transaction.DisposeAsync().ConfigureAwait(false);
                        transaction = null;
                    }

                    await ExecuteBatchesAsync(connection, transaction: null, migration, cancellationToken)
                        .ConfigureAwait(false);
                    transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
                        .ConfigureAwait(false);
                    await RecordMigrationAsync(connection, transaction, schemaName, migration, cancellationToken)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    await transaction.DisposeAsync().ConfigureAwait(false);
                    transaction = null;
                }
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task EnsureHistoryAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        SchemaMigration[] ordered,
        CancellationToken cancellationToken)
    {
        await _store.EnsureCreatedAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        await SqlCommands.ExecuteAsync(
            connection,
            _dialect.BindTransaction(transaction),
            _dialect.BuildEnsureSchemaMigrationTableSql(_options.HistoryTableName),
            null,
            cancellationToken).ConfigureAwait(false);

        var history = await ReadHistoryAsync(connection, transaction, schemaName, cancellationToken).ConfigureAwait(false);
        if (history.Count > 0)
        {
            return;
        }

        var legacy = await _store.GetVersionAsync(connection, transaction, schemaName, cancellationToken).ConfigureAwait(false);
        if (legacy <= 0)
        {
            return;
        }

        foreach (var migration in ordered)
        {
            if (migration.Version > legacy)
            {
                continue;
            }

            await InsertHistoryAsync(connection, transaction, schemaName, migration, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ApplyMigrationAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        SchemaMigration migration,
        CancellationToken cancellationToken)
    {
        await ExecuteBatchesAsync(connection, transaction, migration, cancellationToken).ConfigureAwait(false);
        await RecordMigrationAsync(connection, transaction, schemaName, migration, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteBatchesAsync(
        DbConnection connection,
        DbTransaction? transaction,
        SchemaMigration migration,
        CancellationToken cancellationToken)
    {
        foreach (var batch in _dialect.SplitBatches(migration.Sql))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = _dialect.BindTransaction(transaction);
            command.CommandText = batch;
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RecordMigrationAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        SchemaMigration migration,
        CancellationToken cancellationToken)
    {
        await InsertHistoryAsync(connection, transaction, schemaName, migration, cancellationToken).ConfigureAwait(false);
        await _store.SetVersionAsync(connection, transaction, schemaName, migration.Version, cancellationToken)
            .ConfigureAwait(false);
    }

    private Task InsertHistoryAsync(
        DbConnection connection,
        DbTransaction transaction,
        string schemaName,
        SchemaMigration migration,
        CancellationToken cancellationToken) =>
        SqlCommands.ExecuteAsync(
            connection,
            _dialect.BindTransaction(transaction),
            _dialect.BuildInsertSchemaMigrationSql(_options.HistoryTableName),
            [
                new KeyValuePair<string, object?>("SchemaName", schemaName),
                new KeyValuePair<string, object?>("Version", migration.Version),
                new KeyValuePair<string, object?>("Name", migration.Name ?? migration.Version.ToString()),
                new KeyValuePair<string, object?>("Checksum", migration.Checksum),
            ],
            cancellationToken);

    private async Task<Dictionary<int, string>> ReadHistoryAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string schemaName,
        CancellationToken cancellationToken)
    {
        var rows = new Dictionary<int, string>();
        await using var command = SqlCommands.Create(
            connection,
            _dialect.BindTransaction(transaction),
            _dialect.BuildGetSchemaMigrationsSql(_options.HistoryTableName),
            [new KeyValuePair<string, object?>("SchemaName", schemaName)]);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows[Convert.ToInt32(reader.GetValue(0))] = Convert.ToString(reader.GetValue(2)) ?? "";
        }

        return rows;
    }

    private async Task<(Dictionary<int, string> History, int LegacyVersion)> ReadAppliedWithoutCreateAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string schemaName,
        CancellationToken cancellationToken)
    {
        var history = new Dictionary<int, string>();
        var historyExists = await SqlCommands.ExecuteScalarAsync<int>(
            connection,
            _dialect.BindTransaction(transaction),
            _dialect.BuildSchemaMigrationTableExistsSql(_options.HistoryTableName),
            null,
            cancellationToken).ConfigureAwait(false);
        if (historyExists == 1)
        {
            history = await ReadHistoryAsync(connection, transaction, schemaName, cancellationToken).ConfigureAwait(false);
        }

        var legacy = 0;
        var versionExists = await SqlCommands.ExecuteScalarAsync<int>(
            connection,
            _dialect.BindTransaction(transaction),
            _dialect.BuildSchemaVersionTableExistsSql(),
            null,
            cancellationToken).ConfigureAwait(false);
        if (versionExists == 1)
        {
            var version = await SqlCommands.ExecuteScalarAsync<int?>(
                connection,
                _dialect.BindTransaction(transaction),
                _dialect.BuildGetSchemaVersionSql(),
                [new KeyValuePair<string, object?>("SchemaName", schemaName)],
                cancellationToken).ConfigureAwait(false);
            legacy = version ?? 0;
        }

        return (history, history.Count == 0 ? legacy : 0);
    }

    private static void VerifyChecksums(
        string schemaName,
        SchemaMigration[] ordered,
        Dictionary<int, string> applied)
    {
        foreach (var migration in ordered)
        {
            if (!applied.TryGetValue(migration.Version, out var recorded))
            {
                continue;
            }

            if (!string.Equals(recorded, migration.Checksum, StringComparison.OrdinalIgnoreCase))
            {
                throw new SchemaMigrationChecksumException(schemaName, migration.Version, recorded, migration.Checksum);
            }
        }
    }

    private static SchemaMigration[] OrderMigrations(IEnumerable<SchemaMigration> migrations)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        var ordered = migrations.OrderBy(migration => migration.Version).ToArray();
        for (var index = 1; index < ordered.Length; index++)
        {
            if (ordered[index].Version == ordered[index - 1].Version)
            {
                throw new ArgumentException(
                    $"Two migrations use version {ordered[index].Version}.",
                    nameof(migrations));
            }
        }

        return ordered;
    }
}

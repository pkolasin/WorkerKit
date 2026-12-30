using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using WorkerKit.Abstractions.Instances;
using WorkerKit.Abstractions.Queues;

namespace WorkerKit.Sql.Queues;

/// <summary>
/// Durable <see cref="IWorkQueue{T}"/> stored in SQL Server, PostgreSQL, or SQLite.
/// SQLite is a single-node local-disk queue. Do not share one SQLite file across replicas on network storage.
/// </summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed class SqlWorkQueue<T> : IWorkQueue<T>, IWorkQueueWriter<T>, IQueuePendingSource
{
    private readonly IWorkerKitSqlDialect _dialect;
    private readonly IWorkItemSerializer<T> _serializer;
    private readonly SqlQueueOptions _options;
    private readonly TimeProvider _time;
    private readonly string _connectionString;
    /// <summary>Maximum worker id length: 400 characters of <c>leased_by</c> minus '#' and a 32-character guid.</summary>
    internal const int MaxWorkerIdLength = 400 - 1 - 32;

    private readonly string _workerId;
    private readonly string _table;
    private readonly WorkLeaseSql _lease;
    private readonly string _claimSql;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly object _pendingGate = new();
    private bool _schemaReady;
    private long? _pendingCache;
    private DateTimeOffset _pendingCachedAt = DateTimeOffset.MinValue;

    /// <summary>Creates a SQL queue that opens connections through <paramref name="dialect"/>.</summary>
    /// <param name="dialect">Provider dialect used to quote identifiers, claim rows, and open connections.</param>
    /// <param name="serializer">AOT-safe payload serializer.</param>
    /// <param name="options">Queue table, names, and connection overrides.</param>
    /// <param name="data">Host <c>Data</c> options used when the queue has no connection override.</param>
    /// <param name="instance">Instance directories used to resolve <see cref="SqlQueueOptions.SqliteDatabasePath"/>.</param>
    /// <param name="time">Clock for delays, leases, cache expiry, and prune cutoffs. Null uses <see cref="TimeProvider.System"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dialect"/>, <paramref name="serializer"/>, or <paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException">The options are invalid for the selected provider.</exception>
    public SqlWorkQueue(
        IWorkerKitSqlDialect dialect,
        IWorkItemSerializer<T> serializer,
        SqlQueueOptions options,
        IOptionsMonitor<DataOptions>? data = null,
        IInstanceContext? instance = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(serializer);
        ArgumentNullException.ThrowIfNull(options);
        Validate(dialect, options);
        _dialect = dialect;
        _serializer = serializer;
        _options = Clone(options);
        _time = time ?? TimeProvider.System;
        _connectionString = ResolveConnectionString(_options, dialect, data, instance);
        _workerId = ResolveWorkerId(_options, instance);
        if (_workerId.Length > MaxWorkerIdLength)
        {
            throw new ArgumentException(
                $"SqlQueueOptions.WorkerId must be at most {MaxWorkerIdLength} characters so the lease id '{{workerId}}#{{guid}}' fits leased_by (NVARCHAR(400)).",
                nameof(options));
        }
        _table = dialect.QuoteIdentifier(SqlQueueSchema.QualifiedTable(_options));
        _lease = SqlQueueSchema.CreateLease(dialect, _options);
        _claimSql = dialect.BuildClaimSql(_lease);
    }

    /// <summary>Options copied at construction.</summary>
    public SqlQueueOptions Options => _options;

    /// <inheritdoc />
    public string Name => _options.QueueName;

    /// <inheritdoc />
    /// <remarks>Returns the last cached count. This getter does not open a connection.</remarks>
    public long? PendingCount
    {
        get
        {
            lock (_pendingGate)
            {
                return _pendingCache;
            }
        }
    }

    /// <summary>Applies queue migrations when they have not already run.</summary>
    /// <param name="cancellationToken">Token that cancels migration.</param>
    /// <returns>A task that completes when the queue schema is present.</returns>
    public async Task EnsureSchemaAsync(CancellationToken cancellationToken = default)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_schemaReady)
            {
                return;
            }

            var factory = new DirectConnectionFactory(this);
            var runner = new SchemaMigrationRunner(
                _dialect,
                new SchemaVersionStore(_dialect),
                factory,
                new SchemaMigrationOptions { HistoryTableName = SqlQueueSchema.QualifiedHistoryTable(_options) });
            await runner.MigrateAsync(
                    SqlQueueSchema.MigrationSchemaName,
                    [SqlQueueSchema.CreateMigration(_dialect, _options)],
                    cancellationToken)
                .ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<string> EnqueueAsync(
        T payload,
        WorkItemEnqueueOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var ids = await EnqueueBatchAsync([(payload, options)], cancellationToken).ConfigureAwait(false);
        return ids[0];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> EnqueueBatchAsync(
        IReadOnlyList<(T Payload, WorkItemEnqueueOptions? Options)> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        if (items.Count == 0)
        {
            return [];
        }

        var ids = new string[items.Count];
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            if (_options.MaxPendingItems is { } maxPending)
            {
                var activeSql = $"""
                    SELECT COUNT(*)
                    FROM {_table}
                    WHERE {Col("queue_name")} = @QueueName
                      AND {Col("status")} IN ('pending', 'processing');
                    """;
                var activeObj = await SqlCommands.ExecuteScalarAsync(
                        connection,
                        _dialect.BindTransaction(transaction),
                        activeSql,
                        [new KeyValuePair<string, object?>("QueueName", _options.QueueName)],
                        cancellationToken)
                    .ConfigureAwait(false);
                var active = activeObj is null or DBNull ? 0L : Convert.ToInt64(activeObj, CultureInfo.InvariantCulture);
                if (active + items.Count > maxPending)
                {
                    throw new WorkQueueFullException(_options.QueueName, maxPending);
                }
            }

            for (var index = 0; index < items.Count; index++)
            {
                ids[index] = await InsertOneAsync(connection, transaction, items[index].Payload, items[index].Options, cancellationToken)
                    .ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        InvalidatePending();
        return ids;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItem<T>>> ClaimAsync(int max, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        if (max < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "Claim max must be at least 1.");
        }

        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var leaseUntil = _time.GetUtcNow() + leaseDuration;
        var leaseId = CreateLeaseId();
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        var claimed = new List<WorkItem<T>>();
        try
        {
            await using var command = SqlCommands.Create(
                connection,
                _dialect.BindTransaction(transaction),
                _claimSql,
                [
                    new KeyValuePair<string, object?>("Max", max),
                    new KeyValuePair<string, object?>("LeaseUntil", SqlQueueTime.Bind(_dialect, leaseUntil)),
                    new KeyValuePair<string, object?>("Worker", leaseId),
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                ]);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                claimed.Add(ReadClaimed(reader) with { LeaseId = leaseId });
            }

            await reader.DisposeAsync().ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        InvalidatePending();
        return claimed;
    }

    /// <inheritdoc />
    public async Task CompleteAsync(WorkItem<T> item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var now = SqlQueueTime.Bind(_dialect, _time.GetUtcNow());
        string sql;
        if (_options.DeleteOnComplete)
        {
            sql = $"""
                DELETE FROM {_table}
                WHERE {Col("id")} = @Id
                  AND {Col("queue_name")} = @QueueName
                  AND {Col("leased_by")} = @Worker
                  AND {Col("attempt")} = @Attempt;
                """;
        }
        else
        {
            sql = $"""
                UPDATE {_table}
                SET {Col("status")} = 'completed',
                    {Col("completed_at")} = @Now,
                    {Col("lease_until")} = NULL,
                    {Col("leased_by")} = NULL
                WHERE {Col("id")} = @Id
                  AND {Col("queue_name")} = @QueueName
                  AND {Col("leased_by")} = @Worker
                  AND {Col("attempt")} = @Attempt;
                """;
        }

        var changed = await ExecuteFencedAsync(sql, item, [new KeyValuePair<string, object?>("Now", now)], cancellationToken)
            .ConfigureAwait(false);
        if (changed == 0 && !await ExistsAsync(item.Id, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        if (changed == 0)
        {
            throw Stale(item.Id);
        }

        InvalidatePending();
    }

    /// <inheritdoc />
    public Task ReleaseAsync(WorkItem<T> item, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseCoreAsync(item, delay, returnAttempt: false, cancellationToken);

    /// <inheritdoc />
    public Task ReturnUnprocessedAsync(WorkItem<T> item, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseCoreAsync(item, delay, returnAttempt: true, cancellationToken);

    private async Task ReleaseCoreAsync(WorkItem<T> item, TimeSpan? delay, bool returnAttempt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var wait = delay is { } value && value > TimeSpan.Zero ? value : TimeSpan.Zero;
        // Without a delay the item is available now on the database clock; see InsertOneAsync.
        var availableAt = wait == TimeSpan.Zero ? _dialect.UtcNowExpression : "@AvailableAt";
        var available = SqlQueueTime.Bind(_dialect, _time.GetUtcNow() + wait);
        var attemptAssignment = returnAttempt ? AttemptReturnAssignment() : "";
        var sql = $"""
            UPDATE {_table}
            SET {Col("status")} = 'pending',
                {Col("available_at")} = {availableAt},{attemptAssignment}
                {Col("lease_until")} = NULL,
                {Col("leased_by")} = NULL
            WHERE {Col("id")} = @Id
              AND {Col("queue_name")} = @QueueName
              AND {Col("leased_by")} = @Worker
              AND {Col("attempt")} = @Attempt;
            """;
        var changed = await ExecuteFencedAsync(
                sql,
                item,
                [new KeyValuePair<string, object?>("AvailableAt", available)],
                cancellationToken)
            .ConfigureAwait(false);
        if (changed == 0)
        {
            throw Stale(item.Id);
        }

        InvalidatePending();
    }

    /// <inheritdoc />
    public async Task CompleteBatchAsync(IReadOnlyList<WorkItem<T>> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var now = SqlQueueTime.Bind(_dialect, _time.GetUtcNow());
        var sql = _options.DeleteOnComplete
            ? $"""
                DELETE FROM {_table}
                WHERE {Col("id")} = @Id
                  AND {Col("queue_name")} = @QueueName
                  AND {Col("leased_by")} = @Worker
                  AND {Col("attempt")} = @Attempt;
                """
            : $"""
                UPDATE {_table}
                SET {Col("status")} = 'completed',
                    {Col("completed_at")} = @Now,
                    {Col("lease_until")} = NULL,
                    {Col("leased_by")} = NULL
                WHERE {Col("id")} = @Id
                  AND {Col("queue_name")} = @QueueName
                  AND {Col("leased_by")} = @Worker
                  AND {Col("attempt")} = @Attempt;
                """;
        var existsSql = $"""
            SELECT 1
            FROM {_table}
            WHERE {Col("id")} = @Id
              AND {Col("queue_name")} = @QueueName;
            """;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var tx = _dialect.BindTransaction(transaction);
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i] ?? throw new ArgumentException("Batch items must not contain null.", nameof(items));
                var changed = await SqlCommands.ExecuteAsync(
                        connection,
                        tx,
                        sql,
                        [
                            new KeyValuePair<string, object?>("Id", item.Id),
                            new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                            new KeyValuePair<string, object?>("Worker", FenceValue(item)),
                            new KeyValuePair<string, object?>("Attempt", item.Attempt),
                            new KeyValuePair<string, object?>("Now", now),
                        ],
                        cancellationToken)
                    .ConfigureAwait(false);
                if (changed == 0)
                {
                    var exists = await SqlCommands.ExecuteScalarAsync(
                            connection,
                            tx,
                            existsSql,
                            [
                                new KeyValuePair<string, object?>("Id", item.Id),
                                new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                            ],
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (exists is not null)
                    {
                        throw Stale(item.Id);
                    }
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        InvalidatePending();
    }

    /// <inheritdoc />
    public Task ReleaseBatchAsync(IReadOnlyList<WorkItem<T>> items, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseBatchCoreAsync(items, delay, returnAttempt: false, cancellationToken);

    /// <inheritdoc />
    public Task ReturnUnprocessedBatchAsync(IReadOnlyList<WorkItem<T>> items, TimeSpan? delay, CancellationToken cancellationToken) =>
        ReleaseBatchCoreAsync(items, delay, returnAttempt: true, cancellationToken);

    private async Task ReleaseBatchCoreAsync(IReadOnlyList<WorkItem<T>> items, TimeSpan? delay, bool returnAttempt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var wait = delay is { } value && value > TimeSpan.Zero ? value : TimeSpan.Zero;
        var availableAt = wait == TimeSpan.Zero ? _dialect.UtcNowExpression : "@AvailableAt";
        var available = SqlQueueTime.Bind(_dialect, _time.GetUtcNow() + wait);
        var attemptAssignment = returnAttempt ? AttemptReturnAssignment() : "";
        var sql = $"""
            UPDATE {_table}
            SET {Col("status")} = 'pending',
                {Col("available_at")} = {availableAt},{attemptAssignment}
                {Col("lease_until")} = NULL,
                {Col("leased_by")} = NULL
            WHERE {Col("id")} = @Id
              AND {Col("queue_name")} = @QueueName
              AND {Col("leased_by")} = @Worker
              AND {Col("attempt")} = @Attempt;
            """;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var tx = _dialect.BindTransaction(transaction);
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i] ?? throw new ArgumentException("Batch items must not contain null.", nameof(items));
                var changed = await SqlCommands.ExecuteAsync(
                        connection,
                        tx,
                        sql,
                        [
                            new KeyValuePair<string, object?>("Id", item.Id),
                            new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                            new KeyValuePair<string, object?>("Worker", FenceValue(item)),
                            new KeyValuePair<string, object?>("Attempt", item.Attempt),
                            new KeyValuePair<string, object?>("AvailableAt", available),
                        ],
                        cancellationToken)
                    .ConfigureAwait(false);
                if (changed == 0)
                {
                    throw Stale(item.Id);
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        InvalidatePending();
    }

    /// <inheritdoc />
    public async Task FailAsync(WorkItem<T> item, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"""
            UPDATE {_table}
            SET {Col("status")} = 'dead',
                {Col("failed_at")} = @FailedAt,
                {Col("failure_reason")} = @Reason,
                {Col("lease_until")} = NULL,
                {Col("leased_by")} = NULL
            WHERE {Col("id")} = @Id
              AND {Col("queue_name")} = @QueueName
              AND {Col("leased_by")} = @Worker
              AND {Col("attempt")} = @Attempt;
            """;
        var changed = await ExecuteFencedAsync(
                sql,
                item,
                [
                    new KeyValuePair<string, object?>("FailedAt", SqlQueueTime.Bind(_dialect, _time.GetUtcNow())),
                    new KeyValuePair<string, object?>("Reason", reason),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        if (changed == 0)
        {
            throw Stale(item.Id);
        }

        InvalidatePending();
    }

    private const int RenewLeaseBatchChunkSize = 200;

    /// <inheritdoc />
    public bool SupportsLeaseRenewal => true;

    /// <inheritdoc />
    public async Task<DateTimeOffset?> RenewLeaseAsync(WorkItem<T> item, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var until = _time.GetUtcNow() + leaseDuration;
        var sql = $"""
            UPDATE {_table}
            SET {Col("lease_until")} = @LeaseUntil
            WHERE {Col("id")} = @Id
              AND {Col("queue_name")} = @QueueName
              AND {Col("leased_by")} = @Worker
              AND {Col("attempt")} = @Attempt
              AND {Col("lease_until")} IS NOT NULL
              AND {Col("lease_until")} >= @Now;
            """;
        var changed = await ExecuteAsync(
                sql,
                [
                    new KeyValuePair<string, object?>("LeaseUntil", SqlQueueTime.Bind(_dialect, until)),
                    new KeyValuePair<string, object?>("Id", item.Id),
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                    new KeyValuePair<string, object?>("Worker", FenceValue(item)),
                    new KeyValuePair<string, object?>("Attempt", item.Attempt),
                    new KeyValuePair<string, object?>("Now", SqlQueueTime.Bind(_dialect, _time.GetUtcNow())),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        return changed == 0 ? null : until;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> RenewLeaseBatchAsync(
        IReadOnlyList<WorkItem<T>> items,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        if (items.Count == 0)
        {
            return new Dictionary<string, DateTimeOffset>(0, StringComparer.Ordinal);
        }

        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is null)
            {
                throw new ArgumentException("Batch items must not contain null.", nameof(items));
            }
        }

        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        DateTimeOffset until;
        try
        {
            until = now + leaseDuration;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), exception.Message);
        }

        var boundUntil = SqlQueueTime.Bind(_dialect, until);
        var boundNow = SqlQueueTime.Bind(_dialect, now);
        var renewed = new Dictionary<string, DateTimeOffset>(items.Count, StringComparer.Ordinal);

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var tx = _dialect.BindTransaction(transaction);
            for (var offset = 0; offset < items.Count; offset += RenewLeaseBatchChunkSize)
            {
                var count = Math.Min(RenewLeaseBatchChunkSize, items.Count - offset);
                var sql = BuildRenewLeaseBatchSql(_dialect, _table, count);
                var parameters = new List<KeyValuePair<string, object?>>(3 + (count * 3))
                {
                    new("LeaseUntil", boundUntil),
                    new("QueueName", _options.QueueName),
                    new("Now", boundNow),
                };
                for (var i = 0; i < count; i++)
                {
                    var item = items[offset + i];
                    parameters.Add(new($"Id{i}", item.Id));
                    parameters.Add(new($"Att{i}", item.Attempt));
                    parameters.Add(new($"Lease{i}", FenceValue(item)));
                }

                var updatedIds = await SqlCommands.QueryScalarsAsync<string>(
                        connection,
                        tx,
                        sql,
                        parameters,
                        cancellationToken)
                    .ConfigureAwait(false);
                for (var i = 0; i < updatedIds.Count; i++)
                {
                    renewed[updatedIds[i]] = until;
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        return renewed;
    }

    internal static string BuildRenewLeaseBatchSql(IWorkerKitSqlDialect dialect, string quotedTable, int count)
    {
        var idCol = dialect.QuoteIdentifier("id");
        var queueCol = dialect.QuoteIdentifier("queue_name");
        var leasedByCol = dialect.QuoteIdentifier("leased_by");
        var attemptCol = dialect.QuoteIdentifier("attempt");
        var leaseUntilCol = dialect.QuoteIdentifier("lease_until");

        var pairs = new string[count];
        for (var i = 0; i < count; i++)
        {
            pairs[i] = $"({idCol} = @Id{i} AND {attemptCol} = @Att{i} AND {leasedByCol} = @Lease{i})";
        }

        var itemPredicate = string.Join(" OR ", pairs);
        if (dialect.Provider == WorkerKitSqlProvider.SqlServer)
        {
            return $"""
                UPDATE {quotedTable}
                SET {leaseUntilCol} = @LeaseUntil
                OUTPUT INSERTED.{idCol}
                WHERE {queueCol} = @QueueName
                  AND {leaseUntilCol} IS NOT NULL
                  AND {leaseUntilCol} >= @Now
                  AND ({itemPredicate});
                """;
        }

        return $"""
            UPDATE {quotedTable}
            SET {leaseUntilCol} = @LeaseUntil
            WHERE {queueCol} = @QueueName
              AND {leaseUntilCol} IS NOT NULL
              AND {leaseUntilCol} >= @Now
              AND ({itemPredicate})
            RETURNING {idCol};
            """;
    }

    /// <inheritdoc />
    public async Task<long?> GetPendingCountAsync(CancellationToken cancellationToken)
    {
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var stats = await GetStatsAsync(cancellationToken).ConfigureAwait(false);
        return stats.Pending;
    }

    /// <summary>Reads pending, delayed, processing, dead-letter, and completed counts for this queue name.</summary>
    /// <param name="cancellationToken">Token that cancels the query.</param>
    /// <returns>The current stats.</returns>
    public async Task<SqlQueueStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var now = _dialect.UtcNowExpression;
        var sql = $"""
            SELECT
                SUM(CASE WHEN {Col("status")} IN ('pending', 'processing') AND {Col("available_at")} <= {now} AND ({Col("lease_until")} IS NULL OR {Col("lease_until")} < {now}) THEN 1 ELSE 0 END) AS {Alias("Pending")},
                SUM(CASE WHEN {Col("status")} = 'pending' AND {Col("available_at")} > {now} THEN 1 ELSE 0 END) AS {Alias("Delayed")},
                SUM(CASE WHEN {Col("status")} = 'processing' AND {Col("lease_until")} IS NOT NULL AND {Col("lease_until")} >= {now} THEN 1 ELSE 0 END) AS {Alias("Processing")},
                SUM(CASE WHEN {Col("status")} = 'dead' THEN 1 ELSE 0 END) AS {Alias("DeadLettered")},
                SUM(CASE WHEN {Col("status")} = 'completed' THEN 1 ELSE 0 END) AS {Alias("Completed")}
            FROM {_table}
            WHERE {Col("queue_name")} = @QueueName;
            """;
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = SqlCommands.Create(
            connection,
            transaction: null,
            sql,
            [new KeyValuePair<string, object?>("QueueName", _options.QueueName)]);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var stats = new SqlQueueStats(
            ReadInt64(reader, 0),
            ReadInt64(reader, 1),
            ReadInt64(reader, 2),
            ReadInt64(reader, 3),
            ReadInt64(reader, 4));
        lock (_pendingGate)
        {
            _pendingCache = stats.Pending;
            _pendingCachedAt = _time.GetUtcNow();
        }

        return stats;
    }

    /// <summary>Returns up to <paramref name="limit"/> dead-letter rows, newest first.</summary>
    /// <param name="limit">Maximum rows. Must be at least 1.</param>
    /// <param name="cancellationToken">Token that cancels the query.</param>
    /// <returns>The dead letters.</returns>
    public async Task<IReadOnlyList<SqlQueueDeadLetter<T>>> GetDeadLettersAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Dead-letter limit must be at least 1.");
        }

        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"""
            SELECT {Col("id")}, {Col("payload")}, {Col("headers")}, {Col("attempt")}, {Col("partition_key")}, {Col("failure_reason")}, {Col("failed_at")}
            FROM {_table}
            WHERE {Col("queue_name")} = @QueueName
              AND {Col("status")} = 'dead'
            ORDER BY {Col("failed_at")} DESC, {Col("id")} DESC
            LIMIT @Limit;
            """;
        if (_dialect.Provider == WorkerKitSqlProvider.SqlServer)
        {
            sql = $"""
                SELECT TOP (@Limit) {Col("id")}, {Col("payload")}, {Col("headers")}, {Col("attempt")}, {Col("partition_key")}, {Col("failure_reason")}, {Col("failed_at")}
                FROM {_table}
                WHERE {Col("queue_name")} = @QueueName
                  AND {Col("status")} = 'dead'
                ORDER BY {Col("failed_at")} DESC, {Col("id")} DESC;
                """;
        }

        var rows = new List<SqlQueueDeadLetter<T>>();
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = SqlCommands.Create(
            connection,
            transaction: null,
            sql,
            [
                new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                new KeyValuePair<string, object?>("Limit", limit),
            ]);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new SqlQueueDeadLetter<T>(
                reader.GetString(0),
                _serializer.Deserialize(reader.GetString(1)),
                Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? "" : reader.GetString(5),
                SqlQueueTime.Read(reader.GetValue(6)),
                ReadHeaders(reader.IsDBNull(2) ? null : reader.GetString(2))));
        }

        return rows;
    }

    /// <summary>Moves one dead-letter row back to pending.</summary>
    /// <param name="id">Dead-letter id.</param>
    /// <param name="cancellationToken">Token that cancels the update.</param>
    /// <returns>True when a dead-letter row was requeued.</returns>
    public async Task<bool> RequeueDeadLetterAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"""
            UPDATE {_table}
            SET {Col("status")} = 'pending',
                {Col("available_at")} = {_dialect.UtcNowExpression},
                {Col("attempt")} = 0,
                {Col("failed_at")} = NULL,
                {Col("failure_reason")} = NULL,
                {Col("lease_until")} = NULL,
                {Col("leased_by")} = NULL
            WHERE {Col("id")} = @Id
              AND {Col("queue_name")} = @QueueName
              AND {Col("status")} = 'dead';
            """;
        var changed = await ExecuteAsync(
                sql,
                [
                    new KeyValuePair<string, object?>("Id", id),
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        if (changed > 0)
        {
            InvalidatePending();
        }

        return changed > 0;
    }

    /// <summary>Moves every dead-letter row for this queue name back to pending.</summary>
    /// <param name="cancellationToken">Token that cancels the update.</param>
    /// <returns>The number of rows requeued.</returns>
    public async Task<int> RequeueAllDeadLettersAsync(CancellationToken cancellationToken = default)
    {
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"""
            UPDATE {_table}
            SET {Col("status")} = 'pending',
                {Col("available_at")} = {_dialect.UtcNowExpression},
                {Col("attempt")} = 0,
                {Col("failed_at")} = NULL,
                {Col("failure_reason")} = NULL,
                {Col("lease_until")} = NULL,
                {Col("leased_by")} = NULL
            WHERE {Col("queue_name")} = @QueueName
              AND {Col("status")} = 'dead';
            """;
        var changed = await ExecuteAsync(
                sql,
                [
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        if (changed > 0)
        {
            InvalidatePending();
        }

        return changed;
    }

    /// <summary>
    /// Deletes retained completed and dead-letter rows older than the given ages.
    /// Null uses <see cref="SqlQueueOptions.CompletedRetention"/> and <see cref="SqlQueueOptions.DeadLetterRetention"/>.
    /// This method does not start a background timer.
    /// </summary>
    /// <param name="completedOlderThan">Completed-row age. Null uses the options default.</param>
    /// <param name="deadLettersOlderThan">Dead-letter age. Null uses the options default.</param>
    /// <param name="cancellationToken">Token that cancels the deletes.</param>
    /// <returns>The deleted counts.</returns>
    public async Task<SqlQueuePruneResult> PruneAsync(
        TimeSpan? completedOlderThan = null,
        TimeSpan? deadLettersOlderThan = null,
        CancellationToken cancellationToken = default)
    {
        await ReadyAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var completedCutoff = SqlQueueTime.Bind(_dialect, now - (completedOlderThan ?? _options.CompletedRetention));
        var deadCutoff = SqlQueueTime.Bind(_dialect, now - (deadLettersOlderThan ?? _options.DeadLetterRetention));
        var completedSql = $"""
            DELETE FROM {_table}
            WHERE {Col("queue_name")} = @QueueName
              AND {Col("status")} = 'completed'
              AND {Col("completed_at")} IS NOT NULL
              AND {Col("completed_at")} < @Cutoff;
            """;
        var deadSql = $"""
            DELETE FROM {_table}
            WHERE {Col("queue_name")} = @QueueName
              AND {Col("status")} = 'dead'
              AND {Col("failed_at")} IS NOT NULL
              AND {Col("failed_at")} < @Cutoff;
            """;
        var completed = await ExecuteAsync(
                completedSql,
                [
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                    new KeyValuePair<string, object?>("Cutoff", completedCutoff),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        var dead = await ExecuteAsync(
                deadSql,
                [
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                    new KeyValuePair<string, object?>("Cutoff", deadCutoff),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        return new SqlQueuePruneResult(completed, dead);
    }

    internal async Task RefreshPendingIfStaleAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        lock (_pendingGate)
        {
            if (_pendingCache is not null && now - _pendingCachedAt < _options.PendingCountCacheDuration)
            {
                return;
            }
        }

        await GetPendingCountAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ReadyAsync(CancellationToken cancellationToken)
    {
        if (_options.AutoMigrate)
        {
            await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string> InsertOneAsync(
        DbConnection connection,
        DbTransaction transaction,
        T payload,
        WorkItemEnqueueOptions? options,
        CancellationToken cancellationToken)
    {
        var dedup = string.IsNullOrWhiteSpace(options?.DeduplicationKey) ? null : options!.DeduplicationKey.Trim();
        if (dedup is not null)
        {
            var existing = await FindActiveDedupAsync(connection, transaction, dedup, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                return existing;
            }
        }

        var id = NewId();
        var now = _time.GetUtcNow();
        var delay = options?.Delay is { } wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        // An item without a delay is available now according to the database clock, which ClaimAsync compares against.
        // Writing the process clock instead can put available_at slightly ahead of the database clock (on Windows,
        // SQLite 'now' advances in ~15.6 ms steps while DateTimeOffset.UtcNow is precise), so an immediate claim
        // could miss the item. Delayed items stay relative to the injected TimeProvider.
        var availableAt = delay == TimeSpan.Zero ? _dialect.UtcNowExpression : "@AvailableAt";
        var headers = MergeHeaders(options?.Headers);
        var sql = $"""
            INSERT INTO {_table} (
                {Col("id")}, {Col("queue_name")}, {Col("status")}, {Col("payload")}, {Col("headers")},
                {Col("partition_key")}, {Col("deduplication_key")}, {Col("attempt")}, {Col("available_at")},
                {Col("lease_until")}, {Col("leased_by")}, {Col("created_at")})
            VALUES (
                @Id, @QueueName, 'pending', @Payload, @Headers,
                @PartitionKey, @DeduplicationKey, 0, {availableAt},
                NULL, NULL, @CreatedAt);
            """;
        try
        {
            await SqlCommands.ExecuteAsync(
                    connection,
                    _dialect.BindTransaction(transaction),
                    sql,
                    [
                        new KeyValuePair<string, object?>("Id", id),
                        new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                        new KeyValuePair<string, object?>("Payload", _serializer.Serialize(payload)),
                        new KeyValuePair<string, object?>("Headers", SerializeHeaders(headers)),
                        new KeyValuePair<string, object?>("PartitionKey", options?.PartitionKey),
                        new KeyValuePair<string, object?>("DeduplicationKey", dedup),
                        new KeyValuePair<string, object?>("AvailableAt", SqlQueueTime.Bind(_dialect, now + delay)),
                        new KeyValuePair<string, object?>("CreatedAt", SqlQueueTime.Bind(_dialect, now)),
                    ],
                    cancellationToken)
                .ConfigureAwait(false);
            return id;
        }
        catch (Exception exception) when (dedup is not null && _dialect.IsUniqueViolation(exception))
        {
            var existing = await FindActiveDedupAsync(connection, transaction, dedup, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                return existing;
            }

            throw;
        }
    }

    private async Task<string?> FindActiveDedupAsync(
        DbConnection connection,
        DbTransaction transaction,
        string dedup,
        CancellationToken cancellationToken)
    {
        var lockHint = _dialect.Provider == WorkerKitSqlProvider.SqlServer ? " WITH (UPDLOCK, HOLDLOCK)" : "";
        var forUpdate = _dialect.Provider == WorkerKitSqlProvider.PostgreSql ? " FOR UPDATE" : "";
        var sql = $"""
            SELECT {Col("id")}
            FROM {_table}{lockHint}
            WHERE {Col("queue_name")} = @QueueName
              AND {Col("deduplication_key")} = @DeduplicationKey
              AND {Col("status")} IN ('pending', 'processing'){forUpdate};
            """;
        var value = await SqlCommands.ExecuteScalarAsync(
                connection,
                _dialect.BindTransaction(transaction),
                sql,
                [
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                    new KeyValuePair<string, object?>("DeduplicationKey", dedup),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        return value as string ?? value?.ToString();
    }

    private WorkItem<T> ReadClaimed(DbDataReader reader)
    {
        var id = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
        var payload = _serializer.Deserialize(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "");
        var headers = reader.IsDBNull(2) ? null : ReadHeaders(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture));
        var attempt = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture);
        var leaseUntil = SqlQueueTime.Read(reader.GetValue(4));
        var partition = reader.IsDBNull(5) ? null : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture);
        return new WorkItem<T>(id, payload, attempt, leaseUntil, partition, headers);
    }

    private string AttemptReturnAssignment()
    {
        var attempt = Col("attempt");
        return $"\n                {attempt} = CASE WHEN {attempt} > 0 THEN {attempt} - 1 ELSE 0 END,";
    }

    /// <summary>
    /// A value that no lease id can equal. An item without <see cref="WorkItem{T}.LeaseId"/> is therefore stale.
    /// </summary>
    private const string NoLease = "";

    private string CreateLeaseId() => _workerId + "#" + Guid.NewGuid().ToString("n");

    private static string FenceValue(WorkItem<T> item) => item.LeaseId ?? NoLease;

    private async Task<int> ExecuteFencedAsync(
        string sql,
        WorkItem<T> item,
        IReadOnlyList<KeyValuePair<string, object?>> extra,
        CancellationToken cancellationToken)
    {
        var parameters = new List<KeyValuePair<string, object?>>
        {
            new("Id", item.Id),
            new("QueueName", _options.QueueName),
            new("Worker", FenceValue(item)),
            new("Attempt", item.Attempt),
        };
        parameters.AddRange(extra);
        return await ExecuteAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> ExecuteAsync(
        string sql,
        IReadOnlyList<KeyValuePair<string, object?>> parameters,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await _dialect.BeginWriteTransactionAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var changed = await SqlCommands.ExecuteAsync(
                    connection,
                    _dialect.BindTransaction(transaction),
                    sql,
                    parameters,
                    cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return changed;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<bool> ExistsAsync(string id, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT 1
            FROM {_table}
            WHERE {Col("id")} = @Id
              AND {Col("queue_name")} = @QueueName;
            """;
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var value = await SqlCommands.ExecuteScalarAsync(
                connection,
                transaction: null,
                sql,
                [
                    new KeyValuePair<string, object?>("Id", id),
                    new KeyValuePair<string, object?>("QueueName", _options.QueueName),
                ],
                cancellationToken)
            .ConfigureAwait(false);
        return value is not null;
    }

    private async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = _dialect.CreateConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _dialect.PrepareConnectionAsync(connection, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void InvalidatePending()
    {
        lock (_pendingGate)
        {
            _pendingCachedAt = DateTimeOffset.MinValue;
        }
    }

    private string Col(string name) => _dialect.QuoteIdentifier(name);

    private string Alias(string name) => _dialect.QuoteAlias(name);

    private static long ReadInt64(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0 : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static IReadOnlyDictionary<string, string>? MergeHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        Dictionary<string, string>? merged = null;
        if (headers is { Count: > 0 })
        {
            merged = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
        }

        var activity = Activity.Current;
        if (activity is not null && !string.IsNullOrWhiteSpace(activity.Id))
        {
            merged ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!merged.ContainsKey("traceparent"))
            {
                merged["traceparent"] = activity.Id;
            }

            if (!string.IsNullOrWhiteSpace(activity.TraceStateString) && !merged.ContainsKey("tracestate"))
            {
                merged["tracestate"] = activity.TraceStateString;
            }
        }

        return merged;
    }

    private static string? SerializeHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        var copy = headers as Dictionary<string, string> ?? new Dictionary<string, string>(headers, StringComparer.Ordinal);
        return JsonSerializer.Serialize(copy, SqlQueueJsonContext.Default.DictionaryStringString);
    }

    private static IReadOnlyDictionary<string, string>? ReadHeaders(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        return JsonSerializer.Deserialize(json, SqlQueueJsonContext.Default.DictionaryStringString);
    }

    private static string NewId() => SqlQueueUuid.NewId();

    private static InvalidOperationException Stale(string id) =>
        new($"Work item '{id}' lease is no longer current.");

    private static void Validate(IWorkerKitSqlDialect dialect, SqlQueueOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.QueueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.MigrationHistoryTableName);
        if (options.Provider is { } provider && provider != dialect.Provider)
        {
            throw new ArgumentException("SqlQueueOptions.Provider does not match the dialect.", nameof(options));
        }

        if (dialect.Provider == WorkerKitSqlProvider.Sqlite && !string.IsNullOrWhiteSpace(options.SchemaName))
        {
            throw new ArgumentException("SchemaName is not supported on SQLite.", nameof(options));
        }

        if (options.CompletedRetention < TimeSpan.Zero || options.DeadLetterRetention < TimeSpan.Zero)
        {
            throw new ArgumentException("Retention must not be negative.", nameof(options));
        }

        if (options.PendingCountCacheDuration < TimeSpan.Zero)
        {
            throw new ArgumentException("PendingCountCacheDuration must not be negative.", nameof(options));
        }

        if (options.MaxPendingItems is { } maxPending && maxPending <= 0)
        {
            throw new ArgumentException("MaxPendingItems must be greater than zero.", nameof(options));
        }
    }

    private static SqlQueueOptions Clone(SqlQueueOptions options) => new()
    {
        QueueName = options.QueueName.Trim(),
        TableName = options.TableName.Trim(),
        SchemaName = string.IsNullOrWhiteSpace(options.SchemaName) ? null : options.SchemaName.Trim(),
        MigrationHistoryTableName = options.MigrationHistoryTableName.Trim(),
        AutoMigrate = options.AutoMigrate,
        EnforcePartitionKeyOrdering = options.EnforcePartitionKeyOrdering,
        DeleteOnComplete = options.DeleteOnComplete,
        CompletedRetention = options.CompletedRetention,
        DeadLetterRetention = options.DeadLetterRetention,
        PendingCountCacheDuration = options.PendingCountCacheDuration,
        WorkerId = options.WorkerId,
        Provider = options.Provider,
        ConnectionString = options.ConnectionString,
        SqliteDatabasePath = options.SqliteDatabasePath,
        DegradedPendingCount = options.DegradedPendingCount,
        DegradedDeadLetterCount = options.DegradedDeadLetterCount,
        MaxPendingItems = options.MaxPendingItems,
    };

    private static string ResolveConnectionString(
        SqlQueueOptions options,
        IWorkerKitSqlDialect dialect,
        IOptionsMonitor<DataOptions>? data,
        IInstanceContext? instance)
    {
        if (!string.IsNullOrWhiteSpace(options.SqliteDatabasePath))
        {
            if (dialect.Provider != WorkerKitSqlProvider.Sqlite)
            {
                throw new ArgumentException("SqliteDatabasePath requires the SQLite dialect.", nameof(options));
            }

            var path = SqlQueuePaths.ResolveSqliteDatabasePath(options.SqliteDatabasePath, instance);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            return "Data Source=" + path;
        }

        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            return options.ConnectionString;
        }

        var configured = data?.CurrentValue.ConnectionString;
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "The SQL queue needs SqlQueueOptions.ConnectionString, SqlQueueOptions.SqliteDatabasePath, or Data:ConnectionString.");
        }

        return configured;
    }

    private static string ResolveWorkerId(SqlQueueOptions options, IInstanceContext? instance)
    {
        if (!string.IsNullOrWhiteSpace(options.WorkerId))
        {
            return options.WorkerId.Trim();
        }

        var instanceName = instance?.InstanceName ?? "default";
        return instanceName + ":" + Environment.MachineName + ":" + Environment.ProcessId + ":" + Guid.NewGuid().ToString("n")[..8];
    }

    private sealed class DirectConnectionFactory(SqlWorkQueue<T> queue) : IDbConnectionFactory
    {
        public async ValueTask<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
            await queue.OpenAsync(cancellationToken).ConfigureAwait(false);
    }
}

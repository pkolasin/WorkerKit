# WorkerKit.Sql

WorkerKit.Sql provides provider-neutral SQL helpers and a durable SQL work queue for a WorkerKit connector on SQL Server, PostgreSQL, or SQLite. The host does not reference a SQL client. Reference this package plus one provider package, then call `AddWorkerKitPostgreSql`, `AddWorkerKitSqlite`, or `AddWorkerKitSqlServer`.

`Data:Provider` is `SqlServer`, `PostgreSQL` (alias `Postgres`), or `Sqlite` (alias `SQLite`). The dialect and `IDbConnectionFactory` read that value when they are first resolved, not when `AddWorkerKitSql` runs. When exactly one dialect is registered and `Data:Provider` is unset, empty, or `None`, that dialect is selected. When several dialects are registered, `Data:Provider` selects one. A test can call `UseSetting("Data:Provider", ...)` after `ConfigureHost` and still select the provider. `Data:ConnectionString` is required to open a connection. `None` skips the database probe. `Custom` means the connector registers its own `IDbConnectionFactory`.

```csharp
builder.Services.AddWorkerKitPostgreSql();
```

```json
{
  "Data": {
    "Provider": "PostgreSQL",
    "ConnectionString": "Host=localhost;Database=register"
  }
}
```

WorkerKit.Sql, WorkerKit.Sql.PostgreSql, and WorkerKit.Sql.Sqlite are AOT-compatible with two caveats: queue payloads need a source-generated `JsonTypeInfo<T>`, and a Native AOT publish that uses bulk copy currently reports IL2078 at `BulkColumn<T>.ClrType`. See [Native AOT and trimming](https://github.com/pkolasin/WorkerKit/blob/main/doc/aot.md#sql). WorkerKit.Sql.SqlServer is not AOT-compatible, because it depends on Microsoft.Data.SqlClient.

## Dialect

`IWorkerKitSqlDialect` quotes identifiers. PostgreSQL and SQLite aliases are quoted because an unquoted alias is folded to lower case. List predicates are `column IN @values` on SQL Server, `column = ANY(@values)` on PostgreSQL, and `json_each` on SQLite. Raw-expression and `NOT IN` forms are also available. Boolean predicates bind a `bool` (`bit`, `boolean`, or SQLite integer). Do not embed `1`/`0` or `true`/`false`.

`CountExpression` casts `COUNT` to a 32-bit integer. `ListPredicate` quotes a column. `ListPredicateExpression` accepts a raw expression such as `RTRIM(code)`. `NotInPredicate` and `NotInPredicateExpression` are the negative forms. `GetErrorCode` returns the SQL Server or SQLite integer. `GetErrorCodeText` returns that integer as text, or the PostgreSQL SQLSTATE such as `40P01`.

Claim SQL takes available rows whose lease is null or expired. Candidate selection aliases the queue table as `target` on every provider. `WorkLeaseSql` can add `ExtraPredicate`, `ExtraAssignments`, `OrderBy`, status-column filters, nullable `AvailableAt`, a bound `LeaseUntilParameter`, same-worker reclaim, and returning aliases. SQL Server uses `READPAST` and `UPDLOCK` and returns rows with `OUTPUT`. PostgreSQL uses `FOR UPDATE SKIP LOCKED` and `RETURNING`. SQLite uses `UPDATE ... WHERE Id IN (SELECT ... LIMIT @Max) RETURNING`. SQLite is single-writer.

## SQL work queue

`SqlWorkQueue<T>` in `WorkerKit.Sql.Queues` is a durable `IWorkQueue<T>`, `IWorkQueueWriter<T>`, and `IQueuePendingSource`. Register a provider, then call `AddSqlWorkQueue<T>(jsonTypeInfo, configure)`. Payloads use `JsonWorkItemSerializer<T>` and a `JsonTypeInfo<T>` so Native AOT does not need reflection. Several logical queues share `worker_kit_queue_item` through `queue_name`. Claim SQL reuses `WorkLeaseSql` and reclaims expired `processing` rows together with `pending` rows. Complete, release, fail, and renew fence on id, queue name, worker, and attempt.

`SqliteDatabasePath` such as `queue.db` resolves under `{instance}/data`. A `Provider`, `ConnectionString`, or `SqliteDatabasePath` override opens connections directly and does not register a second `IDbConnectionFactory`, so `DataStoreHealthCheck` still sees one factory when `Data:Provider` is `None` or when the application database is PostgreSQL or SQL Server. SQLite is single-node local disk only. Do not put the file on shared network storage used by more than one replica.

`SqlQueueOptions.MaxPendingItems` (default `null`, unlimited) caps active (`pending` + `processing`) rows inside the enqueue transaction and throws `WorkQueueFullException` when the cap is exceeded. `SqlWorkQueue<T>` overrides `CompleteBatchAsync` and `ReleaseBatchAsync` so a batch is completed or released in one database transaction. `WorkQueueBatch.ClaimAsync` in `WorkerKit.Hosting` adds prefix partial acknowledgment over any `IWorkQueue<T>`.

`GetStatsAsync`, `GetDeadLettersAsync`, `RequeueDeadLetterAsync`, `RequeueAllDeadLettersAsync`, and `PruneAsync` are explicit. The queue does not start a background prune timer.

`WorkerKitInsert.InsertIfMissingAsync` inserts a row when its key is missing. Parameters are `IReadOnlyList<KeyValuePair<string, object?>>`. Enum values are bound as their underlying integer. PostgreSQL and SQLite use `ON CONFLICT DO NOTHING` and re-read the id. SQL Server inserts with `OUTPUT inserted.<id column>` and re-reads the id on errors 2601 or 2627. Inside a caller transaction, SQL Server uses `WHERE NOT EXISTS` with `UPDLOCK, HOLDLOCK`. `TryInsertIfMissingAsync` returns whether a row was inserted and does not require `IdColumn`.

## Bulk copy

`IWorkerKitBulkCopy` stages rows into a temporary table through `IWorkerKitBulkStageWriter`. SQL Server uses `SqlBulkCopy`. PostgreSQL uses binary `COPY`. SQLite uses a prepared `INSERT` loop. An empty row list does not touch the database. Caller transactions are honored: the copy never begins a nested transaction when one is supplied. `BulkInsertCountAsync` returns the inserted row count. `BulkUpsertMode.UpdateMatched` updates matched rows. `BulkUpsertReturningKeyIdsAsync` returns key and id pairs. `BulkColumn` can set SQL type, length, nullability, and stage primary-key columns. A bare variable-length `SqlType` such as `nvarchar`, `nchar`, `char`, `varbinary`, or `binary` requires `Length` or a `(...)` suffix. SQL Server also requires a length for bare `varchar`. `BulkCopyOptions` sets `KeepNulls`, `TableLock`, and command timeout. PostgreSQL binary `COPY` honors `SqlType` and `CommandTimeoutSeconds`.

## Schema migrations

`SchemaMigrationRunner` applies `SchemaMigration` scripts in version order and records each applied script in `worker_kit_schema_migration` with a SHA-256 checksum of the normalized SQL. A checksum mismatch throws `SchemaMigrationChecksumException`. A legacy `worker_kit_schema_version` row is backfilled into the history table. `GetPendingMigrationsAsync` lists pending scripts without mutating the database. `SchemaMigrationOptions` sets the history table name and lock timeout. `Transactional = false` runs a script outside a transaction in runner-owned mode. The caller-transaction overload does not open, close, or commit. SQL Server takes `sp_getapplock` and splits the script on a line whose trimmed text is `GO`. PostgreSQL takes `pg_advisory_xact_lock` and rejects `GO`. SQLite takes a `BEGIN IMMEDIATE` write transaction and rejects `GO`. The version table remains `worker_kit_schema_version`.

## Tests

Unit tests cover all three dialects and do not need Docker. SQLite end-to-end tests, including a concurrent edge-queue stress test, run in the default `dotnet test` suite. Integration tests use Testcontainers against `mcr.microsoft.com/mssql/server:2022-latest` and `postgres:17`. They are marked `Category=Integration` and skip unless `WORKERKIT_INTEGRATION` is `1`.

```bash
dotnet test WorkerKit.sln --nologo -warnaserror
```

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit

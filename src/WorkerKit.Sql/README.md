# WorkerKit.Sql

Provider-neutral SQL helpers for a WorkerKit connector. The host does not reference a SQL client. Reference this package plus one provider package, then call `AddWorkerKitPostgreSql`, `AddWorkerKitSqlite`, or `AddWorkerKitSqlServer`.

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

WorkerKit.Sql, WorkerKit.Sql.PostgreSql, and WorkerKit.Sql.Sqlite are AOT-compatible. WorkerKit.Sql.SqlServer is not, because it depends on Microsoft.Data.SqlClient.

## Dialect

`IWorkerKitSqlDialect` quotes identifiers. PostgreSQL and SQLite aliases are quoted because an unquoted alias is folded to lower case. List predicates are `column IN @values` on SQL Server, `column = ANY(@values)` on PostgreSQL, and `json_each` on SQLite. Boolean predicates bind a `bool` (`bit`, `boolean`, or SQLite integer). Do not embed `1`/`0` or `true`/`false`.

`CountExpression` casts `COUNT` to a 32-bit integer. Claim SQL takes available rows whose lease is null or expired. SQL Server uses `READPAST` and `UPDLOCK` and returns rows with `OUTPUT`. PostgreSQL uses `FOR UPDATE SKIP LOCKED` and `RETURNING`. SQLite uses `UPDATE ... WHERE Id IN (SELECT ... LIMIT @Max) RETURNING`. SQLite is single-writer.

`WorkerKitInsert.InsertIfMissingAsync` inserts a row when its key is missing. Parameters are `IReadOnlyList<KeyValuePair<string, object?>>`. Enum values are bound as their underlying integer. PostgreSQL and SQLite use `ON CONFLICT DO NOTHING` and re-read the id. SQL Server inserts with `OUTPUT inserted.<id column>` and re-reads the id on errors 2601 or 2627. Call the SQL Server path without a transaction.

## Bulk copy

`IWorkerKitBulkCopy` stages rows into a temporary table through `IWorkerKitBulkStageWriter`. SQL Server uses `SqlBulkCopy`. PostgreSQL uses binary `COPY`. SQLite uses a prepared `INSERT` loop. An empty row list does not touch the database.

## Schema migrations

`SchemaMigrationRunner` applies `SchemaMigration` scripts whose version is greater than the stored version. It does not downgrade. SQL Server takes `sp_getapplock` and splits the script on a line whose trimmed text is `GO`. PostgreSQL takes `pg_advisory_xact_lock` and rejects `GO`. SQLite takes a `BEGIN IMMEDIATE` write transaction and rejects `GO`. The version table is `worker_kit_schema_version`.

## Tests

Unit tests cover all three dialects and do not need Docker. SQLite end-to-end tests, including a concurrent edge-queue stress test, run in the default `dotnet test` suite. Integration tests use Testcontainers against `mcr.microsoft.com/mssql/server:2022-latest` and `postgres:17`. They are marked `Category=Integration` and skip unless `WORKERKIT_INTEGRATION` is `1`.

```bash
dotnet test WorkerKit.sln --nologo -warnaserror
```

Repository: https://github.com/pkolasin/WorkerKit

# WorkerKit.Sql.Sqlite

SQLite provider for WorkerKit.Sql. Call `AddWorkerKitSqlite` from the connector. The package is AOT-compatible and uses Microsoft.Data.Sqlite 10.0.16.

SQLite is single-writer. Use it for a local disk on one node or an edge connector. Do not put the database file on a shared network drive. Claim SQL aliases the queue table as `target`. Insert-if-missing and bulk upserts use `ON CONFLICT`.

`SqliteOptions` defaults:

- `EnableWal = true` (`PRAGMA journal_mode = WAL`)
- `SynchronousMode = "NORMAL"`
- `BusyTimeoutMs = 5000`
- `ForeignKeys = true`
- `SerializeInProcessWrites = true`

Each operation opens its own pooled connection. Write transactions start `BEGIN IMMEDIATE`. When `SerializeInProcessWrites` is true, writers take an in-process `SemaphoreSlim(1, 1)` so concurrent producers wait asynchronously. Readers still run concurrently in WAL mode. Multi-process access remains protected by WAL, `BEGIN IMMEDIATE`, and `busy_timeout`.

```csharp
builder.Services.AddWorkerKitSqlite();
```

Repository: https://github.com/pkolasin/WorkerKit

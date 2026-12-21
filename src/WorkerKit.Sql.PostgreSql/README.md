# WorkerKit.Sql.PostgreSql

PostgreSQL provider for WorkerKit.Sql. Call `AddWorkerKitPostgreSql` from the connector. The package is AOT-compatible and uses Npgsql 10.0.3.

`PostgreSqlOptions.Timezone` defaults to `UTC` and is applied when the connection string does not already set `Timezone`.

Claims use `FOR UPDATE SKIP LOCKED`. Schema migrations take `pg_advisory_xact_lock`. Bulk staging uses binary `COPY`.

```csharp
builder.Services.AddWorkerKitPostgreSql();
```

Repository: https://github.com/pkolasin/WorkerKit

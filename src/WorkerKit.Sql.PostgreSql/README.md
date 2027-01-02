# WorkerKit.Sql.PostgreSql

WorkerKit.Sql.PostgreSql is the PostgreSQL provider for WorkerKit.Sql, including the durable `SqlWorkQueue<T>`. Call `AddWorkerKitPostgreSql` from the connector. The package is [AOT-compatible](https://github.com/pkolasin/WorkerKit/blob/main/doc/aot.md#sql), including bulk copy, and uses Npgsql 10.0.3.

`PostgreSqlOptions.Timezone` defaults to `UTC` and is applied when the connection string does not already set `Timezone`.

Claims use `FOR UPDATE SKIP LOCKED` and alias the candidate table as `target`. Schema migrations take `pg_advisory_xact_lock`, or poll `pg_try_advisory_xact_lock` when `SchemaMigrationOptions.LockTimeout` is set. Bulk staging uses binary `COPY` and honors `BulkColumn.SqlType`, including `timestamptz`, `date`, `jsonb`, and `char(N)`. `GetErrorCodeText` returns the PostgreSQL SQLSTATE. Upserts use `ON CONFLICT DO NOTHING` or `DO UPDATE`.

```csharp
builder.Services.AddWorkerKitPostgreSql();
```

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit

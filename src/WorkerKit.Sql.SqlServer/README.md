# WorkerKit.Sql.SqlServer

WorkerKit.Sql.SqlServer is the SQL Server provider for WorkerKit.Sql, including the durable `SqlWorkQueue<T>`. Call `AddWorkerKitSqlServer` from the connector. This package is not AOT-compatible because it depends on Microsoft.Data.SqlClient 7.1.1.

Claims use `READPAST` and `UPDLOCK` and alias the candidate table as `target`. Insert-if-missing inside a caller transaction uses `WHERE NOT EXISTS` with `UPDLOCK, HOLDLOCK`. Schema migrations take `sp_getapplock`, honor `SchemaMigrationOptions.LockTimeout`, and split scripts on a `GO` line. Bulk staging uses `SqlBulkCopy`. Upserts use `MERGE`, and a caller transaction uses `SAVE TRANSACTION` around retryable steps.

```csharp
builder.Services.AddWorkerKitSqlServer();
```

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit

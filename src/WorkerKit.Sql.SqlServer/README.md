# WorkerKit.Sql.SqlServer

SQL Server provider for WorkerKit.Sql. Call `AddWorkerKitSqlServer` from the connector. This package is not AOT-compatible because it depends on Microsoft.Data.SqlClient 7.1.1.

Claims use `READPAST` and `UPDLOCK`. Schema migrations take `sp_getapplock` and split scripts on a `GO` line. Bulk staging uses `SqlBulkCopy`.

```csharp
builder.Services.AddWorkerKitSqlServer();
```

Repository: https://github.com/pkolasin/WorkerKit

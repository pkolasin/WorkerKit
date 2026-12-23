# VIES sample

EU VAT checks through the VIES SOAP service, plus a queue worker that looks numbers up in the background.

`ExampleHost` registers this sample. From the repository root:

```bash
dotnet run --project samples/ExampleHost -- check-vat --country-code DE --vat-number 123456789
dotnet run --project samples/ExampleHost -- vies enqueue DE123456789
dotnet run --project samples/ExampleHost -- vies stats
```

`Queue:vies-queue:Enabled` defaults to `false`, so `run` does not poll the queue until it is turned on. When the worker starts and `CountryCode` plus `VatNumber` are set, it enqueues that lookup with dedup key `{country}{number}` and header `source=startup`.

## Storage

`Queue:vies-queue:Storage` selects the queue. The default is `InMemory`.

| Storage | What it uses |
| --- | --- |
| `InMemory` | Process memory. A restart drops every item. |
| `Sqlite` | Local file `{instance}/data/vies-queue.db` through `WorkerKit.Sql.Sqlite` and `SqlWorkQueue<T>`. SQLite is single-node local disk only. |
| `PostgreSql` | `WorkerKit.Sql.PostgreSql` and `SqlWorkQueue<T>` (`AddSqlWorkQueue`). Needs a connection string. |
| `SqlServer` | `WorkerKit.Sql.SqlServer` and `SqlWorkQueue<T>` (`AddSqlWorkQueue`). Needs a connection string. |

`PostgreSql` and `SqlServer` read `Queue:vies-queue:ConnectionString`. When that value is empty, they use `Data:ConnectionString`. `check-config` fails when the selected SQL Server or PostgreSQL mode has no connection string.

### InMemory

```json
{
  "Queue": {
    "vies-queue": {
      "Enabled": true,
      "Storage": "InMemory",
      "CountryCode": "DE",
      "VatNumber": "123456789"
    }
  }
}
```

### Sqlite

```json
{
  "Queue": {
    "vies-queue": {
      "Enabled": true,
      "Storage": "Sqlite",
      "SqliteDatabasePath": "vies-queue.db"
    }
  }
}
```

A relative `SqliteDatabasePath` resolves under `{instance}/data`.

### PostgreSql

```json
{
  "Queue": {
    "vies-queue": {
      "Enabled": true,
      "Storage": "PostgreSql",
      "ConnectionString": "Host=localhost;Database=vies;Username=vies;Password=secret"
    }
  }
}
```

### SqlServer

```json
{
  "Queue": {
    "vies-queue": {
      "Enabled": true,
      "Storage": "SqlServer",
      "ConnectionString": "Server=localhost;Database=vies;User Id=vies;Password=secret;TrustServerCertificate=True"
    }
  }
}
```

## CLI

`vies enqueue` writes through `IWorkQueueWriter<ViesQueuePayload>`. One VAT id uses `EnqueueAsync`. Two or more ids, including ids read from `--file`, use `EnqueueBatchAsync`. Each item gets dedup key `{country}{number}` and header `source=cli`.

```bash
dotnet run --project samples/ExampleHost -- vies enqueue DE123456789
dotnet run --project samples/ExampleHost -- vies enqueue DE123456789 FR12345678901
dotnet run --project samples/ExampleHost -- vies enqueue --file vat-ids.txt
dotnet run --project samples/ExampleHost -- vies enqueue DE123456789 --file vat-ids.txt
dotnet run --project samples/ExampleHost -- vies stats
```

`vat-ids.txt` contains one VAT id per line. `vies stats` prints pending, delayed, processing, dead-letter, and completed counts. In-memory storage reports pending depth and zeros for the other counters.

## Weekday refresh

`vies-refresh` is a `ScheduledWorker` with cron `0 6 * * 1-5` and `RunOnStartup: false`. Each weekday morning it enqueues `Queue:vies-queue:VatIds`. When that list is empty, it enqueues `CountryCode` plus `VatNumber` if both are set. Items use the same dedup key and header `source=schedule`.

```json
{
  "Scheduled": {
    "vies-refresh": {
      "Cron": "0 6 * * 1-5",
      "TimeZone": "UTC",
      "Enabled": true,
      "RunOnStartup": false
    }
  },
  "Queue": {
    "vies-queue": {
      "VatIds": [ "DE123456789", "FR12345678901" ]
    }
  }
}
```

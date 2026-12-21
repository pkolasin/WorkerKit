using System.Data.Common;
using Microsoft.Data.Sqlite;
using WorkerKit.Sql;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Sql.Tests;

public sealed class SqliteEndToEndTests
{
    [Fact]
    public async Task Sqlite_schema_bulk_insert_if_missing_and_lease_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-sqlite-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var dialect = new SqliteDialect();
            var writer = new SqliteBulkStageWriter();
            await SqlIntegrationTests.SqlScenario.RunAsync(dialect, writer, "Data Source=" + path);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task Concurrent_producers_and_consumer_do_not_raise_sqlite_busy()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-sqlite-edge-" + Guid.NewGuid().ToString("N") + ".db");
        var dialect = new SqliteDialect();
        try
        {
            await using (var setup = dialect.CreateConnection("Data Source=" + path))
            {
                await setup.OpenAsync();
                await dialect.PrepareConnectionAsync(setup);
                await Ado.ExecuteAsync(
                    setup,
                    """
                    CREATE TABLE "EdgeWork" (
                        "Id" INTEGER PRIMARY KEY AUTOINCREMENT,
                        "Payload" TEXT NOT NULL,
                        "AvailableAt" TEXT NOT NULL,
                        "LeaseUntil" TEXT NULL,
                        "Attempt" INTEGER NOT NULL,
                        "LeasedBy" TEXT NULL
                    );
                    """);
            }

            const int producers = 4;
            const int perProducer = 25;
            var produced = 0;
            var consumed = 0;
            var busy = 0;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var producerTasks = Enumerable.Range(0, producers).Select(index => Task.Run(async () =>
            {
                for (var item = 0; item < perProducer; item++)
                {
                    await ExecuteWriteAsync(dialect, path, async (connection, transaction) =>
                    {
                        await using var command = connection.CreateCommand();
                        command.Transaction = dialect.BindTransaction(transaction);
                        command.CommandText = """
                            INSERT INTO "EdgeWork" ("Payload", "AvailableAt", "Attempt")
                            VALUES (@Payload, strftime('%Y-%m-%d %H:%M:%f', 'now'), 0);
                            """;
                        var payload = command.CreateParameter();
                        payload.ParameterName = "@Payload";
                        payload.Value = $"p{index}-{item}";
                        command.Parameters.Add(payload);
                        await command.ExecuteNonQueryAsync();
                    }, () => Interlocked.Increment(ref busy));
                    Interlocked.Increment(ref produced);
                }
            })).ToArray();

            var consumer = Task.Run(async () =>
            {
                var lease = new WorkLeaseSql("EdgeWork") { ReturningColumns = ["Id", "Attempt"] };
                while (!stop.IsCancellationRequested && Volatile.Read(ref consumed) < producers * perProducer)
                {
                    var claimed = 0;
                    await ExecuteWriteAsync(dialect, path, async (connection, transaction) =>
                    {
                        await using var command = connection.CreateCommand();
                        command.Transaction = dialect.BindTransaction(transaction);
                        command.CommandText = dialect.BuildClaimSql(lease);
                        Add(command, "@Max", 5);
                        Add(command, "@LeaseSeconds", 30);
                        Add(command, "@Worker", "edge-consumer");
                        await using var reader = await command.ExecuteReaderAsync();
                        var ids = new List<long>();
                        while (await reader.ReadAsync())
                        {
                            ids.Add(Convert.ToInt64(reader["Id"]));
                        }

                        claimed = ids.Count;
                        foreach (var id in ids)
                        {
                            await using var ack = connection.CreateCommand();
                            ack.Transaction = dialect.BindTransaction(transaction);
                            ack.CommandText = """DELETE FROM "EdgeWork" WHERE "Id" = @Id;""";
                            Add(ack, "@Id", id);
                            await ack.ExecuteNonQueryAsync();
                        }
                    }, () => Interlocked.Increment(ref busy));

                    if (claimed == 0)
                    {
                        await Task.Delay(10, stop.Token);
                    }
                    else
                    {
                        Interlocked.Add(ref consumed, claimed);
                    }
                }
            });

            await Task.WhenAll(producerTasks);
            await consumer;

            Assert.Equal(0, busy);
            Assert.Equal(producers * perProducer, produced);
            Assert.Equal(producers * perProducer, consumed);

            await using var check = dialect.CreateConnection("Data Source=" + path);
            await check.OpenAsync();
            await dialect.PrepareConnectionAsync(check);
            Assert.Equal(0, await Ado.ScalarAsync<int>(check, "SELECT CAST(COUNT(*) AS integer) FROM \"EdgeWork\";"));
            var journal = await Ado.ScalarAsync<string>(check, "PRAGMA journal_mode;");
            Assert.Equal("wal", journal, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task InsertIfMissingAsync_binds_name_value_pairs_and_enum_integers()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-sqlite-insert-" + Guid.NewGuid().ToString("N") + ".db");
        var dialect = new SqliteDialect();
        try
        {
            await using var connection = dialect.CreateConnection("Data Source=" + path);
            await connection.OpenAsync();
            await dialect.PrepareConnectionAsync(connection);
            await Ado.ExecuteAsync(
                connection,
                """
                CREATE TABLE "Register" (
                    "Id" INTEGER PRIMARY KEY AUTOINCREMENT,
                    "Code" TEXT NOT NULL UNIQUE,
                    "Status" INTEGER NOT NULL
                );
                """);
            var spec = new InsertIfMissingSql("Register", ["Code", "Status"], ["Code"]);
            var first = await WorkerKitInsert.InsertIfMissingAsync(
                dialect,
                connection,
                transaction: null,
                spec,
                Ado.Pairs(("Code", "alpha"), ("Status", SampleStatus.Ready)));
            var second = await WorkerKitInsert.InsertIfMissingAsync(
                dialect,
                connection,
                transaction: null,
                spec,
                Ado.Pairs(("Code", "alpha"), ("Status", SampleStatus.Ready)));
            Assert.NotNull(first);
            Assert.Equal(first, second);
            Assert.Equal(1, await Ado.ScalarAsync<int>(connection, "SELECT \"Status\" FROM \"Register\" WHERE \"Code\" = @Code;", ("Code", "alpha")));
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static async Task ExecuteWriteAsync(
        SqliteDialect dialect,
        string path,
        Func<DbConnection, DbTransaction, Task> action,
        Action onBusy)
    {
        await using var connection = dialect.CreateConnection("Data Source=" + path);
        await connection.OpenAsync();
        await dialect.PrepareConnectionAsync(connection);
        try
        {
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection);
            await action(connection, transaction);
            await transaction.CommitAsync();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
        {
            onBusy();
            throw;
        }
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static void TryDelete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }
        catch (IOException)
        {
        }
    }

    private enum SampleStatus
    {
        Ready = 1,
    }
}

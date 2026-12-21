using Microsoft.Data.Sqlite;
using WorkerKit.Sql;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Sql.Tests;

public sealed class SqliteFunctionalExtensionsTests
{
    [Fact]
    public async Task Lease_insert_migration_bulk_and_predicates_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-sqlite-prb-" + Guid.NewGuid().ToString("N") + ".db");
        var dialect = new SqliteDialect();
        try
        {
            await using var connection = dialect.CreateConnection("Data Source=" + path);
            await connection.OpenAsync();
            await dialect.PrepareConnectionAsync(connection);
            await ExerciseLeaseAsync(dialect, connection);
            await ExerciseInsertAsync(dialect, connection);
            await ExercisePredicatesAsync(dialect, connection);
            await ExerciseBulkAsync(dialect, connection);
            await ExerciseMigrationsAsync(dialect, "Data Source=" + path);
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static async Task ExerciseLeaseAsync(SqliteDialect dialect, System.Data.Common.DbConnection connection)
    {
        await Ado.ExecuteAsync(
            connection,
            """
            CREATE TABLE "HookWork" (
                "Id" INTEGER PRIMARY KEY AUTOINCREMENT,
                "QueueName" TEXT NOT NULL,
                "Priority" INTEGER NOT NULL,
                "Status" TEXT NOT NULL,
                "Error" TEXT NULL,
                "AvailableAt" TEXT NULL,
                "LeaseUntil" TEXT NULL,
                "Attempt" INTEGER NOT NULL,
                "LeasedBy" TEXT NULL
            );
            INSERT INTO "HookWork" ("QueueName", "Priority", "Status", "Error", "AvailableAt", "Attempt")
            VALUES ('alpha', 2, 'Ready', 'old', NULL, 0),
                   ('alpha', 1, 'Ready', 'old', strftime('%Y-%m-%d %H:%M:%f', 'now'), 0),
                   ('beta', 0, 'Ready', 'old', NULL, 0);
            """);

        var lease = new WorkLeaseSql("HookWork")
        {
            ExtraPredicate = "target.\"QueueName\" = @QueueName",
            ExtraAssignments = ["\"Error\" = NULL"],
            OrderBy = "target.\"Priority\", target.\"Id\"",
            StatusColumn = "Status",
            ReadyStatusValue = "Ready",
            ProcessingStatusValue = "Processing",
            AvailableAtNullable = true,
            LeaseUntilParameter = "LeaseUntil",
            Returning = [new WorkLeaseReturningColumn("Id", "WorkId"), new WorkLeaseReturningColumn("Attempt")],
        };

        var claimed = await Ado.QueryAsync(
            connection,
            dialect.BuildClaimSql(lease),
            reader => (Id: Convert.ToInt64(reader["WorkId"]), Attempt: Convert.ToInt32(reader["Attempt"])),
            ("Max", 1),
            ("Worker", "worker-a"),
            ("QueueName", "alpha"),
            ("LeaseUntil", "2099-01-01 00:00:00.000"));
        Assert.Single(claimed);
        Assert.Equal(1, claimed[0].Attempt);
        Assert.Equal("Processing", await Ado.ScalarAsync<string>(connection, "SELECT \"Status\" FROM \"HookWork\" WHERE \"Id\" = @Id;", ("Id", claimed[0].Id)));
        Assert.True(await Ado.ScalarAsync<int>(connection, "SELECT CASE WHEN \"Error\" IS NULL THEN 1 ELSE 0 END FROM \"HookWork\" WHERE \"Id\" = @Id;", ("Id", claimed[0].Id)) == 1);

        var reclaim = new WorkLeaseSql("HookWork")
        {
            AllowSameWorkerReclaim = true,
            LeaseUntilParameter = "LeaseUntil",
            StatusColumn = "Status",
            ReadyStatusValue = "Ready",
            ProcessingStatusValue = "Processing",
        };
        var sameWorker = await Ado.QueryAsync(
            connection,
            dialect.BuildClaimByIdSql(reclaim),
            reader => Convert.ToInt64(reader["Id"]),
            ("Id", claimed[0].Id),
            ("Worker", "worker-a"),
            ("LeaseUntil", "2099-01-02 00:00:00.000"));
        Assert.Single(sameWorker);
    }

    private static async Task ExerciseInsertAsync(SqliteDialect dialect, System.Data.Common.DbConnection connection)
    {
        await Ado.ExecuteAsync(
            connection,
            """
            CREATE TABLE "HookRegister" (
                "Id" INTEGER PRIMARY KEY AUTOINCREMENT,
                "Code" TEXT NOT NULL UNIQUE
            );
            """);
        var spec = new InsertIfMissingSql("HookRegister", ["Code"], ["Code"], idColumn: null);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection);
        Assert.True(await WorkerKitInsert.TryInsertIfMissingAsync(
            dialect, connection, transaction, spec, Ado.Pairs(("Code", "one"))));
        Assert.False(await WorkerKitInsert.TryInsertIfMissingAsync(
            dialect, connection, transaction, spec, Ado.Pairs(("Code", "one"))));
        await transaction.CommitAsync();
        Assert.Equal(1, await Ado.ScalarAsync<int>(connection, "SELECT CAST(COUNT(*) AS integer) FROM \"HookRegister\";"));
    }

    private static async Task ExercisePredicatesAsync(SqliteDialect dialect, System.Data.Common.DbConnection connection)
    {
        var sql = $"""
            SELECT {dialect.QuoteIdentifier("Code")} AS {dialect.QuoteAlias("Code")}
            FROM "HookRegister"
            WHERE {dialect.ListPredicateExpression("RTRIM(\"Code\")", "Codes")}
              AND {dialect.NotInPredicate("Code", "Skip")};
            """;
        var rows = await Ado.QueryAsync(connection, sql, reader => reader.GetString(0), ("Codes", "[\"one\"]"), ("Skip", "[\"zzz\"]"));
        Assert.Equal(["one"], rows);
    }

    private static async Task ExerciseBulkAsync(SqliteDialect dialect, System.Data.Common.DbConnection connection)
    {
        await Ado.ExecuteAsync(
            connection,
            """
            CREATE TABLE "HookBatch" (
                "Id" INTEGER PRIMARY KEY AUTOINCREMENT,
                "Code" TEXT NOT NULL UNIQUE,
                "Active" INTEGER NOT NULL,
                "ObservedOn" TEXT NULL
            );
            """);
        var columns = new BulkColumn<SqlIntegrationTests.StagedRow>[]
        {
            new("Code", typeof(string), row => row.Code) { SqlType = "TEXT", IsNullable = false, IsStagePrimaryKey = true },
            BulkColumn<SqlIntegrationTests.StagedRow>.For<bool>("Active", row => row.Active),
            new("ObservedOn", typeof(DateOnly), row => row.ObservedOn) { SqlType = "TEXT" },
        };
        var bulk = new WorkerKitBulkCopy(dialect, new SqliteBulkStageWriter());
        var options = new BulkCopyOptions { CommandTimeoutSeconds = 5 };
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection);
        var inserted = await bulk.BulkInsertCountAsync(
            connection,
            "HookBatch",
            columns,
            [new SqlIntegrationTests.StagedRow("alpha", true, new DateOnly(2026, 4, 1))],
            transaction,
            options);
        Assert.Equal(1, inserted);

        await bulk.BulkUpsertAsync(
            connection,
            "HookBatch",
            ["Code"],
            columns,
            [
                new SqlIntegrationTests.StagedRow("alpha", false, new DateOnly(2026, 4, 2)),
                new SqlIntegrationTests.StagedRow("beta", true, new DateOnly(2026, 4, 3)),
            ],
            BulkUpsertMode.UpdateMatched,
            transaction,
            options);
        var pairs = await bulk.BulkUpsertReturningKeyIdsAsync(
            connection,
            "HookBatch",
            "Id",
            ["Code"],
            columns,
            [new SqlIntegrationTests.StagedRow("beta", true, new DateOnly(2026, 4, 3))],
            BulkUpsertMode.InsertMissing,
            transaction,
            options);
        await transaction.CommitAsync();
        Assert.Single(pairs);
        Assert.Equal("beta", pairs[0].Key[0]);
        Assert.Equal(0, await Ado.ScalarAsync<int>(connection, "SELECT \"Active\" FROM \"HookBatch\" WHERE \"Code\" = @Code;", ("Code", "alpha")));
        Assert.Equal(2, await Ado.ScalarAsync<int>(connection, "SELECT CAST(COUNT(*) AS integer) FROM \"HookBatch\";"));
    }

    private static async Task ExerciseMigrationsAsync(SqliteDialect dialect, string connectionString)
    {
        var factory = new SqlIntegrationTests.ConnectionFactory(dialect, connectionString);
        var options = new SchemaMigrationOptions
        {
            HistoryTableName = "hook_schema_migration",
            LockTimeout = TimeSpan.FromSeconds(2),
        };
        var runner = new SchemaMigrationRunner(dialect, new SchemaVersionStore(dialect), factory, options);
        var migrations = new[]
        {
            new SchemaMigration(1, "CREATE TABLE \"HookProbe\" (\"Id\" INTEGER NOT NULL);", "create-probe", transactional: true),
            new SchemaMigration(2, "INSERT INTO \"HookProbe\" (\"Id\") VALUES (1);", "seed-probe", transactional: true),
        };

        var pending = await runner.GetPendingMigrationsAsync("hook", migrations, CancellationToken.None);
        Assert.Equal(2, pending.Count);
        Assert.Equal(migrations[0].Checksum, pending[0].Checksum);

        await using (var connection = dialect.CreateConnection(connectionString))
        {
            await connection.OpenAsync();
            await dialect.PrepareConnectionAsync(connection);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection);
            await runner.MigrateAsync(connection, transaction, "hook", migrations, CancellationToken.None);
            await transaction.CommitAsync();
        }

        Assert.Empty(await runner.GetPendingMigrationsAsync("hook", migrations, CancellationToken.None));

        var mismatch = new[]
        {
            new SchemaMigration(1, "CREATE TABLE \"HookProbe\" (\"Id\" INTEGER NOT NULL); -- changed", "create-probe", transactional: true),
            migrations[1],
        };
        var checksum = await Assert.ThrowsAsync<SchemaMigrationChecksumException>(() => runner.MigrateAsync("hook", mismatch, CancellationToken.None));
        Assert.Equal(1, checksum.Version);

        await ExerciseLegacyBackfillAsync(dialect, connectionString);
        await ExerciseNonTransactionalAsync(dialect, connectionString);
    }

    private static async Task ExerciseLegacyBackfillAsync(SqliteDialect dialect, string connectionString)
    {
        await using var connection = dialect.CreateConnection(connectionString);
        await connection.OpenAsync();
        await dialect.PrepareConnectionAsync(connection);
        await Ado.ExecuteAsync(connection, dialect.BuildEnsureSchemaVersionTableSql());
        await Ado.ExecuteAsync(
            connection,
            dialect.BuildUpsertSchemaVersionSql(),
            ("SchemaName", "legacy"),
            ("Version", 1));
        var runner = new SchemaMigrationRunner(
            dialect,
            new SchemaVersionStore(dialect),
            new SqlIntegrationTests.ConnectionFactory(dialect, connectionString));
        var migrations = new[]
        {
            new SchemaMigration(1, "SELECT 1;"),
            new SchemaMigration(2, "CREATE TABLE \"LegacyProbe\" (\"Id\" INTEGER NOT NULL);"),
        };
        var pending = await runner.GetPendingMigrationsAsync("legacy", migrations, CancellationToken.None);
        Assert.Single(pending);
        Assert.Equal(2, pending[0].Version);
        await runner.MigrateAsync("legacy", migrations, CancellationToken.None);
        Assert.Equal(2, await Ado.ScalarAsync<int>(
            connection,
            "SELECT CAST(COUNT(*) AS integer) FROM worker_kit_schema_migration WHERE schema_name = @SchemaName;",
            ("SchemaName", "legacy")));
        Assert.Equal(2, await Ado.ScalarAsync<int>(
            connection,
            "SELECT MAX(version) FROM worker_kit_schema_migration WHERE schema_name = @SchemaName;",
            ("SchemaName", "legacy")));
    }

    private static async Task ExerciseNonTransactionalAsync(SqliteDialect dialect, string connectionString)
    {
        var runner = new SchemaMigrationRunner(
            dialect,
            new SchemaVersionStore(dialect),
            new SqlIntegrationTests.ConnectionFactory(dialect, connectionString));
        var migrations = new[]
        {
            new SchemaMigration(1, "CREATE TABLE \"HookFree\" (\"Id\" INTEGER NOT NULL);", "free", transactional: false),
        };
        await runner.MigrateAsync("free", migrations, CancellationToken.None);

        await using var connection = dialect.CreateConnection(connectionString);
        await connection.OpenAsync();
        await dialect.PrepareConnectionAsync(connection);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.MigrateAsync(
                connection,
                transaction,
                "free-caller",
                [new SchemaMigration(1, "CREATE TABLE \"HookFree2\" (\"Id\" INTEGER NOT NULL);", "free", transactional: false)],
                CancellationToken.None));
        Assert.Contains("not transactional", rejected.Message, StringComparison.Ordinal);
        await transaction.RollbackAsync();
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
}

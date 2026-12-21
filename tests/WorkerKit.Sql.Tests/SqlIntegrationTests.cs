using System.Data.Common;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;
using WorkerKit.Abstractions.Data;
using WorkerKit.Sql;
using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.SqlServer;

namespace WorkerKit.Sql.Tests;

/// <summary>
/// Testcontainers coverage for SQL Server 2022 and PostgreSQL 17.
/// Skipped unless <c>WORKERKIT_INTEGRATION=1</c>. This process does not start Docker for the default suite.
/// </summary>
[Trait("Category", "Integration")]
public sealed class SqlIntegrationTests
{
    [IntegrationFact]
    public async Task Sql_server_queue_bulk_and_migrations()
    {
        await using var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await container.StartAsync();
        var dialect = new SqlServerDialect();
        await SqlScenario.RunAsync(dialect, new SqlServerBulkStageWriter(), container.GetConnectionString());
    }

    [IntegrationFact]
    public async Task PostgreSQL_queue_bulk_and_migrations()
    {
        await using var container = new PostgreSqlBuilder("postgres:17").Build();
        await container.StartAsync();
        var dialect = new PostgreSqlDialect();
        await SqlScenario.RunAsync(dialect, new NpgsqlBulkStageWriter(), container.GetConnectionString());
    }

    internal static class SqlScenario
    {
        public static async Task RunAsync(IWorkerKitSqlDialect dialect, IWorkerKitBulkStageWriter writer, string connectionString)
        {
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var work = "Item" + suffix;
            var batch = "Batch" + suffix;
            var probe = "Probe" + suffix;
            var schema = "register" + suffix;
            var bulk = new WorkerKitBulkCopy(dialect, writer);
            await using var connection = dialect.CreateConnection(connectionString);
            await connection.OpenAsync();
            await dialect.PrepareConnectionAsync(connection);

            await CreateWorkTableAsync(dialect, connection, work);
            await CreateBatchTableAsync(dialect, connection, batch);
            await ExerciseLeaseAsync(dialect, connection, work);
            await ExerciseConcurrentClaimAsync(dialect, connectionString, "Race" + suffix);
            await ExercisePredicatesAsync(dialect, connection, work);
            await ExerciseBulkAsync(dialect, writer, bulk, connection, connectionString, batch);
            await ExerciseMigrationsAsync(dialect, connectionString, schema, probe);
        }

        private static async Task ExerciseLeaseAsync(IWorkerKitSqlDialect dialect, DbConnection connection, string table)
        {
            var quoted = dialect.QuoteIdentifier(table);
            var insert = $"""
                INSERT INTO {quoted} ({dialect.QuoteIdentifier("Code")}, {dialect.QuoteIdentifier("Active")}, {dialect.QuoteIdentifier("AvailableAt")}, {dialect.QuoteIdentifier("Attempt")})
                VALUES (@Code, @Active, {dialect.UtcNowExpression}, 0);
                """;
            foreach (var code in new[] { "A", "B", "C" })
            {
                await Ado.ExecuteAsync(connection, insert, ("Code", code), ("Active", true));
            }

            var lease = new WorkLeaseSql(table);
            var first = (await Ado.QueryAsync(connection, dialect.BuildClaimSql(lease), ReadLease, ("Max", 2), ("LeaseSeconds", 60), ("Worker", "worker-a"))).ToArray();
            var second = (await Ado.QueryAsync(connection, dialect.BuildClaimSql(lease), ReadLease, ("Max", 2), ("LeaseSeconds", 60), ("Worker", "worker-b"))).ToArray();
            Assert.Equal(2, first.Length);
            Assert.All(first, row => Assert.Equal(1, row.Attempt));
            Assert.Single(second);
            Assert.Equal(1, second[0].Attempt);

            var expired = first[0];
            var until = dialect.QuoteIdentifier("LeaseUntil");
            var id = dialect.QuoteIdentifier("Id");
            var expire = dialect.Provider == WorkerKitSqlProvider.SqlServer
                ? $"UPDATE {quoted} SET {until} = DATEADD(second, -30, SYSUTCDATETIME()) WHERE {id} = @Id"
                : dialect.Provider == WorkerKitSqlProvider.Sqlite
                    ? $"UPDATE {quoted} SET {until} = strftime('%Y-%m-%d %H:%M:%f', 'now', '-30 seconds') WHERE {id} = @Id"
                    : $"UPDATE {quoted} SET {until} = clock_timestamp() - interval '30 seconds' WHERE {id} = @Id";
            await Ado.ExecuteAsync(connection, expire, ("Id", expired.Id));

            var reclaimed = await Ado.QuerySingleAsync(
                connection,
                dialect.BuildClaimByIdSql(lease),
                ReadLease,
                ("Id", expired.Id),
                ("LeaseSeconds", 30),
                ("Worker", "worker-c"));
            Assert.Equal(expired.Id, reclaimed.Id);
            Assert.Equal(2, reclaimed.Attempt);
            var beforeRenew = await ReadInstantAsync(connection, quoted, until, id, expired.Id);

            var renewed = await Ado.QuerySingleAsync(
                connection,
                dialect.BuildRenewLeaseSql(lease),
                ReadLease,
                ("Id", expired.Id),
                ("LeaseSeconds", 300),
                ("Worker", "worker-c"));
            Assert.Equal(2, renewed.Attempt);
            var afterRenew = await ReadInstantAsync(connection, quoted, until, id, expired.Id);
            Assert.True(afterRenew > beforeRenew);
            var wrongWorker = (await Ado.QueryAsync(
                connection,
                dialect.BuildRenewLeaseSql(lease),
                ReadLease,
                ("Id", expired.Id),
                ("LeaseSeconds", 300),
                ("Worker", "worker-z"))).ToArray();
            Assert.Empty(wrongWorker);

            var attempt = await Ado.ScalarAsync<int>(
                connection,
                $"SELECT {dialect.QuoteIdentifier("Attempt")} FROM {quoted} WHERE {id} = @Id",
                ("Id", expired.Id));
            Assert.Equal(2, attempt);
        }

        private static async Task ExerciseConcurrentClaimAsync(
            IWorkerKitSqlDialect dialect,
            string connectionString,
            string table)
        {
            await using (var setup = dialect.CreateConnection(connectionString))
            {
                await setup.OpenAsync();
                await dialect.PrepareConnectionAsync(setup);
                await CreateWorkTableAsync(dialect, setup, table);
                var quoted = dialect.QuoteIdentifier(table);
                var insert = $"""
                    INSERT INTO {quoted} ({dialect.QuoteIdentifier("Code")}, {dialect.QuoteIdentifier("Active")}, {dialect.QuoteIdentifier("AvailableAt")}, {dialect.QuoteIdentifier("Attempt")})
                    VALUES (@Code, @Active, {dialect.UtcNowExpression}, 0);
                    """;
                for (var index = 0; index < 8; index++)
                {
                    await Ado.ExecuteAsync(setup, insert, ("Code", "P" + index), ("Active", true));
                }
            }

            var sql = dialect.BuildClaimSql(new WorkLeaseSql(table));
            var claimed = await Task.WhenAll(ClaimAsync("worker-left"), ClaimAsync("worker-right"));
            var ids = claimed.SelectMany(batch => batch).ToArray();
            Assert.Equal(8, ids.Distinct().Count());
            Assert.Equal(ids.Length, ids.Distinct().Count());

            async Task<long[]> ClaimAsync(string worker)
            {
                await using var connection = dialect.CreateConnection(connectionString);
                await connection.OpenAsync();
                await dialect.PrepareConnectionAsync(connection);
                if (dialect.Provider == WorkerKitSqlProvider.Sqlite)
                {
                    await using var transaction = await dialect.BeginWriteTransactionAsync(connection);
                    var rows = await QueryLeaseAsync(dialect, connection, transaction, sql, 8, 120, worker);
                    await transaction.CommitAsync();
                    return rows;
                }

                var claimedRows = await Ado.QueryAsync(connection, sql, ReadLease, ("Max", 8), ("LeaseSeconds", 120), ("Worker", worker));
                return claimedRows.Select(row => row.Id).ToArray();
            }
        }

        private static async Task ExercisePredicatesAsync(IWorkerKitSqlDialect dialect, DbConnection connection, string table)
        {
            var quoted = dialect.QuoteIdentifier(table);
            await Ado.ExecuteAsync(
                connection,
                $"""
                INSERT INTO {quoted} ({dialect.QuoteIdentifier("Code")}, {dialect.QuoteIdentifier("Active")}, {dialect.QuoteIdentifier("AvailableAt")}, {dialect.QuoteIdentifier("Attempt")})
                VALUES (@Code, @Active, {dialect.UtcNowExpression}, 0);
                """,
                ("Code", "D"),
                ("Active", false));

            object codes = dialect.Provider == WorkerKitSqlProvider.PostgreSql
                ? new[] { "A", "C", "D" }
                : dialect.Provider == WorkerKitSqlProvider.Sqlite
                    ? "[\"A\",\"C\",\"D\"]"
                    : "A";
            if (dialect.Provider == WorkerKitSqlProvider.SqlServer)
            {
                return;
            }

            var sql = $"""
                SELECT {dialect.QuoteIdentifier("Id")} AS {dialect.QuoteAlias("Id")},
                       {dialect.QuoteIdentifier("Active")} AS {dialect.QuoteAlias("Active")}
                FROM {quoted}
                WHERE {dialect.BooleanPredicate("Active", "Active")}
                  AND {dialect.ListPredicate("Code", "Codes")};
                """;
            var rows = (await Ado.QueryAsync(connection, sql, ReadFlag, ("Active", true), ("Codes", codes))).ToArray();
            Assert.Equal(2, rows.Length);
            Assert.All(rows, row => Assert.True(row.Active));

            var count = await Ado.ScalarAsync<int>(
                connection,
                $"SELECT {dialect.CountExpression()} FROM {quoted} WHERE {dialect.BooleanPredicate("Active", "Active")};",
                ("Active", true));
            Assert.Equal(3, count);
        }

        private static async Task ExerciseBulkAsync(
            IWorkerKitSqlDialect dialect,
            IWorkerKitBulkStageWriter writer,
            IWorkerKitBulkCopy bulk,
            DbConnection connection,
            string connectionString,
            string table)
        {
            var columns = new[]
            {
                BulkColumn<StagedRow>.For<string>("Code", row => row.Code),
                BulkColumn<StagedRow>.For<bool>("Active", row => row.Active),
                BulkColumn<StagedRow>.For<DateOnly>("ObservedOn", row => row.ObservedOn),
            };
            var empty = await bulk.BulkInsertAsync(connection, table, "Id", columns, [], CancellationToken.None);
            Assert.Empty(empty);

            var inserted = await bulk.BulkInsertAsync(connection, table, "Id", columns,
            [
                new StagedRow("alpha", true, new DateOnly(2026, 4, 1)),
                new StagedRow("beta", false, new DateOnly(2026, 4, 2)),
            ], CancellationToken.None);
            Assert.Equal(2, inserted.Count);
            Assert.Equal(inserted.Distinct().Count(), inserted.Count);

            await bulk.BulkUpsertAsync(connection, table, ["Code"], columns,
            [
                new StagedRow("alpha", true, new DateOnly(2026, 4, 1)),
                new StagedRow("gamma", true, new DateOnly(2026, 4, 3)),
            ], CancellationToken.None);
            var count = await Ado.ScalarAsync<int>(connection, $"SELECT {dialect.CountExpression()} FROM {dialect.QuoteIdentifier(table)};");
            Assert.Equal(3, count);

            var quoted = dialect.QuoteIdentifier(table);
            var alphaId = await Ado.ScalarAsync<long>(
                connection,
                $"SELECT {dialect.QuoteIdentifier("Id")} FROM {quoted} WHERE {dialect.QuoteIdentifier("Code")} = @Code",
                ("Code", "alpha"));
            var returned = await bulk.BulkUpsertReturningIdsAsync(connection, table, "Id", ["Code"], columns,
            [
                new StagedRow("alpha", true, new DateOnly(2026, 4, 1)),
                new StagedRow("delta", true, new DateOnly(2026, 4, 4)),
            ], CancellationToken.None);
            Assert.Equal(2, returned.Count);
            Assert.Contains(alphaId, returned);
            Assert.Equal(returned.Distinct().Count(), returned.Count);
            var afterReturning = await Ado.ScalarAsync<int>(connection, $"SELECT {dialect.CountExpression()} FROM {quoted};");
            Assert.Equal(4, afterReturning);

            var observed = dialect.Provider == WorkerKitSqlProvider.SqlServer
                ? $"CONVERT(char(10), {dialect.QuoteIdentifier("ObservedOn")}, 23)"
                : dialect.Provider == WorkerKitSqlProvider.Sqlite
                    ? dialect.QuoteIdentifier("ObservedOn")
                    : $"{dialect.QuoteIdentifier("ObservedOn")}::text";
            var date = await Ado.ScalarAsync<string>(
                connection,
                $"SELECT {observed} FROM {dialect.QuoteIdentifier(table)} WHERE {dialect.QuoteIdentifier("Code")} = @Code",
                ("Code", "alpha"));
            Assert.Equal("2026-04-01", date.Trim());

            var shared = new StagedRow("shared", true, new DateOnly(2026, 5, 1));
            await Task.WhenAll(
                UpsertOneAsync(dialect, writer, connectionString, table, columns, shared),
                UpsertOneAsync(dialect, writer, connectionString, table, columns, shared));
            var sharedCount = await Ado.ScalarAsync<int>(
                connection,
                $"SELECT {dialect.CountExpression("Count")} FROM {dialect.QuoteIdentifier(table)} WHERE {dialect.QuoteIdentifier("Code")} = @Code",
                ("Code", "shared"));
            Assert.Equal(1, sharedCount);

            var spec = new InsertIfMissingSql(table, ["Code", "Active"], ["Code"]);
            var parameters = Ado.Pairs(("Code", "once"), ("Active", true));
            var first = await WorkerKitInsert.InsertIfMissingAsync(dialect, connection, transaction: null, spec, parameters);
            var second = await WorkerKitInsert.InsertIfMissingAsync(dialect, connection, transaction: null, spec, parameters);
            Assert.NotNull(first);
            Assert.Equal(first, second);

            if (dialect.Provider == WorkerKitSqlProvider.SqlServer)
            {
                await using var hold = await dialect.BeginWriteTransactionAsync(connection);
                var holdInserted = await WorkerKitInsert.TryInsertIfMissingAsync(
                    dialect,
                    connection,
                    hold,
                    spec,
                    Ado.Pairs(("Code", "hold"), ("Active", true)));
                var holdAgain = await WorkerKitInsert.TryInsertIfMissingAsync(
                    dialect,
                    connection,
                    hold,
                    spec,
                    Ado.Pairs(("Code", "hold"), ("Active", true)));
                Assert.True(holdInserted);
                Assert.False(holdAgain);
                await hold.CommitAsync();
            }

            var duplicate = await Ado.CatchAsync(() => Ado.ExecuteAsync(
                connection,
                $"""
                INSERT INTO {dialect.QuoteIdentifier(table)} ({dialect.QuoteIdentifier("Code")}, {dialect.QuoteIdentifier("Active")})
                VALUES (@Code, @Active);
                """,
                ("Code", "once"),
                ("Active", true)));
            Assert.NotNull(duplicate);
            Assert.True(dialect.IsUniqueViolation(duplicate));
            Assert.False(dialect.IsTransient(duplicate));
        }

        private static async Task UpsertOneAsync(
            IWorkerKitSqlDialect dialect,
            IWorkerKitBulkStageWriter writer,
            string connectionString,
            string table,
            BulkColumn<StagedRow>[] columns,
            StagedRow row)
        {
            await using var connection = dialect.CreateConnection(connectionString);
            await connection.OpenAsync();
            await dialect.PrepareConnectionAsync(connection);
            await new WorkerKitBulkCopy(dialect, writer).BulkUpsertAsync(connection, table, ["Code"], columns, [row], CancellationToken.None);
        }

        private static async Task ExerciseMigrationsAsync(
            IWorkerKitSqlDialect dialect,
            string connectionString,
            string schema,
            string probe)
        {
            var quoted = dialect.Provider == WorkerKitSqlProvider.SqlServer
                ? dialect.QuoteIdentifier("dbo." + probe)
                : dialect.QuoteIdentifier(probe);
            var migrations = dialect.Provider == WorkerKitSqlProvider.SqlServer
                ? new[]
                {
                    new SchemaMigration(1, $"CREATE TABLE {quoted} (Id int NOT NULL);\nGO\nINSERT INTO {quoted} (Id) VALUES (1);"),
                    new SchemaMigration(2, $"INSERT INTO {quoted} (Id) VALUES (2);\nGO\n"),
                }
                : new[]
                {
                    new SchemaMigration(1, $"CREATE TABLE {quoted} (id integer NOT NULL);\nINSERT INTO {quoted} (id) VALUES (1);"),
                    new SchemaMigration(2, $"INSERT INTO {quoted} (id) VALUES (2);"),
                };
            var runner = new SchemaMigrationRunner(dialect, new SchemaVersionStore(dialect), new ConnectionFactory(dialect, connectionString));
            var pending = await runner.GetPendingMigrationsAsync(schema, migrations, CancellationToken.None);
            Assert.Equal(2, pending.Count);
            await runner.MigrateAsync(schema, migrations, CancellationToken.None);

            await using var connection = dialect.CreateConnection(connectionString);
            await connection.OpenAsync();
            await dialect.PrepareConnectionAsync(connection);
            Assert.Equal(2, await StoredVersionAsync(connection));
            Assert.Equal(2, await ProbeCountAsync(connection));

            await runner.MigrateAsync(schema, migrations, CancellationToken.None);
            Assert.Equal(2, await StoredVersionAsync(connection));
            Assert.Equal(2, await ProbeCountAsync(connection));

            async Task<int> StoredVersionAsync(DbConnection open)
            {
                return await Ado.ScalarAsync<int>(open, dialect.BuildGetSchemaVersionSql(), ("SchemaName", schema));
            }

            async Task<int> ProbeCountAsync(DbConnection open)
            {
                return await Ado.ScalarAsync<int>(open, $"SELECT {dialect.CountExpression()} FROM {quoted};");
            }
        }

        internal static async Task CreateWorkTableAsync(IWorkerKitSqlDialect dialect, DbConnection connection, string table)
        {
            var quoted = dialect.QuoteIdentifier(table);
            var sql = dialect.Provider switch
            {
                WorkerKitSqlProvider.SqlServer => $"""
                  CREATE TABLE {quoted} (
                      {dialect.QuoteIdentifier("Id")} bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
                      {dialect.QuoteIdentifier("Code")} nvarchar(100) NOT NULL,
                      {dialect.QuoteIdentifier("Active")} bit NOT NULL,
                      {dialect.QuoteIdentifier("AvailableAt")} datetime2 NOT NULL,
                      {dialect.QuoteIdentifier("LeaseUntil")} datetime2 NULL,
                      {dialect.QuoteIdentifier("Attempt")} int NOT NULL,
                      {dialect.QuoteIdentifier("LeasedBy")} nvarchar(100) NULL
                  );
                  """,
                WorkerKitSqlProvider.Sqlite => $"""
                  CREATE TABLE {quoted} (
                      {dialect.QuoteIdentifier("Id")} INTEGER PRIMARY KEY AUTOINCREMENT,
                      {dialect.QuoteIdentifier("Code")} TEXT NOT NULL,
                      {dialect.QuoteIdentifier("Active")} INTEGER NOT NULL,
                      {dialect.QuoteIdentifier("AvailableAt")} TEXT NOT NULL,
                      {dialect.QuoteIdentifier("LeaseUntil")} TEXT NULL,
                      {dialect.QuoteIdentifier("Attempt")} INTEGER NOT NULL,
                      {dialect.QuoteIdentifier("LeasedBy")} TEXT NULL
                  );
                  """,
                _ => $"""
                  CREATE TABLE {quoted} (
                      {dialect.QuoteIdentifier("Id")} bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                      {dialect.QuoteIdentifier("Code")} text NOT NULL,
                      {dialect.QuoteIdentifier("Active")} boolean NOT NULL,
                      {dialect.QuoteIdentifier("AvailableAt")} timestamptz NOT NULL,
                      {dialect.QuoteIdentifier("LeaseUntil")} timestamptz NULL,
                      {dialect.QuoteIdentifier("Attempt")} integer NOT NULL,
                      {dialect.QuoteIdentifier("LeasedBy")} text NULL
                  );
                  """,
            };
            await Ado.ExecuteAsync(connection, sql);
        }

        internal static async Task CreateBatchTableAsync(IWorkerKitSqlDialect dialect, DbConnection connection, string table)
        {
            var quoted = dialect.QuoteIdentifier(table);
            var unique = dialect.QuoteIdentifier("UQ_" + table + "_Code");
            var sql = dialect.Provider switch
            {
                WorkerKitSqlProvider.SqlServer => $"""
                  CREATE TABLE {quoted} (
                      {dialect.QuoteIdentifier("Id")} bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
                      {dialect.QuoteIdentifier("Code")} nvarchar(200) NOT NULL,
                      {dialect.QuoteIdentifier("Active")} bit NOT NULL,
                      {dialect.QuoteIdentifier("ObservedOn")} date NULL,
                      CONSTRAINT {unique} UNIQUE ({dialect.QuoteIdentifier("Code")})
                  );
                  """,
                WorkerKitSqlProvider.Sqlite => $"""
                  CREATE TABLE {quoted} (
                      {dialect.QuoteIdentifier("Id")} INTEGER PRIMARY KEY AUTOINCREMENT,
                      {dialect.QuoteIdentifier("Code")} TEXT NOT NULL,
                      {dialect.QuoteIdentifier("Active")} INTEGER NOT NULL,
                      {dialect.QuoteIdentifier("ObservedOn")} TEXT NULL,
                      CONSTRAINT {unique} UNIQUE ({dialect.QuoteIdentifier("Code")})
                  );
                  """,
                _ => $"""
                  CREATE TABLE {quoted} (
                      {dialect.QuoteIdentifier("Id")} bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                      {dialect.QuoteIdentifier("Code")} text NOT NULL,
                      {dialect.QuoteIdentifier("Active")} boolean NOT NULL,
                      {dialect.QuoteIdentifier("ObservedOn")} date NULL,
                      CONSTRAINT {unique} UNIQUE ({dialect.QuoteIdentifier("Code")})
                  );
                  """,
            };
            await Ado.ExecuteAsync(connection, sql);
        }

        private static LeaseRow ReadLease(DbDataReader reader) => new()
        {
            Id = Convert.ToInt64(reader["Id"]),
            Attempt = Convert.ToInt32(reader["Attempt"]),
        };

        private static FlagRow ReadFlag(DbDataReader reader) => new()
        {
            Id = Convert.ToInt64(reader["Id"]),
            Active = Convert.ToBoolean(reader["Active"]),
        };

        private static async Task<DateTime> ReadInstantAsync(
            DbConnection connection,
            string quotedTable,
            string until,
            string id,
            long rowId)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {until} FROM {quotedTable} WHERE {id} = @Id";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@Id";
            parameter.Value = rowId;
            command.Parameters.Add(parameter);
            var value = await command.ExecuteScalarAsync();
            return Convert.ToDateTime(value);
        }

        private static async Task<long[]> QueryLeaseAsync(
            IWorkerKitSqlDialect dialect,
            DbConnection connection,
            DbTransaction transaction,
            string sql,
            int max,
            int leaseSeconds,
            string worker)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = dialect.BindTransaction(transaction);
            command.CommandText = sql;
            Add(command, "@Max", max);
            Add(command, "@LeaseSeconds", leaseSeconds);
            Add(command, "@Worker", worker);
            await using var reader = await command.ExecuteReaderAsync();
            var ids = new List<long>();
            while (await reader.ReadAsync())
            {
                ids.Add(Convert.ToInt64(reader["Id"]));
            }

            return ids.ToArray();
        }

        private static void Add(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }

    internal sealed class ConnectionFactory(IWorkerKitSqlDialect dialect, string connectionString) : IDbConnectionFactory
    {
        public async ValueTask<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
        {
            var connection = dialect.CreateConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await dialect.PrepareConnectionAsync(connection, cancellationToken);
            return connection;
        }
    }

    private sealed class LeaseRow
    {
        public long Id { get; set; }

        public int Attempt { get; set; }
    }

    private sealed class FlagRow
    {
        public long Id { get; set; }

        public bool Active { get; set; }
    }

    internal sealed class StagedRow(string code, bool active, DateOnly observedOn)
    {
        public string Code { get; set; } = code;

        public bool Active { get; set; } = active;

        public DateOnly ObservedOn { get; set; } = observedOn;
    }
}

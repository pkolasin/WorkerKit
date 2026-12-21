using WorkerKit.Abstractions.Instances;
using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.Queues;
using WorkerKit.Sql.Sqlite;
using WorkerKit.Sql.SqlServer;

namespace WorkerKit.Sql.Tests;

public sealed class SqlQueueUnitTests
{
    public static TheoryData<IWorkerKitSqlDialect> Dialects { get; } = new()
    {
        new SqlServerDialect(),
        new PostgreSqlDialect(),
        new SqliteDialect(),
    };

    [Theory]
    [MemberData(nameof(Dialects))]
    public void Migration_sql_covers_the_shared_table_and_indexes(IWorkerKitSqlDialect dialect)
    {
        var sql = SqlQueueSchema.BuildSql(dialect, new SqlQueueOptions());
        Assert.Contains("worker_kit_queue_item", sql, StringComparison.Ordinal);
        Assert.Contains("queue_name", sql, StringComparison.Ordinal);
        Assert.Contains("deduplication_key", sql, StringComparison.Ordinal);
        Assert.Contains("pending", sql, StringComparison.Ordinal);
        Assert.Contains("processing", sql, StringComparison.Ordinal);
        var lease = SqlQueueSchema.CreateLease(dialect, new SqlQueueOptions());
        Assert.Null(lease.StatusColumn);
        Assert.Equal("LeaseUntil", lease.LeaseUntilParameter);
        var claim = dialect.BuildClaimSql(lease);
        Assert.Contains("QueueName", claim, StringComparison.Ordinal);
        Assert.Contains("processing", claim, StringComparison.Ordinal);
        Assert.Contains("partition_key", claim, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sqlite_rejects_schema_name()
    {
        var options = new SqlQueueOptions { SchemaName = "queue", ConnectionString = "Data Source=:memory:" };
        var serializer = new JsonWorkItemSerializer<string>(SqlQueueTestJsonContext.Default.String);
        var exception = Assert.Throws<ArgumentException>(() => new SqlWorkQueue<string>(new SqliteDialect(), serializer, options));
        Assert.Contains("SchemaName", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_serializer_round_trips_with_type_info()
    {
        var serializer = new JsonWorkItemSerializer<SqlQueueTestPayload>(SqlQueueTestJsonContext.Default.SqlQueueTestPayload);
        var json = serializer.Serialize(new SqlQueueTestPayload("hello"));
        Assert.Equal("hello", serializer.Deserialize(json).Text);
    }

    [Fact]
    public void Sqlite_database_path_resolves_against_the_instance_data_directory()
    {
        var instance = new StubInstance("/tmp/wk-instance", "/tmp/wk-instance/data");
        var resolved = SqlQueuePaths.ResolveSqliteDatabasePath("queue.db", instance);
        Assert.Equal(Path.GetFullPath("/tmp/wk-instance/data/queue.db"), resolved);
    }

    [Fact]
    public void Queue_ids_are_monotonic_uuid_v7_in_a_tight_loop()
    {
        string? previous = null;
        for (var index = 0; index < 10_000; index++)
        {
            var id = SqlQueueUuid.NewId();
            Assert.Equal(32, id.Length);
            Assert.Equal('7', id[12]);
            Assert.Contains(id[16], "89ab");
            if (previous is not null)
            {
                Assert.True(
                    string.CompareOrdinal(previous, id) < 0,
                    previous + " is not less than " + id + " at index " + index + ".");
            }

            previous = id;
        }
    }

    private sealed class StubInstance(string instanceDirectory, string dataDirectory) : IInstanceContext
    {
        public string InstanceName => "edge";
        public string InstallDirectory => instanceDirectory;
        public string InstanceDirectory => instanceDirectory;
        public string LogDirectory => Path.Combine(instanceDirectory, "logs");
        public string DataDirectory => dataDirectory;
        public string TempDirectory => Path.Combine(instanceDirectory, "temp");
        public string ResolvePath(string path) => Path.GetFullPath(Path.Combine(instanceDirectory, path));
    }
}

using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.Sqlite;
using WorkerKit.Sql.SqlServer;

namespace WorkerKit.Sql.Tests;

public sealed class BareSqlTypeValidationTests
{
    [Theory]
    [InlineData("nvarchar")]
    [InlineData("NVARCHAR")]
    [InlineData(" nchar ")]
    [InlineData("varbinary")]
    [InlineData("binary")]
    [InlineData("char")]
    [InlineData("character")]
    [InlineData("bpchar")]
    public void Bare_variable_length_SqlType_without_length_is_rejected(string sqlType)
    {
        var column = new BulkColumnDefinition("Code", typeof(string)) { SqlType = sqlType };
        AssertRejected(new SqlServerDialect(), column);
        AssertRejected(new PostgreSqlDialect(), column);
        AssertRejected(new SqliteDialect(), column);
    }

    [Fact]
    public void Bare_varchar_is_rejected_on_SQL_Server_and_allowed_on_PostgreSQL()
    {
        var column = new BulkColumnDefinition("Code", typeof(string)) { SqlType = "varchar" };
        var sqlServer = new SqlServerDialect();
        var exception = Assert.Throws<ArgumentException>(
            () => sqlServer.BuildCreateTemporaryTableSql(sqlServer.CreateTemporaryTableName(), [column]));
        Assert.Contains("varchar", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Length", exception.Message, StringComparison.Ordinal);

        var postgres = new PostgreSqlDialect();
        var pgSql = postgres.BuildCreateTemporaryTableSql(postgres.CreateTemporaryTableName(), [column]);
        Assert.Contains("varchar", pgSql, StringComparison.Ordinal);
        Assert.DoesNotContain("varchar(", pgSql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nvarchar(max)", null)]
    [InlineData("varchar(50)", null)]
    [InlineData("char(64)", null)]
    [InlineData("nvarchar", 50)]
    [InlineData("varchar", 50)]
    [InlineData("char", 64)]
    [InlineData(null, null)]
    public void Length_suffix_Length_property_or_default_SqlType_remain_valid(string? sqlType, int? length)
    {
        var column = new BulkColumnDefinition("Code", typeof(string))
        {
            SqlType = sqlType,
            Length = length,
        };

        var sqlServer = new SqlServerDialect();
        var sql = sqlServer.BuildCreateTemporaryTableSql(sqlServer.CreateTemporaryTableName(), [column]);
        Assert.Contains("[Code]", sql, StringComparison.Ordinal);

        var postgres = new PostgreSqlDialect();
        var pgSql = postgres.BuildCreateTemporaryTableSql(postgres.CreateTemporaryTableName(), [column]);
        Assert.Contains("\"Code\"", pgSql, StringComparison.Ordinal);
    }

    private static void AssertRejected(IWorkerKitSqlDialect dialect, BulkColumnDefinition column)
    {
        var exception = Assert.Throws<ArgumentException>(
            () => dialect.BuildCreateTemporaryTableSql(dialect.CreateTemporaryTableName(), [column]));
        Assert.Contains("Length", exception.Message, StringComparison.Ordinal);
        Assert.Contains("SqlType", exception.Message, StringComparison.Ordinal);
    }
}

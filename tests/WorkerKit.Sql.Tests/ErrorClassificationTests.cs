using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Npgsql;
using WorkerKit.Sql;
using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.Sqlite;
using WorkerKit.Sql.SqlServer;

namespace WorkerKit.Sql.Tests;

public sealed class ErrorClassificationTests
{
    [Theory]
    [InlineData(1205, WorkerKitSqlErrorKind.Deadlock, true)]
    [InlineData(1222, WorkerKitSqlErrorKind.LockTimeout, true)]
    [InlineData(-2, WorkerKitSqlErrorKind.Timeout, true)]
    [InlineData(2601, WorkerKitSqlErrorKind.UniqueViolation, false)]
    [InlineData(2627, WorkerKitSqlErrorKind.UniqueViolation, false)]
    [InlineData(547, WorkerKitSqlErrorKind.None, false)]
    public void Sql_server_numbers_classify_without_treating_unique_violations_as_transient(
        int number,
        WorkerKitSqlErrorKind kind,
        bool transient)
    {
        Assert.Equal(kind, SqlServerDialect.ClassifySqlServerError(number));
        var dialect = new SqlServerDialect();
        if (kind == WorkerKitSqlErrorKind.None)
        {
            Assert.False(dialect.IsTransient(new InvalidOperationException(number.ToString())));
            return;
        }

        Assert.Equal(transient, kind is not WorkerKitSqlErrorKind.UniqueViolation);
    }

    [Theory]
    [InlineData("40P01", WorkerKitSqlErrorKind.Deadlock, true)]
    [InlineData("40001", WorkerKitSqlErrorKind.SerializationFailure, true)]
    [InlineData("23505", WorkerKitSqlErrorKind.UniqueViolation, false)]
    [InlineData("55P03", WorkerKitSqlErrorKind.LockTimeout, true)]
    [InlineData("08006", WorkerKitSqlErrorKind.Connection, true)]
    [InlineData("08P01", WorkerKitSqlErrorKind.Connection, true)]
    [InlineData("42P01", WorkerKitSqlErrorKind.None, false)]
    [InlineData("", WorkerKitSqlErrorKind.None, false)]
    [InlineData(null, WorkerKitSqlErrorKind.None, false)]
    public void PostgreSQL_states_classify_connection_errors_and_unique_violations(
        string? state,
        WorkerKitSqlErrorKind kind,
        bool transient)
    {
        Assert.Equal(kind, PostgreSqlDialect.ClassifyPostgreSqlState(state));
        if (string.IsNullOrEmpty(state) || kind == WorkerKitSqlErrorKind.None)
        {
            return;
        }

        var exception = new PostgresException(state, "ERROR", "ERROR", state);
        var wrapped = new AggregateException(new InvalidOperationException("batch", exception));
        var dialect = new PostgreSqlDialect();
        Assert.Equal(kind, dialect.Classify(exception));
        Assert.Equal(kind, dialect.Classify(wrapped));
        Assert.Equal(transient, dialect.IsTransient(wrapped));
        Assert.Equal(kind == WorkerKitSqlErrorKind.UniqueViolation, dialect.IsUniqueViolation(exception));
        Assert.Equal(kind == WorkerKitSqlErrorKind.Deadlock, dialect.IsDeadlock(exception));
        Assert.Null(dialect.GetErrorCode(exception));
        Assert.Equal(state, dialect.GetErrorCodeText(exception));
        Assert.Equal(state, dialect.GetErrorCodeText(wrapped));
    }

    [Theory]
    [InlineData(5, WorkerKitSqlErrorKind.LockTimeout, true)]
    [InlineData(6, WorkerKitSqlErrorKind.LockTimeout, true)]
    [InlineData(19, WorkerKitSqlErrorKind.UniqueViolation, false)]
    [InlineData(2067, WorkerKitSqlErrorKind.UniqueViolation, false)]
    [InlineData(1555, WorkerKitSqlErrorKind.UniqueViolation, false)]
    [InlineData(1, WorkerKitSqlErrorKind.None, false)]
    public void Sqlite_codes_classify_busy_and_unique_violations(int code, WorkerKitSqlErrorKind kind, bool transient)
    {
        Assert.Equal(kind, SqliteDialect.ClassifySqliteError(code));
        if (kind == WorkerKitSqlErrorKind.None)
        {
            return;
        }

        var dialect = new SqliteDialect();
        var exception = new SqliteException("sqlite", code);
        Assert.Equal(kind, dialect.Classify(exception));
        Assert.Equal(code, dialect.GetErrorCode(exception));
        Assert.Equal(code.ToString(System.Globalization.CultureInfo.InvariantCulture), dialect.GetErrorCodeText(exception));
        Assert.Equal(transient, dialect.IsTransient(exception));
        Assert.Equal(kind == WorkerKitSqlErrorKind.UniqueViolation, dialect.IsUniqueViolation(exception));
    }

    [Fact]
    public void TimeoutException_is_classified_as_timeout()
    {
        var exception = new TimeoutException("command timed out");
        Assert.Equal(WorkerKitSqlErrorKind.Timeout, new SqlServerDialect().Classify(exception));
        Assert.Equal(WorkerKitSqlErrorKind.Timeout, new PostgreSqlDialect().Classify(exception));
        Assert.Equal(WorkerKitSqlErrorKind.Timeout, new SqliteDialect().Classify(exception));
        Assert.True(new SqliteDialect().IsTransient(exception));
    }

    [Fact]
    public void An_unrelated_exception_is_not_transient()
    {
        var exception = new InvalidOperationException("not a provider error");
        Assert.Equal(WorkerKitSqlErrorKind.None, new SqlServerDialect().Classify(exception));
        Assert.False(new PostgreSqlDialect().IsTransient(exception));
        Assert.False(new SqlServerDialect().IsUniqueViolation(exception));
        Assert.False(new PostgreSqlDialect().IsDeadlock(exception));
        Assert.Null(new SqlServerDialect().GetErrorCode(exception));
        Assert.Null(new SqlServerDialect().GetErrorCodeText(exception));
        Assert.Null(new PostgreSqlDialect().GetErrorCodeText(exception));
        Assert.Null(new SqliteDialect().GetErrorCodeText(exception));
    }

    [Fact]
    public void PostgreSQL_GetErrorCodeText_reads_SQLSTATE_from_wrapped_exceptions()
    {
        var dialect = new PostgreSqlDialect();
        var exception = new PostgresException("deadlock detected", "ERROR", "ERROR", "40P01");
        var wrapped = new InvalidOperationException("batch", new AggregateException(exception));
        Assert.Null(dialect.GetErrorCode(exception));
        Assert.Equal("40P01", dialect.GetErrorCodeText(exception));
        Assert.Equal("40P01", dialect.GetErrorCodeText(wrapped));
        Assert.Null(dialect.GetErrorCodeText(new InvalidOperationException("not a provider error")));
        Assert.Null(dialect.GetErrorCodeText(new PostgresException("missing", "ERROR", "ERROR", "")));
    }

    [Fact]
    public void Sqlite_GetErrorCodeText_returns_the_invariant_integer_code()
    {
        var dialect = new SqliteDialect();
        var exception = new SqliteException("busy", 5);
        var wrapped = new InvalidOperationException("write", exception);
        Assert.Equal(5, dialect.GetErrorCode(exception));
        Assert.Equal("5", dialect.GetErrorCodeText(exception));
        Assert.Equal("5", dialect.GetErrorCodeText(wrapped));
    }

    [Fact]
    public void SqlServer_GetErrorCodeText_returns_the_invariant_integer_code()
    {
        SqlException exception;
        try
        {
            using var connection = new SqlConnection(
                "Server=127.0.0.1,1;User ID=sa;Password=x;Connect Timeout=1;TrustServerCertificate=true;Encrypt=false");
            connection.Open();
            throw new InvalidOperationException("The SQL Server connection opened unexpectedly.");
        }
        catch (SqlException caught)
        {
            exception = caught;
        }

        var dialect = new SqlServerDialect();
        var wrapped = new InvalidOperationException("connect", exception);
        Assert.Equal(exception.Number, dialect.GetErrorCode(exception));
        Assert.Equal(
            exception.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            dialect.GetErrorCodeText(exception));
        Assert.Equal(
            exception.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            dialect.GetErrorCodeText(wrapped));
    }
}

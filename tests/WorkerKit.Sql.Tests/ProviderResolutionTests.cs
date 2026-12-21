using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Data;
using WorkerKit.Sql;
using WorkerKit.Sql.PostgreSql;
using WorkerKit.Sql.Sqlite;
using WorkerKit.Sql.SqlServer;
using WorkerKit.Testing;

namespace WorkerKit.Sql.Tests;

public sealed class ProviderResolutionTests
{
    [Theory]
    [InlineData("SqlServer", WorkerKitSqlProvider.SqlServer)]
    [InlineData("postgresql", WorkerKitSqlProvider.PostgreSql)]
    [InlineData("Postgres", WorkerKitSqlProvider.PostgreSql)]
    [InlineData("Sqlite", WorkerKitSqlProvider.Sqlite)]
    [InlineData("SQLite", WorkerKitSqlProvider.Sqlite)]
    public async Task Provider_is_read_when_the_dialect_is_resolved(string provider, WorkerKitSqlProvider expected)
    {
        await using var tester = WorkerAppTester.Create<ProviderResolutionTests>()
            .ConfigureHost(builder =>
            {
                builder.Services.AddWorkerKitSqlServer();
                builder.Services.AddWorkerKitPostgreSql();
                builder.Services.AddWorkerKitSqlite();
            })
            .UseSetting("Data:Provider", provider)
            .UseSetting("Data:ConnectionString", "Host=localhost;Database=register")
            .Build();

        var dialect = tester.Services.GetRequiredService<IWorkerKitSqlDialect>();
        var bulk = tester.Services.GetRequiredService<IWorkerKitBulkCopy>();
        var store = tester.Services.GetRequiredService<ISchemaVersionStore>();
        var runner = tester.Services.GetRequiredService<SchemaMigrationRunner>();
        var factory = tester.Services.GetRequiredService<IDbConnectionFactory>();

        Assert.Equal(expected, dialect.Provider);
        Assert.NotNull(bulk);
        Assert.NotNull(store);
        Assert.NotNull(runner);
        Assert.IsType<WorkerKitConnectionFactory>(factory);
    }

    [Fact]
    public async Task A_single_registered_dialect_is_selected_when_the_provider_is_unset()
    {
        await using var tester = WorkerAppTester.Create<ProviderResolutionTests>()
            .ConfigureHost(builder => builder.Services.AddWorkerKitSqlite())
            .UseSetting("Data:ConnectionString", "Data Source=edge.db")
            .Build();

        Assert.Equal(WorkerKitSqlProvider.Sqlite, tester.Services.GetRequiredService<IWorkerKitSqlDialect>().Provider);
        Assert.IsType<SqliteDialect>(tester.Services.GetRequiredService<IWorkerKitSqlDialect>());
    }

    [Fact]
    public async Task None_fails_at_resolution_rather_than_registration()
    {
        await using var tester = WorkerAppTester.Create<ProviderResolutionTests>()
            .ConfigureHost(builder => builder.Services.AddWorkerKitSql())
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => tester.Services.GetRequiredService<IWorkerKitSqlDialect>());

        Assert.Contains("resolved", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AddWorkerKitSql", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_existing_connection_factory_is_left_in_place()
    {
        var existing = new ExistingFactory();
        await using var tester = WorkerAppTester.Create<ProviderResolutionTests>()
            .ConfigureHost(builder =>
            {
                builder.Services.AddSingleton<IDbConnectionFactory>(existing);
                builder.Services.AddWorkerKitSqlServer();
            })
            .UseSetting("Data:Provider", "SqlServer")
            .UseSetting("Data:ConnectionString", "Server=localhost;Database=register")
            .Build();

        Assert.Same(existing, tester.Services.GetRequiredService<IDbConnectionFactory>());
        Assert.Equal(WorkerKitSqlProvider.SqlServer, tester.Services.GetRequiredService<IWorkerKitSqlDialect>().Provider);
    }

    [Theory]
    [InlineData("SqlServer", true)]
    [InlineData("PostgreSQL", true)]
    [InlineData("postgres", true)]
    [InlineData("Sqlite", true)]
    [InlineData("SQLite", true)]
    [InlineData("Custom", false)]
    [InlineData("None", false)]
    [InlineData(null, false)]
    public void TryParseProvider_accepts_sql_server_postgresql_and_sqlite(string? provider, bool expected)
    {
        var parsed = WorkerKitSql.TryParseProvider(provider, out var value);
        Assert.Equal(expected, parsed);
        if (!expected)
        {
            return;
        }

        Assert.Equal(
            provider!.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
                ? WorkerKitSqlProvider.SqlServer
                : provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase) || provider.Equals("SQLite", StringComparison.OrdinalIgnoreCase)
                    ? WorkerKitSqlProvider.Sqlite
                    : WorkerKitSqlProvider.PostgreSql,
            value);
    }

    private sealed class ExistingFactory : IDbConnectionFactory
    {
        public ValueTask<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

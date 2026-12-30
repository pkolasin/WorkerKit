namespace WorkerKit.Sql.Tests;

/// <summary>
/// Integration fact. Skipped unless <c>WORKERKIT_INTEGRATION</c> is <c>1</c>.
/// The default suite does not start a container.
/// </summary>
/// <remarks>
/// By default each test starts a Testcontainers container and Docker is required.
/// To run against an existing server without Docker, set <c>WORKERKIT_TEST_POSTGRESQL</c> and/or
/// <c>WORKERKIT_TEST_SQLSERVER</c> to a connection string. A test for a provider whose variable is set
/// uses that server and does not start a container. Tests still require <c>WORKERKIT_INTEGRATION=1</c>.
/// </remarks>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("WORKERKIT_INTEGRATION"), "1", StringComparison.Ordinal))
        {
            Skip = "Set WORKERKIT_INTEGRATION=1 to run Testcontainers tests. Docker is required.";
        }
    }
}

/// <summary>Starts a container unless a connection-string override is set for that provider.</summary>
internal sealed class IntegrationServer : IAsyncDisposable
{
    public const string PostgreSqlVariable = "WORKERKIT_TEST_POSTGRESQL";

    public const string SqlServerVariable = "WORKERKIT_TEST_SQLSERVER";

    private readonly Testcontainers.PostgreSql.PostgreSqlContainer? _postgres;
    private readonly Testcontainers.MsSql.MsSqlContainer? _sqlServer;

    private IntegrationServer(Testcontainers.PostgreSql.PostgreSqlContainer? postgres, Testcontainers.MsSql.MsSqlContainer? sqlServer, string? connectionString)
    {
        _postgres = postgres;
        _sqlServer = sqlServer;
        ConnectionString = connectionString ?? string.Empty;
    }

    public string ConnectionString { get; private set; }

    public static async Task<IntegrationServer> StartPostgreSqlAsync()
    {
        var configured = Environment.GetEnvironmentVariable(PostgreSqlVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return new IntegrationServer(null, null, configured);
        }

        var container = new Testcontainers.PostgreSql.PostgreSqlBuilder("postgres:17").Build();
        var server = new IntegrationServer(container, null, null);
        await container.StartAsync();
        server.ConnectionString = container.GetConnectionString();
        return server;
    }

    public static async Task<IntegrationServer> StartSqlServerAsync()
    {
        var configured = Environment.GetEnvironmentVariable(SqlServerVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return new IntegrationServer(null, null, configured);
        }

        var container = new Testcontainers.MsSql.MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        var server = new IntegrationServer(null, container, null);
        await container.StartAsync();
        server.ConnectionString = container.GetConnectionString();
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }

        if (_sqlServer is not null)
        {
            await _sqlServer.DisposeAsync();
        }
    }
}

namespace WorkerKit.Sql.PostgreSql;

/// <summary>PostgreSQL connection defaults applied when a WorkerKit connection is created.</summary>
public sealed class PostgreSqlOptions
{
    /// <summary>Session time zone applied when the connection string does not already set <c>Timezone</c>.</summary>
    /// <remarks>The initializer is <c>UTC</c>.</remarks>
    public string Timezone { get; set; } = "UTC";
}

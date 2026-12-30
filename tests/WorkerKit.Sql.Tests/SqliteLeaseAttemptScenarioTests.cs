using Microsoft.Data.Sqlite;
using WorkerKit.Sql.Sqlite;

namespace WorkerKit.Sql.Tests;

public sealed class SqliteLeaseAttemptScenarioTests
{
    [Fact]
    public async Task Sqlite_lease_ids_and_attempt_counting()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-lease-scenario-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            await LeaseAttemptScenario.RunAsync(new SqliteDialect(), "Data Source=" + path);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        }
    }
}

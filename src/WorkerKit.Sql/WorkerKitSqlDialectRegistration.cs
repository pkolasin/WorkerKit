namespace WorkerKit.Sql;

/// <summary>
/// Dialect and bulk stage writer registered by a provider package.
/// Core services select one registration when <see cref="IWorkerKitSqlDialect"/> is first resolved.
/// </summary>
public class WorkerKitSqlDialectRegistration
{
    /// <summary>Stores the dialect and its stage writer.</summary>
    /// <param name="dialect">Provider dialect.</param>
    /// <param name="stageWriter">Provider bulk stage writer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dialect"/> or <paramref name="stageWriter"/> is null.</exception>
    public WorkerKitSqlDialectRegistration(IWorkerKitSqlDialect dialect, IWorkerKitBulkStageWriter stageWriter)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(stageWriter);
        Dialect = dialect;
        StageWriter = stageWriter;
    }

    /// <summary>Provider dialect.</summary>
    public IWorkerKitSqlDialect Dialect { get; }

    /// <summary>Provider bulk stage writer.</summary>
    public IWorkerKitBulkStageWriter StageWriter { get; }
}

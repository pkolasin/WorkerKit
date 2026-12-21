using System.Data;

namespace WorkerKit.Sql.Sqlite;

/// <summary>
/// Write transaction that releases the in-process SQLite write gate on commit, rollback, and dispose.
/// </summary>
internal sealed class SqliteWriteTransaction : DbTransaction
{
    private readonly SemaphoreSlim? _gate;
    private int _released;

    public SqliteWriteTransaction(DbTransaction inner, SemaphoreSlim? gate)
    {
        Inner = inner;
        _gate = gate;
    }

    internal DbTransaction Inner { get; }

    /// <inheritdoc />
    protected override DbConnection? DbConnection => Inner.Connection;

    /// <inheritdoc />
    public override IsolationLevel IsolationLevel => Inner.IsolationLevel;

    /// <inheritdoc />
    public override void Commit()
    {
        try
        {
            Inner.Commit();
        }
        finally
        {
            Release();
        }
    }

    /// <inheritdoc />
    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await Inner.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    /// <inheritdoc />
    public override void Rollback()
    {
        try
        {
            Inner.Rollback();
        }
        finally
        {
            Release();
        }
    }

    /// <inheritdoc />
    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await Inner.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                Inner.Dispose();
            }
            finally
            {
                Release();
            }
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        try
        {
            await Inner.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            Release();
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void Release()
    {
        if (_gate is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _gate.Release();
        }
    }
}

namespace WorkerKit.Sql;

/// <summary>One column returned by a lease statement, with an optional result alias.</summary>
public sealed class WorkLeaseReturningColumn
{
    /// <summary>Stores <paramref name="column"/> and an optional <paramref name="alias"/>.</summary>
    /// <param name="column">Column name on the queue table.</param>
    /// <param name="alias">Result alias. Null uses <paramref name="column"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="column"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="column"/> is empty, or <paramref name="alias"/> is empty.</exception>
    public WorkLeaseReturningColumn(string column, string? alias = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        if (alias is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        }

        Column = column;
        Alias = alias;
    }

    /// <summary>Column name on the queue table.</summary>
    public string Column { get; }

    /// <summary>Result alias, or null when the alias is the column name.</summary>
    public string? Alias { get; }

    /// <summary>Alias used in the returning list.</summary>
    public string ResultName => Alias ?? Column;
}

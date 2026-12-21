namespace WorkerKit.Sql;

public abstract partial class WorkerKitSqlDialect
{
    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="columns"/> is null.</exception>
    /// <exception cref="ArgumentException">The column list is empty, a name is not valid, or a <see cref="BulkColumnDefinition.SqlType"/> requires a length that was not supplied.</exception>
    public virtual string BuildCreateTemporaryTableSql(string tableName, IReadOnlyList<BulkColumnDefinition> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        var table = QuoteTemporary(tableName);
        var definitions = string.Join(", ", columns.Select(column =>
            $"{QuoteIdentifier(column.Name)} {FormatTemporaryColumn(column)} {(column.IsNullable ? "NULL" : "NOT NULL")}"));
        var primaryKey = columns.Where(column => column.IsStagePrimaryKey).Select(column => QuoteIdentifier(column.Name)).ToArray();
        if (primaryKey.Length > 0)
        {
            definitions += ", PRIMARY KEY (" + string.Join(", ", primaryKey) + ")";
        }

        return $"CREATE {TemporaryTableKeyword}TABLE {table} ({definitions});";
    }

    /// <inheritdoc />
    public virtual string BuildDropTemporaryTableSql(string tableName) =>
        $"DROP TABLE IF EXISTS {QuoteTemporary(tableName)};";

    /// <inheritdoc />
    public virtual string BuildBulkInsertReturningIdsSql(
        string destinationTable,
        string stageTable,
        string idColumn,
        IReadOnlyList<string> columns)
    {
        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var columnList = ColumnList(columns);
        var selectList = string.Join(", ", columns.Select(QuoteIdentifier));
        var returning = CastId(QuoteIdentifier(idColumn), QuoteAlias(idColumn));
        return $"""
            INSERT INTO {destination} ({columnList})
            SELECT {selectList}
            FROM {stage}
            RETURNING {returning};
            """;
    }

    /// <inheritdoc />
    public virtual string BuildBulkInsertSql(
        string destinationTable,
        string stageTable,
        IReadOnlyList<string> columns)
    {
        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var columnList = ColumnList(columns);
        var selectList = string.Join(", ", columns.Select(QuoteIdentifier));
        return $"""
            INSERT INTO {destination} ({columnList})
            SELECT {selectList}
            FROM {stage};
            """;
    }

    /// <inheritdoc />
    public virtual string BuildInsertMissingSql(
        string destinationTable,
        string stageTable,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> keyColumns)
    {
        EnsureKeys(columns, keyColumns);
        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var columnList = ColumnList(columns);
        var keyList = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var projected = string.Join(", ", columns.Select(QuoteIdentifier));
        var selected = string.Join(", ", columns.Select(column => $"stage.{QuoteIdentifier(column)}"));
        var match = string.Join(" AND ", keyColumns.Select(column =>
        {
            var quoted = QuoteIdentifier(column);
            return $"existing.{quoted} = stage.{quoted}";
        }));
        return $"""
            INSERT INTO {destination} ({columnList})
            SELECT {selected}
            FROM (
                SELECT {projected},
                       ROW_NUMBER() OVER (PARTITION BY {keyList} ORDER BY {keyList}) AS wk_rn
                FROM {stage}
            ) AS stage
            WHERE stage.wk_rn = 1
              AND NOT EXISTS (
                  SELECT 1
                  FROM {destination} AS existing{InsertMissingLockHint}
                  WHERE {match}
              )
            ORDER BY {string.Join(", ", keyColumns.Select(column => $"stage.{QuoteIdentifier(column)}"))};
            """;
    }

    /// <inheritdoc />
    public virtual string BuildBulkUpsertSql(
        string destinationTable,
        string stageTable,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> keyColumns,
        bool updateMatched)
    {
        EnsureKeys(columns, keyColumns);
        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var columnList = ColumnList(columns);
        var keyList = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var projected = string.Join(", ", columns.Select(QuoteIdentifier));
        var selected = string.Join(", ", columns.Select(column => $"stage.{QuoteIdentifier(column)}"));
        var conflict = updateMatched
            ? BuildConflictUpdate(columns, keyColumns)
            : "DO NOTHING";
        return $"""
            INSERT INTO {destination} ({columnList})
            SELECT {selected}
            FROM (
                SELECT {projected},
                       ROW_NUMBER() OVER (PARTITION BY {keyList} ORDER BY {keyList}) AS wk_rn
                FROM {stage}
            ) AS stage
            WHERE stage.wk_rn = 1
            ON CONFLICT ({keyList}) {conflict};
            """;
    }

    /// <summary>Builds the <c>DO UPDATE SET</c> clause for a matched upsert.</summary>
    /// <param name="columns">Staged columns.</param>
    /// <param name="keyColumns">Key columns that are not updated.</param>
    /// <returns>The conflict action.</returns>
    protected virtual string BuildConflictUpdate(IReadOnlyList<string> columns, IReadOnlyList<string> keyColumns)
    {
        var updates = columns
            .Where(column => !keyColumns.Contains(column, StringComparer.Ordinal))
            .Select(column =>
            {
                var quoted = QuoteIdentifier(column);
                return $"{quoted} = excluded.{quoted}";
            })
            .ToArray();
        if (updates.Length == 0)
        {
            return "DO NOTHING";
        }

        return "DO UPDATE SET " + string.Join(", ", updates);
    }

    /// <inheritdoc />
    public virtual string BuildReselectIdsSql(
        string destinationTable,
        string stageTable,
        string idColumn,
        IReadOnlyList<string> keyColumns)
    {
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (keyColumns.Count == 0)
        {
            throw new ArgumentException("At least one key column is required.", nameof(keyColumns));
        }

        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var id = CastId($"existing.{QuoteIdentifier(idColumn)}", QuoteAlias(idColumn));
        var keys = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var match = string.Join(" AND ", keyColumns.Select(column =>
        {
            var quoted = QuoteIdentifier(column);
            return $"existing.{quoted} = stage.{quoted}";
        }));
        var order = string.Join(", ", keyColumns.Select(column => $"existing.{QuoteIdentifier(column)}"));
        return $"""
            SELECT {id}
            FROM {destination} AS existing
            INNER JOIN (
                SELECT DISTINCT {keys}
                FROM {stage}
            ) AS stage ON {match}
            ORDER BY {order};
            """;
    }

    /// <inheritdoc />
    public virtual string BuildReselectKeyIdsSql(
        string destinationTable,
        string stageTable,
        string idColumn,
        IReadOnlyList<string> keyColumns)
    {
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (keyColumns.Count == 0)
        {
            throw new ArgumentException("At least one key column is required.", nameof(keyColumns));
        }

        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var keys = string.Join(", ", keyColumns.Select(column => $"existing.{QuoteIdentifier(column)} AS {QuoteAlias(column)}"));
        var id = CastId($"existing.{QuoteIdentifier(idColumn)}", QuoteAlias("Id"));
        var distinct = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var match = string.Join(" AND ", keyColumns.Select(column =>
        {
            var quoted = QuoteIdentifier(column);
            return $"existing.{quoted} = stage.{quoted}";
        }));
        var order = string.Join(", ", keyColumns.Select(column => $"existing.{QuoteIdentifier(column)}"));
        return $"""
            SELECT {keys}, {id}
            FROM {destination} AS existing
            INNER JOIN (
                SELECT DISTINCT {distinct}
                FROM {stage}
            ) AS stage ON {match}
            ORDER BY {order};
            """;
    }

    /// <inheritdoc />
    public virtual string BuildCountStagedKeysSql(string stageTable, IReadOnlyList<string> keyColumns)
    {
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (keyColumns.Count == 0)
        {
            throw new ArgumentException("At least one key column is required.", nameof(keyColumns));
        }

        var stage = QuoteTemporary(stageTable);
        var keys = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var count = CountExpression();
        return $"""
            SELECT {count}
            FROM (
                SELECT DISTINCT {keys}
                FROM {stage}
            ) AS stage;
            """;
    }

    /// <inheritdoc />
    public virtual string BuildCountMatchedKeysSql(string destinationTable, string stageTable, IReadOnlyList<string> keyColumns)
    {
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (keyColumns.Count == 0)
        {
            throw new ArgumentException("At least one key column is required.", nameof(keyColumns));
        }

        var destination = QuoteIdentifier(destinationTable);
        var stage = QuoteTemporary(stageTable);
        var keys = string.Join(", ", keyColumns.Select(QuoteIdentifier));
        var match = string.Join(" AND ", keyColumns.Select(column =>
        {
            var quoted = QuoteIdentifier(column);
            return $"existing.{quoted} = stage.{quoted}";
        }));
        var count = CountExpression();
        return $"""
            SELECT {count}
            FROM (
                SELECT DISTINCT {keys}
                FROM {stage}
            ) AS stage
            INNER JOIN {destination} AS existing ON {match};
            """;
    }

    /// <summary>Joins quoted column names.</summary>
    /// <param name="columns">Column names.</param>
    /// <returns>The comma-separated quoted list.</returns>
    protected string ColumnList(IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        return string.Join(", ", columns.Select(QuoteIdentifier));
    }

    /// <summary>Checks that every key column is also a staged column.</summary>
    /// <param name="columns">Staged columns.</param>
    /// <param name="keyColumns">Key columns.</param>
    protected static void EnsureKeys(IReadOnlyList<string> columns, IReadOnlyList<string> keyColumns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(keyColumns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        if (keyColumns.Count == 0)
        {
            throw new ArgumentException("At least one key column is required.", nameof(keyColumns));
        }

        foreach (var key in keyColumns)
        {
            if (!columns.Contains(key, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Key column '{key}' must also be one of the staged columns.", nameof(keyColumns));
            }
        }
    }
}

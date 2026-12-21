using System.Data;
using Microsoft.Data.SqlClient;

namespace WorkerKit.Sql.SqlServer;

/// <summary>Stages rows with <see cref="SqlBulkCopy"/>.</summary>
public sealed class SqlServerBulkStageWriter : IWorkerKitBulkStageWriter
{
    /// <inheritdoc />
    public Task WriteAsync<T>(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        CancellationToken cancellationToken) =>
        WriteAsync(dialect, connection, transaction, temporaryTable, columns, rows, options: null, cancellationToken);

    /// <inheritdoc />
    public async Task WriteAsync<T>(
        IWorkerKitSqlDialect dialect,
        DbConnection connection,
        DbTransaction? transaction,
        string temporaryTable,
        IReadOnlyList<BulkColumn<T>> columns,
        IReadOnlyList<T> rows,
        BulkCopyOptions? options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryTable);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (connection is not SqlConnection sql)
        {
            throw new InvalidOperationException("SqlServerBulkStageWriter requires an open SqlConnection.");
        }

        using var table = new DataTable();
        foreach (var column in columns)
        {
            var dataColumn = table.Columns.Add(column.Name, column.ClrType == typeof(DateOnly) ? typeof(DateTime) : column.ClrType);
            dataColumn.AllowDBNull = true;
        }

        foreach (var row in rows)
        {
            var values = new object[columns.Count];
            for (var index = 0; index < columns.Count; index++)
            {
                values[index] = Box(columns[index].Value(row));
            }

            table.Rows.Add(values);
        }

        var copyOptions = SqlBulkCopyOptions.Default;
        if (options?.KeepNulls == true)
        {
            copyOptions |= SqlBulkCopyOptions.KeepNulls;
        }

        if (options?.TableLock ?? true)
        {
            copyOptions |= SqlBulkCopyOptions.TableLock;
        }

        using var bulk = new SqlBulkCopy(sql, copyOptions, transaction as SqlTransaction)
        {
            DestinationTableName = temporaryTable,
            BulkCopyTimeout = options?.CommandTimeoutSeconds ?? 0,
        };
        foreach (DataColumn column in table.Columns)
        {
            bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        }

        await bulk.WriteToServerAsync(table, cancellationToken).ConfigureAwait(false);
    }

    private static object Box(object? value)
    {
        if (value is null)
        {
            return DBNull.Value;
        }

        if (value is DateOnly date)
        {
            return date.ToDateTime(TimeOnly.MinValue);
        }

        return value;
    }
}

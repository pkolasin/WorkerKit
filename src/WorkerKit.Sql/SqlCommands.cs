using System.Data;
using System.Globalization;

namespace WorkerKit.Sql;

/// <summary>ADO.NET helpers used by WorkerKit.Sql. Enum values are bound as their underlying integer.</summary>
internal static class SqlCommands
{
    public static void AddParameters(DbCommand command, IReadOnlyList<KeyValuePair<string, object?>>? parameters)
    {
        if (parameters is null)
        {
            return;
        }

        foreach (var pair in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = SqlText.Parameter(pair.Key);
            parameter.Value = Normalize(pair.Value);
            command.Parameters.Add(parameter);
        }
    }

    public static object Normalize(object? value)
    {
        if (value is null)
        {
            return DBNull.Value;
        }

        var type = value.GetType();
        if (type.IsEnum)
        {
            return Convert.ChangeType(value, Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture)!;
        }

        return value;
    }

    public static async Task<int> ExecuteAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        IReadOnlyList<KeyValuePair<string, object?>>? parameters,
        CancellationToken cancellationToken)
    {
        await using var command = Create(connection, transaction, sql, parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<object?> ExecuteScalarAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        IReadOnlyList<KeyValuePair<string, object?>>? parameters,
        CancellationToken cancellationToken)
    {
        await using var command = Create(connection, transaction, sql, parameters);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is DBNull ? null : value;
    }

    public static async Task<T?> ExecuteScalarAsync<T>(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        IReadOnlyList<KeyValuePair<string, object?>>? parameters,
        CancellationToken cancellationToken)
    {
        var value = await ExecuteScalarAsync(connection, transaction, sql, parameters, cancellationToken).ConfigureAwait(false);
        return ConvertScalar<T>(value);
    }

    public static async Task<IReadOnlyList<T>> QueryScalarsAsync<T>(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        IReadOnlyList<KeyValuePair<string, object?>>? parameters,
        CancellationToken cancellationToken)
    {
        await using var command = Create(connection, transaction, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var converted = ConvertScalar<T>(reader.IsDBNull(0) ? null : reader.GetValue(0));
            if (converted is not null)
            {
                rows.Add(converted);
            }
        }

        return rows;
    }

    public static DbCommand Create(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        IReadOnlyList<KeyValuePair<string, object?>>? parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        AddParameters(command, parameters);
        return command;
    }

    private static T? ConvertScalar<T>(object? value)
    {
        if (value is null or DBNull)
        {
            return default;
        }

        if (value is T typed)
        {
            return typed;
        }

        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
    }
}

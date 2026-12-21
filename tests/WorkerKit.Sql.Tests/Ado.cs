using System.Data.Common;
using System.Globalization;
using WorkerKit.Sql;

namespace WorkerKit.Sql.Tests;

internal static class Ado
{
    public static async Task ExecuteAsync(
        DbConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = Create(connection, sql, parameters);
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<T> ScalarAsync<T>(
        DbConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = Create(connection, sql, parameters);
        var value = await command.ExecuteScalarAsync();
        return ConvertValue<T>(value)!;
    }

    public static async Task<List<T>> QueryAsync<T>(
        DbConnection connection,
        string sql,
        Func<DbDataReader, T> map,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = Create(connection, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    public static async Task<T> QuerySingleAsync<T>(
        DbConnection connection,
        string sql,
        Func<DbDataReader, T> map,
        params (string Name, object? Value)[] parameters)
    {
        var rows = await QueryAsync(connection, sql, map, parameters);
        return rows.Single();
    }

    public static async Task<Exception?> CatchAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    public static IReadOnlyList<KeyValuePair<string, object?>> Pairs(params (string Name, object? Value)[] parameters) =>
        parameters.Select(pair => new KeyValuePair<string, object?>(pair.Name, pair.Value)).ToArray();

    private static DbCommand Create(DbConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var pair in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = pair.Name.StartsWith('@') ? pair.Name : "@" + pair.Name;
            parameter.Value = Normalize(pair.Value);
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private static object Normalize(object? value)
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

    private static T? ConvertValue<T>(object? value)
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

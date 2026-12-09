using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WorkerKit.Testing;

/// <summary>
/// One <c>--json</c> envelope. Success has <c>ok</c> true and <c>data</c>.
/// Failure has <c>ok</c> false and <c>error.code</c> plus <c>error.message</c>.
/// </summary>
public sealed class CommandJsonDocument
{
    private CommandJsonDocument(bool ok, JsonElement data, string? errorCode, string? errorMessage)
    {
        Ok = ok;
        Data = data;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    /// <summary>True when the envelope is <c>{"ok":true,...}</c>.</summary>
    public bool Ok { get; }

    /// <summary>
    /// The <c>data</c> value. <see cref="JsonValueKind.Undefined"/> when <see cref="Ok"/> is false.
    /// </summary>
    public JsonElement Data { get; }

    /// <summary><c>error.code</c> when <see cref="Ok"/> is false. Null on success.</summary>
    public string? ErrorCode { get; }

    /// <summary><c>error.message</c> when <see cref="Ok"/> is false. Null on success.</summary>
    public string? ErrorMessage { get; }

    /// <summary>Parses <paramref name="standardOutput"/> as one JSON envelope.</summary>
    /// <param name="standardOutput">Standard output of a <c>--json</c> command.</param>
    /// <returns>The envelope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="standardOutput"/> is null.</exception>
    /// <exception cref="WorkerKitAssertException">The text is not one JSON envelope with a boolean <c>ok</c>.</exception>
    public static CommandJsonDocument Parse(string standardOutput)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(standardOutput);
        }
        catch (JsonException exception)
        {
            throw new WorkerKitAssertException("Standard output is not a JSON envelope.", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ok", out var okProperty)
                || (okProperty.ValueKind != JsonValueKind.True && okProperty.ValueKind != JsonValueKind.False))
            {
                throw new WorkerKitAssertException("Standard output is not a JSON envelope.");
            }

            var ok = okProperty.GetBoolean();
            if (ok)
            {
                if (!root.TryGetProperty("data", out var data))
                {
                    throw new WorkerKitAssertException("The JSON envelope has no data property.");
                }

                return new CommandJsonDocument(true, data.Clone(), null, null);
            }

            if (!root.TryGetProperty("error", out var error)
                || error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("code", out var code)
                || code.ValueKind != JsonValueKind.String
                || !error.TryGetProperty("message", out var message)
                || message.ValueKind != JsonValueKind.String)
            {
                throw new WorkerKitAssertException("The JSON envelope has no error code and message.");
            }

            return new CommandJsonDocument(false, default, code.GetString(), message.GetString());
        }
    }

    /// <summary>Deserializes <see cref="Data"/> with <paramref name="typeInfo"/>.</summary>
    /// <typeparam name="T">Type described by <paramref name="typeInfo"/>.</typeparam>
    /// <param name="typeInfo">Source-generated or hand-written metadata for <typeparamref name="T"/>.</param>
    /// <returns>The data value. Null when <c>data</c> is JSON null.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is null.</exception>
    /// <exception cref="WorkerKitAssertException"><see cref="Ok"/> is false, or <c>data</c> does not match <typeparamref name="T"/>.</exception>
    public T? ReadData<T>(JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (!Ok)
        {
            throw new WorkerKitAssertException("The JSON envelope is an error.");
        }

        if (Data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        try
        {
            return Data.Deserialize(typeInfo);
        }
        catch (JsonException exception)
        {
            throw new WorkerKitAssertException("The JSON data does not match the requested type.", exception);
        }
    }
}

using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// Represents the outcome of a REST call that can return either a typed success payload (<typeparamref name="TValue"/>)
/// or a typed JSON error payload (<typeparamref name="TError"/>).
/// </summary>
/// <typeparam name="TValue">Success payload type.</typeparam>
/// <typeparam name="TError">Typed error payload type.</typeparam>
public sealed class RestResult<TValue, TError>
{
    private RestResult(bool isSuccess, HttpStatusCode statusCode, TValue? value, TError? error)
    {
        IsSuccess = isSuccess;
        StatusCode = statusCode;
        Value = value;
        Error = error;
    }

    /// <summary>True when the HTTP response succeeded and <see cref="Value"/> is populated.</summary>
    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess { get; }

    /// <summary>HTTP status code returned by the server.</summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>Deserialized success payload when <see cref="IsSuccess"/> is true; otherwise default.</summary>
    public TValue? Value { get; }

    /// <summary>Deserialized error payload when <see cref="IsSuccess"/> is false; otherwise default.</summary>
    public TError? Error { get; }

    /// <summary>Creates a successful result.</summary>
    /// <param name="statusCode">HTTP status code.</param>
    /// <param name="value">Deserialized success value.</param>
    /// <returns>A successful <see cref="RestResult{TValue, TError}"/>.</returns>
    public static RestResult<TValue, TError> Success(HttpStatusCode statusCode, TValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new RestResult<TValue, TError>(true, statusCode, value, default);
    }

    /// <summary>Creates a failed result carrying a typed error payload.</summary>
    /// <param name="statusCode">HTTP status code.</param>
    /// <param name="error">Deserialized error value.</param>
    /// <returns>A failed <see cref="RestResult{TValue, TError}"/>.</returns>
    public static RestResult<TValue, TError> Failure(HttpStatusCode statusCode, TError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new RestResult<TValue, TError>(false, statusCode, default, error);
    }
}

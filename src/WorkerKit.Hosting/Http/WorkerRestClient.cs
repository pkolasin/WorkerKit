using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using WorkerKit.Abstractions.Security;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// AOT-compatible REST client over <see cref="System.Net.Http.HttpClient"/> using <see cref="JsonTypeInfo{T}"/>
/// or a registered <see cref="JsonSerializerContext"/> without reflection.
/// </summary>
public sealed class WorkerRestClient
{
    private const int MaxErrorSnippetLength = 500;

    private readonly IRedactor? _redactor;
    private readonly ILogger? _logger;

    /// <summary>Creates a new <see cref="WorkerRestClient"/>.</summary>
    /// <param name="httpClient">Underlying HTTP client.</param>
    /// <param name="jsonContext">Optional source-generated <see cref="JsonSerializerContext"/> for convenience overloads.</param>
    /// <param name="redactor">Optional secret redactor applied to error snippets.</param>
    /// <param name="logger">Optional logger.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> is null.</exception>
    public WorkerRestClient(
        HttpClient httpClient,
        JsonSerializerContext? jsonContext = null,
        IRedactor? redactor = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        HttpClient = httpClient;
        JsonContext = jsonContext;
        _redactor = redactor;
        _logger = logger;
    }

    /// <summary>Underlying <see cref="System.Net.Http.HttpClient"/>.</summary>
    public HttpClient HttpClient { get; }

    /// <summary>Optional <see cref="JsonSerializerContext"/> configured for this client.</summary>
    public JsonSerializerContext? JsonContext { get; }

    // ---------- GET ----------

    /// <summary>Sends a GET request and deserializes the JSON response using <paramref name="responseTypeInfo"/>.</summary>
    public Task<TResponse> GetAsync<TResponse>(
        string path,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken) =>
        GetAsync(path, responseTypeInfo, query: null, cancellationToken);

    /// <summary>Sends a GET request with optional query parameters and deserializes the JSON response using <paramref name="responseTypeInfo"/>.</summary>
    public async Task<TResponse> GetAsync<TResponse>(
        string path,
        JsonTypeInfo<TResponse> responseTypeInfo,
        IEnumerable<KeyValuePair<string, string?>>? query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        var requestUri = RestUri.AppendQuery(path, query);
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        return await SendCoreAsync(request, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a GET request and returns either <typeparamref name="TResponse"/> on 2xx or <typeparamref name="TError"/>
    /// on a non-2xx JSON response matching <paramref name="errorTypeInfo"/>.
    /// </summary>
    public Task<RestResult<TResponse, TError>> GetAsync<TResponse, TError>(
        string path,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken) =>
        GetAsync(path, responseTypeInfo, errorTypeInfo, query: null, cancellationToken);

    /// <summary>
    /// Sends a GET request with optional query parameters and returns either <typeparamref name="TResponse"/> on 2xx
    /// or <typeparamref name="TError"/> on a non-2xx JSON response matching <paramref name="errorTypeInfo"/>.
    /// </summary>
    public async Task<RestResult<TResponse, TError>> GetAsync<TResponse, TError>(
        string path,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        IEnumerable<KeyValuePair<string, string?>>? query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        var requestUri = RestUri.AppendQuery(path, query);
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        return await SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a GET request and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> GetAsync<TResponse>(
        string path,
        CancellationToken cancellationToken) =>
        GetAsync(path, ResolveTypeInfo<TResponse>(), query: null, cancellationToken);

    /// <summary>Sends a GET request with optional query parameters and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> GetAsync<TResponse>(
        string path,
        IEnumerable<KeyValuePair<string, string?>>? query,
        CancellationToken cancellationToken) =>
        GetAsync(path, ResolveTypeInfo<TResponse>(), query, cancellationToken);

    /// <summary>
    /// Sends a GET request and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>
    /// using the configured <see cref="JsonContext"/>.
    /// </summary>
    public Task<RestResult<TResponse, TError>> GetAsync<TResponse, TError>(
        string path,
        CancellationToken cancellationToken) =>
        GetAsync(path, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), query: null, cancellationToken);

    /// <summary>
    /// Sends a GET request with optional query parameters and returns either <typeparamref name="TResponse"/>
    /// or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.
    /// </summary>
    public Task<RestResult<TResponse, TError>> GetAsync<TResponse, TError>(
        string path,
        IEnumerable<KeyValuePair<string, string?>>? query,
        CancellationToken cancellationToken) =>
        GetAsync(path, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), query, cancellationToken);

    // ---------- POST ----------

    /// <summary>Sends a POST request with a JSON body and verifies a 2xx response.</summary>
    public async Task PostAsync<TRequest>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Post, path, body, requestTypeInfo);
        await SendNoBodyCoreAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a POST request with a JSON body and deserializes the JSON response.</summary>
    public async Task<TResponse> PostAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Post, path, body, requestTypeInfo);
        return await SendCoreAsync(request, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a POST request with a JSON body and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public async Task<RestResult<TResponse, TError>> PostAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Post, path, body, requestTypeInfo);
        return await SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a POST request with a JSON body using the configured <see cref="JsonContext"/>.</summary>
    public Task PostAsync<TRequest>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PostAsync(path, body, ResolveTypeInfo<TRequest>(), cancellationToken);

    /// <summary>Sends a POST request with a JSON body and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PostAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PostAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), cancellationToken);

    /// <summary>Sends a POST request with a JSON body and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PostAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PostAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken);

    // ---------- PUT ----------

    /// <summary>Sends a PUT request with a JSON body and verifies a 2xx response.</summary>
    public async Task PutAsync<TRequest>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Put, path, body, requestTypeInfo);
        await SendNoBodyCoreAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PUT request with a JSON body and deserializes the JSON response.</summary>
    public async Task<TResponse> PutAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Put, path, body, requestTypeInfo);
        return await SendCoreAsync(request, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PUT request with a JSON body and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public async Task<RestResult<TResponse, TError>> PutAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Put, path, body, requestTypeInfo);
        return await SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PUT request with a JSON body using the configured <see cref="JsonContext"/>.</summary>
    public Task PutAsync<TRequest>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PutAsync(path, body, ResolveTypeInfo<TRequest>(), cancellationToken);

    /// <summary>Sends a PUT request with a JSON body and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PutAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PutAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), cancellationToken);

    /// <summary>Sends a PUT request with a JSON body and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PutAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PutAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken);

    // ---------- PATCH ----------

    /// <summary>Sends a PATCH request with a JSON body and verifies a 2xx response.</summary>
    public Task PatchAsync<TRequest>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        CancellationToken cancellationToken) =>
        PatchAsync(path, body, requestTypeInfo, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with a JSON body and an optional <c>If-Match</c> precondition, and verifies a 2xx response.</summary>
    public async Task PatchAsync<TRequest>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Patch, path, body, requestTypeInfo);
        ApplyIfMatch(request, ifMatch);
        await SendNoBodyCoreAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with a JSON body and deserializes the JSON response.</summary>
    public Task<TResponse> PatchAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken) =>
        PatchAsync(path, body, requestTypeInfo, responseTypeInfo, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with a JSON body and an optional <c>If-Match</c> precondition, and deserializes the JSON response.</summary>
    public async Task<TResponse> PatchAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Patch, path, body, requestTypeInfo);
        ApplyIfMatch(request, ifMatch);
        return await SendCoreAsync(request, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with a JSON body and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken) =>
        PatchAsync(path, body, requestTypeInfo, responseTypeInfo, errorTypeInfo, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with a JSON body and an optional <c>If-Match</c> precondition, and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public async Task<RestResult<TResponse, TError>> PatchAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        using var request = CreateJsonRequest(HttpMethod.Patch, path, body, requestTypeInfo);
        ApplyIfMatch(request, ifMatch);
        return await SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with a JSON body using the configured <see cref="JsonContext"/>.</summary>
    public Task PatchAsync<TRequest>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PatchAsync(path, body, ResolveTypeInfo<TRequest>(), cancellationToken);

    /// <summary>Sends a PATCH request with a JSON body and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PatchAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PatchAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), cancellationToken);

    /// <summary>Sends a PATCH request with a JSON body and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        CancellationToken cancellationToken) =>
        PatchAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken);


    /// <summary>Sends a PATCH request with a JSON body and an optional <c>If-Match</c> precondition using the configured <see cref="JsonContext"/>.</summary>
    public Task PatchAsync<TRequest>(
        string path,
        TRequest body,
        CancellationToken cancellationToken,
        string? ifMatch) =>
        PatchAsync(path, body, ResolveTypeInfo<TRequest>(), cancellationToken, ifMatch);

    /// <summary>Sends a PATCH request with a JSON body and an optional <c>If-Match</c> precondition, and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PatchAsync<TRequest, TResponse>(
        string path,
        TRequest body,
        CancellationToken cancellationToken,
        string? ifMatch) =>
        PatchAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), cancellationToken, ifMatch);

    /// <summary>Sends a PATCH request with a JSON body and an optional <c>If-Match</c> precondition, and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchAsync<TRequest, TResponse, TError>(
        string path,
        TRequest body,
        CancellationToken cancellationToken,
        string? ifMatch) =>
        PatchAsync(path, body, ResolveTypeInfo<TRequest>(), ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken, ifMatch);


    // ---------- PatchMergeAsync ----------

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and verifies a 2xx response.</summary>
    public Task PatchMergeAsync(
        string path,
        JsonMergePatch patch,
        CancellationToken cancellationToken) =>
        PatchMergeAsync(path, patch, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and an optional <c>If-Match</c> precondition, and verifies a 2xx response.</summary>
    public async Task PatchMergeAsync(
        string path,
        JsonMergePatch patch,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        using var request = CreatePatchRequest(path, patch, "application/merge-patch+json", ifMatch);
        await SendNoBodyCoreAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and deserializes the JSON response using <paramref name="responseTypeInfo"/>.</summary>
    public Task<TResponse> PatchMergeAsync<TResponse>(
        string path,
        JsonMergePatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken) =>
        PatchMergeAsync(path, patch, responseTypeInfo, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and an optional <c>If-Match</c> precondition, and deserializes the JSON response using <paramref name="responseTypeInfo"/>.</summary>
    public async Task<TResponse> PatchMergeAsync<TResponse>(
        string path,
        JsonMergePatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        using var request = CreatePatchRequest(path, patch, "application/merge-patch+json", ifMatch);
        return await SendCoreAsync(request, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchMergeAsync<TResponse, TError>(
        string path,
        JsonMergePatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken) =>
        PatchMergeAsync(path, patch, responseTypeInfo, errorTypeInfo, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and an optional <c>If-Match</c> precondition, and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public async Task<RestResult<TResponse, TError>> PatchMergeAsync<TResponse, TError>(
        string path,
        JsonMergePatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        using var request = CreatePatchRequest(path, patch, "application/merge-patch+json", ifMatch);
        return await SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PatchMergeAsync<TResponse>(
        string path,
        JsonMergePatch patch,
        CancellationToken cancellationToken) =>
        PatchMergeAsync(path, patch, ResolveTypeInfo<TResponse>(), cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and an optional <c>If-Match</c> precondition, and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PatchMergeAsync<TResponse>(
        string path,
        JsonMergePatch patch,
        CancellationToken cancellationToken,
        string? ifMatch) =>
        PatchMergeAsync(path, patch, ResolveTypeInfo<TResponse>(), cancellationToken, ifMatch);

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchMergeAsync<TResponse, TError>(
        string path,
        JsonMergePatch patch,
        CancellationToken cancellationToken) =>
        PatchMergeAsync(path, patch, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/merge-patch+json</c> and an optional <c>If-Match</c> precondition, and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchMergeAsync<TResponse, TError>(
        string path,
        JsonMergePatch patch,
        CancellationToken cancellationToken,
        string? ifMatch) =>
        PatchMergeAsync(path, patch, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken, ifMatch);


    // ---------- PatchJsonAsync ----------

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and verifies a 2xx response.</summary>
    public Task PatchJsonAsync(
        string path,
        JsonPatch patch,
        CancellationToken cancellationToken) =>
        PatchJsonAsync(path, patch, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and an optional <c>If-Match</c> precondition, and verifies a 2xx response.</summary>
    public async Task PatchJsonAsync(
        string path,
        JsonPatch patch,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        using var request = CreatePatchRequest(path, patch, "application/json-patch+json", ifMatch);
        await SendNoBodyCoreAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and deserializes the JSON response using <paramref name="responseTypeInfo"/>.</summary>
    public Task<TResponse> PatchJsonAsync<TResponse>(
        string path,
        JsonPatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken) =>
        PatchJsonAsync(path, patch, responseTypeInfo, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and an optional <c>If-Match</c> precondition, and deserializes the JSON response using <paramref name="responseTypeInfo"/>.</summary>
    public async Task<TResponse> PatchJsonAsync<TResponse>(
        string path,
        JsonPatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        using var request = CreatePatchRequest(path, patch, "application/json-patch+json", ifMatch);
        return await SendCoreAsync(request, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchJsonAsync<TResponse, TError>(
        string path,
        JsonPatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken) =>
        PatchJsonAsync(path, patch, responseTypeInfo, errorTypeInfo, cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and an optional <c>If-Match</c> precondition, and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/>.</summary>
    public async Task<RestResult<TResponse, TError>> PatchJsonAsync<TResponse, TError>(
        string path,
        JsonPatch patch,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken,
        string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        using var request = CreatePatchRequest(path, patch, "application/json-patch+json", ifMatch);
        return await SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PatchJsonAsync<TResponse>(
        string path,
        JsonPatch patch,
        CancellationToken cancellationToken) =>
        PatchJsonAsync(path, patch, ResolveTypeInfo<TResponse>(), cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and an optional <c>If-Match</c> precondition, and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PatchJsonAsync<TResponse>(
        string path,
        JsonPatch patch,
        CancellationToken cancellationToken,
        string? ifMatch) =>
        PatchJsonAsync(path, patch, ResolveTypeInfo<TResponse>(), cancellationToken, ifMatch);

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchJsonAsync<TResponse, TError>(
        string path,
        JsonPatch patch,
        CancellationToken cancellationToken) =>
        PatchJsonAsync(path, patch, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken, ifMatch: null);

    /// <summary>Sends a PATCH request with <c>application/json-patch+json</c> and an optional <c>If-Match</c> precondition, and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PatchJsonAsync<TResponse, TError>(
        string path,
        JsonPatch patch,
        CancellationToken cancellationToken,
        string? ifMatch) =>
        PatchJsonAsync(path, patch, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken, ifMatch);

    // ---------- DELETE ----------

    /// <summary>Sends a DELETE request and verifies a 2xx response.</summary>
    public async Task DeleteAsync(
        string path,
        IEnumerable<KeyValuePair<string, string?>>? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var requestUri = RestUri.AppendQuery(path, query);
        using var request = new HttpRequestMessage(HttpMethod.Delete, requestUri);
        await SendNoBodyCoreAsync(request, cancellationToken).ConfigureAwait(false);
    }

    // ---------- POST FORM ----------

    /// <summary>Sends an <c>application/x-www-form-urlencoded</c> POST request and verifies a 2xx response.</summary>
    public async Task PostFormAsync(
        string path,
        IEnumerable<KeyValuePair<string, string>> formFields,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(formFields);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        await SendNoBodyCoreAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends an <c>application/x-www-form-urlencoded</c> POST request and deserializes the JSON response.</summary>
    public async Task<TResponse> PostFormAsync<TResponse>(
        string path,
        IEnumerable<KeyValuePair<string, string>> formFields,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(formFields);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        return await SendCoreAsync(request, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends an <c>application/x-www-form-urlencoded</c> POST request and returns either <typeparamref name="TResponse"/>
    /// or <typeparamref name="TError"/>.
    /// </summary>
    public async Task<RestResult<TResponse, TError>> PostFormAsync<TResponse, TError>(
        string path,
        IEnumerable<KeyValuePair<string, string>> formFields,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(formFields);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(formFields),
        };
        return await SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends an <c>application/x-www-form-urlencoded</c> POST request and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> PostFormAsync<TResponse>(
        string path,
        IEnumerable<KeyValuePair<string, string>> formFields,
        CancellationToken cancellationToken) =>
        PostFormAsync(path, formFields, ResolveTypeInfo<TResponse>(), cancellationToken);

    /// <summary>Sends an <c>application/x-www-form-urlencoded</c> POST request and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> PostFormAsync<TResponse, TError>(
        string path,
        IEnumerable<KeyValuePair<string, string>> formFields,
        CancellationToken cancellationToken) =>
        PostFormAsync(path, formFields, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken);

    // ---------- SEND ----------

    /// <summary>Sends <paramref name="request"/> and verifies a 2xx response. The caller owns disposal of <paramref name="request"/>.</summary>
    public Task SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendNoBodyCoreAsync(request, cancellationToken);
    }

    /// <summary>Sends <paramref name="request"/> and deserializes the JSON response using <paramref name="responseTypeInfo"/>.</summary>
    public Task<TResponse> SendAsync<TResponse>(
        HttpRequestMessage request,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        return SendCoreAsync(request, responseTypeInfo, cancellationToken);
    }

    /// <summary>
    /// Sends <paramref name="request"/> and returns either <typeparamref name="TResponse"/> on 2xx or <typeparamref name="TError"/>
    /// on a non-2xx JSON response matching <paramref name="errorTypeInfo"/>.
    /// </summary>
    public Task<RestResult<TResponse, TError>> SendAsync<TResponse, TError>(
        HttpRequestMessage request,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        ArgumentNullException.ThrowIfNull(errorTypeInfo);
        return SendCoreAsync(request, responseTypeInfo, errorTypeInfo, cancellationToken);
    }

    /// <summary>Sends <paramref name="request"/> and deserializes the JSON response using the configured <see cref="JsonContext"/>.</summary>
    public Task<TResponse> SendAsync<TResponse>(
        HttpRequestMessage request,
        CancellationToken cancellationToken) =>
        SendAsync(request, ResolveTypeInfo<TResponse>(), cancellationToken);

    /// <summary>Sends <paramref name="request"/> and returns either <typeparamref name="TResponse"/> or <typeparamref name="TError"/> using the configured <see cref="JsonContext"/>.</summary>
    public Task<RestResult<TResponse, TError>> SendAsync<TResponse, TError>(
        HttpRequestMessage request,
        CancellationToken cancellationToken) =>
        SendAsync(request, ResolveTypeInfo<TResponse>(), ResolveTypeInfo<TError>(), cancellationToken);

    // ---------- CORE ----------


    private static HttpRequestMessage CreatePatchRequest(string path, JsonMergePatch patch, string mediaType, string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return CreatePatchRequest(path, patch.ToUtf8Bytes(), mediaType, ifMatch);
    }

    private static HttpRequestMessage CreatePatchRequest(string path, JsonPatch patch, string mediaType, string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return CreatePatchRequest(path, patch.ToUtf8Bytes(), mediaType, ifMatch);
    }

    private static HttpRequestMessage CreatePatchRequest(string path, byte[] bytes, string mediaType, string? ifMatch)
    {
        ArgumentNullException.ThrowIfNull(path);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        var request = new HttpRequestMessage(HttpMethod.Patch, path) { Content = content };
        ApplyIfMatch(request, ifMatch);
        return request;
    }

    private static void ApplyIfMatch(HttpRequestMessage request, string? ifMatch)
    {
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }
    }

    private JsonTypeInfo<T> ResolveTypeInfo<T>()
    {
        if (JsonContext is null)
        {
            throw new InvalidOperationException(
                $"No JsonSerializerContext is configured on WorkerRestClient. Pass a JsonTypeInfo<{typeof(T).Name}> explicitly or register the client with a JsonSerializerContext.");
        }

        if (JsonContext.GetTypeInfo(typeof(T)) is JsonTypeInfo<T> typeInfo)
        {
            return typeInfo;
        }

        throw new InvalidOperationException(
            $"Type '{typeof(T).FullName}' is not registered on JsonSerializerContext '{JsonContext.GetType().Name}'. Add [JsonSerializable(typeof({typeof(T).Name}))] to the context.");
    }

    private static HttpRequestMessage CreateJsonRequest<TRequest>(
        HttpMethod method,
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo) =>
        new(method, path)
        {
            Content = JsonContent.Create(body, requestTypeInfo),
        };

    private async Task SendNoBodyCoreAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _logger?.LogDebug("REST {Method} {Uri}", request.Method, SanitizeUri(request.RequestUri));
        using var response = await HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateExceptionAsync(request, response, body: null, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<TResponse> SendCoreAsync<TResponse>(
        HttpRequestMessage request,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken)
    {
        _logger?.LogDebug("REST {Method} {Uri}", request.Method, SanitizeUri(request.RequestUri));
        using var response = await HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateExceptionAsync(request, response, body: null, cancellationToken).ConfigureAwait(false);
        }

        var value = await response.Content.ReadFromJsonAsync(responseTypeInfo, cancellationToken).ConfigureAwait(false);
        if (value is null)
        {
            var safeUri = SanitizeUri(response.RequestMessage?.RequestUri ?? request.RequestUri);
            throw new RestClientException(
                $"HTTP {(int)response.StatusCode} ({response.StatusCode}) returned a null JSON payload.",
                response.StatusCode,
                safeUri);
        }

        return value;
    }

    private async Task<RestResult<TResponse, TError>> SendCoreAsync<TResponse, TError>(
        HttpRequestMessage request,
        JsonTypeInfo<TResponse> responseTypeInfo,
        JsonTypeInfo<TError> errorTypeInfo,
        CancellationToken cancellationToken)
    {
        _logger?.LogDebug("REST {Method} {Uri}", request.Method, SanitizeUri(request.RequestUri));
        using var response = await HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            var value = await response.Content.ReadFromJsonAsync(responseTypeInfo, cancellationToken).ConfigureAwait(false);
            if (value is null)
            {
                var safeUri = SanitizeUri(response.RequestMessage?.RequestUri ?? request.RequestUri);
                throw new RestClientException(
                    $"HTTP {(int)response.StatusCode} ({response.StatusCode}) returned a null JSON payload.",
                    response.StatusCode,
                    safeUri);
            }

            return RestResult<TResponse, TError>.Success(response.StatusCode, value);
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (IsJsonContentType(response.Content.Headers.ContentType?.MediaType) && !string.IsNullOrWhiteSpace(body))
        {
            try
            {
                var error = JsonSerializer.Deserialize(body, errorTypeInfo);
                if (error is not null)
                {
                    return RestResult<TResponse, TError>.Failure(response.StatusCode, error);
                }
            }
            catch (JsonException)
            {
                // Fall through to RestClientException with redacted snippet.
            }
        }

        throw await CreateExceptionAsync(request, response, body, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RestClientException> CreateExceptionAsync(
        HttpRequestMessage request,
        HttpResponseMessage response,
        string? body,
        CancellationToken cancellationToken)
    {
        body ??= await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var snippet = FormatSnippet(body);
        var safeUri = SanitizeUri(response.RequestMessage?.RequestUri ?? request.RequestUri);
        var message = string.IsNullOrEmpty(snippet)
            ? $"HTTP {(int)response.StatusCode} ({response.StatusCode})."
            : $"HTTP {(int)response.StatusCode} ({response.StatusCode}). {snippet}";

        return new RestClientException(
            message,
            response.StatusCode,
            safeUri,
            string.IsNullOrEmpty(snippet) ? null : snippet);
    }

    private string FormatSnippet(string body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return string.Empty;
        }

        var redacted = _redactor is not null ? _redactor.Redact(body) : body;
        return redacted.Length > MaxErrorSnippetLength
            ? redacted[..MaxErrorSnippetLength]
            : redacted;
    }

    private static bool IsJsonContentType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return false;
        }

        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("text/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private static Uri? SanitizeUri(Uri? uri)
    {
        if (uri is null)
        {
            return null;
        }

        if (!uri.IsAbsoluteUri)
        {
            var raw = uri.OriginalString;
            var cut = raw.IndexOfAny(['?', '#']);
            return cut >= 0 ? new Uri(raw[..cut], UriKind.Relative) : uri;
        }

        if (string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment))
        {
            return uri;
        }

        var builder = new UriBuilder(uri)
        {
            UserName = string.Empty,
            Password = string.Empty,
            Query = string.Empty,
            Fragment = string.Empty,
        };
        return builder.Uri;
    }
}

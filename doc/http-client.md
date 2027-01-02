# HTTP and AOT REST Clients

`WorkerKit.Hosting.Http` provides an AOT-compatible REST client (`WorkerRestClient`) alongside declarative authentication (`Auth`), TLS/mTLS (`Tls`), and resilience (`Resilience`) configuration on `HttpClientEndpointOptions`.

## Choosing an HTTP client

| | `AddRestClient` | `AddWorkerHttpClient` | `AddResilientJsonClient` | `AddStreamingClient` |
| --- | --- | --- | --- | --- |
| Native AOT and trimming | Compatible when JSON uses source generation. Binds options without reflection. | Compatible when your code avoids reflection. Binds options without reflection. | **Not compatible.** Options binding and validation use reflection (`RequiresUnreferencedCode`, `RequiresDynamicCode`). | **Not compatible.** Options binding and validation use reflection (`RequiresUnreferencedCode`, `RequiresDynamicCode`). |
| What is registered | Typed `TClient`, or a named `WorkerRestClient`. Both get the HTTP pipeline and `IWorkerRestClientFactory`. Adds `Accept: application/json` when no `Accept` header is set. Binds `HttpClientEndpointOptions`. | Named `HttpClient` with the HTTP pipeline. Add a typed client with `AddTypedClient`. Binds `HttpClientEndpointOptions`. | Typed `TClient` backed by an `HttpClient`. Binds your custom `TOptions` derived from `HttpClientEndpointOptions`. | Typed `TClient` backed by an `HttpClient`, with TLS and authentication. Binds your custom `TOptions` derived from `HttpClientEndpointOptions`. `BaseAddress` is optional. |
| JSON | `WorkerRestClient` serializes and deserializes with an explicit `JsonTypeInfo<T>` or the registered source-generated `JsonSerializerContext`. | None built in. Handle JSON yourself, with `JsonTypeInfo<T>` for AOT. | None built in, despite the name. Handle JSON yourself. | None built in. Read the body stream with `SendStreamingAsync` or `GetStreamAsync`. |
| Resilience and buffering | Standard resilience: retries, attempt and total timeouts, circuit breaker, rate limiting. `WorkerRestClient` reads the whole body. The total timeout covers reading the body. | Same standard resilience pipeline. The resilience handler buffers the body; the default HttpClient call reads it fully. The total timeout covers reading the body. | Same standard resilience pipeline. The resilience handler buffers the body; the default HttpClient call reads it fully. The total timeout covers reading the body. | No resilience handler: no retries, circuit breaker, or total timeout. The body is not buffered when read as a stream. Only the connection timeout applies. |
| Exception on timeout | `TaskCanceledException` with an inner `TimeoutException`, whether resilience is enabled or disabled. | `TaskCanceledException` with an inner `TimeoutException`, whether resilience is enabled or disabled. | Polly `TimeoutRejectedException` when resilience is enabled. `TaskCanceledException` with an inner `TimeoutException` when it is disabled. | No total-timeout exception. The caller cancels with the request token. A connection timeout from `AttemptTimeoutSeconds` surfaces as the underlying `HttpClient` error. |
| When to use | Default choice for JSON REST APIs, including Native AOT. | Custom or non-JSON clients that need the shared pipeline, or extra message handlers. | Existing non-AOT clients, or clients that bind a custom options type. | Large downloads and long transfers. The generic overload is obsolete; use the named or typed overloads. |

## Migrating from the reflection-based HTTP clients

`AddResilientJsonClient<TClient, TImplementation, TOptions>` and the generic `AddStreamingClient<TClient, TImplementation, TOptions>` are obsolete since 0.5 and are planned for removal before 1.0. They keep working in 0.5 and report the compiler warning CS0618. Their exception behavior is unchanged while they are obsolete.

### `AddResilientJsonClient` to `AddRestClient`

Before:

```csharp
services.AddResilientJsonClient<IPartnerClient, PartnerClient, PartnerOptions>(
    configuration.GetSection("Partner"));
```

After, with a typed client that injects `WorkerRestClient`:

```csharp
services.AddRestClient<IPartnerClient, RestPartnerClient>(
    configuration.GetSection("Partner"),
    PartnerJsonContext.Default);
```

To keep injecting `HttpClient`, register a named client and add the typed client:

```csharp
services.AddWorkerHttpClient("partner", configuration.GetSection("Partner"))
    .AddTypedClient<IPartnerClient, PartnerClient>();
```

Differences:

- **Injected type.** `AddResilientJsonClient` injects `HttpClient`. Typed `AddRestClient` injects `WorkerRestClient`, which also exposes `WorkerRestClient.HttpClient`. `AddWorkerHttpClient(...).AddTypedClient<TClient, TImplementation>()` keeps `HttpClient` injection.
- **Exceptions.** `AddResilientJsonClient` throws the Polly exceptions `TimeoutRejectedException`, `BrokenCircuitException`, and `RateLimiterRejectedException` while resilience is enabled. `AddRestClient` and `AddWorkerHttpClient` translate them: a timeout becomes `TaskCanceledException` with an inner `TimeoutException`, and an open circuit or a rejected rate-limiter lease becomes `HttpRequestException` with the Polly exception in the inner chain. Callers that catch Polly exceptions must change their `catch` blocks.
- **Options type.** `AddRestClient` and `AddWorkerHttpClient` bind only `HttpClientEndpointOptions`. When `TOptions` adds properties, register the derived type separately with [`AddBoundOptions`](aot.md#binding-options-without-reflection). The configuration keys stay the same when the same section is used. The client injects `IOptionsMonitor<TOptions>` to read the extra properties.

```csharp
services.AddBoundOptions<PartnerOptions>(
    configuration.GetSection("Partner"),
    static (options, section) => section.Bind(options));
services.AddSingleton<IValidateOptions<PartnerOptions>, PartnerOptionsValidator>();
services.AddSingleton<IValidateOptions<PartnerOptions>>(
    new HttpClientEndpointOptionsValidator<PartnerOptions>(requireBaseAddress: true));
```

- **JSON.** Neither registration serializes JSON. `WorkerRestClient` adds helpers that take a source-generated `JsonTypeInfo<T>`.

### Generic `AddStreamingClient` to the named or typed overloads

The named `AddStreamingClient(name, section)` and the typed `AddStreamingClient<TClient, TImplementation>(section)` bind `HttpClientEndpointOptions` without reflection. They keep the streaming behavior: no resilience handler, infinite `HttpClient.Timeout`, optional `BaseAddress`, TLS, and authentication. Both have an overload with `configureDefaults` and `configure` callbacks.

```csharp
// Named client, resolved with IHttpClientFactory.CreateClient("download").
services.AddStreamingClient("download", configuration.GetSection("Download"));

// Named client with a typed client that injects HttpClient.
services.AddStreamingClient("download", configuration.GetSection("Download"))
    .AddTypedClient<IDownloadClient, DownloadClient>();

// Typed client named typeof(IDownloadClient).Name.
services.AddStreamingClient<IDownloadClient, DownloadClient>(configuration.GetSection("Download"));
```

The new overloads store named `HttpClientEndpointOptions`, separate from the named options of REST clients, so a streaming client without `BaseAddress` stays valid when REST clients are registered too. Extra properties of a derived streaming options type move to `AddBoundOptions`.

## Native AOT registration (`AddRestClient`)

`AddRestClient` binds `HttpClientEndpointOptions` without reflection, validates it on startup and in `check-config`, configures `SocketsHttpHandler` (TLS, mTLS, automatic decompression, pooled connection lifetime), attaches an `IOptionsMonitor`-backed auth handler, and adds `Microsoft.Extensions.Http.Resilience`.

### 1. Define a source-generated `JsonSerializerContext`

```csharp
using System.Text.Json.Serialization;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WeatherRequest))]
[JsonSerializable(typeof(WeatherResponse))]
[JsonSerializable(typeof(ApiProblem))]
internal sealed partial class WeatherJsonContext : JsonSerializerContext;
```

### 2. Register a typed or named client

```csharp
// Typed client (injects WorkerRestClient)
builder.Services.AddRestClient<IWeatherClient, WeatherClient>(
    builder.Configuration.GetSection("WeatherApi"),
    WeatherJsonContext.Default);

// Named client (resolve via IWorkerRestClientFactory or [FromKeyedServices("weather")])
builder.Services.AddRestClient(
    "weather",
    builder.Configuration.GetSection("WeatherApi"),
    WeatherJsonContext.Default);
```

## Named HTTP pipeline (`AddWorkerHttpClient`)

`AddWorkerHttpClient(name, section)` registers the same pipeline as `AddRestClient`: options bound from the section without reflection, validation on startup and in `check-config`, TLS, authentication, and the standard resilience handler. It does not register `WorkerRestClient` or `IWorkerRestClientFactory`, and it does not add a default `Accept: application/json` header. Resolve the client with `IHttpClientFactory.CreateClient(name)`, or call `AddTypedClient<T>` on the returned builder. `AddRestClient` builds on this pipeline and adds `WorkerRestClient`.

Both methods accept two optional callbacks:

- `configureDefaults` runs before the section is bound, so configured values override it. It runs again on every configuration reload.
- `configure` runs after the section is bound and before validation.

```csharp
services.AddWorkerHttpClient(
    "billing",
    builder.Configuration.GetSection("Billing"),
    configureDefaults: options => options.BaseAddress = "https://billing.example/",
    configure: options => options.Resilience.TotalRequestTimeoutSeconds = 5)
    .AddHttpMessageHandler<BillingHeadersHandler>()
    .AddTypedClient<BillingGateway>();
```

Handlers added to the returned builder run inside the resilience handler, once per attempt.

### Retries, disabling resilience, and short timeouts

- `Resilience:MaxRetryAttempts` accepts 0 through 10. Zero disables retries and keeps the timeouts and the circuit breaker.
- `Resilience:RetryUnsafeMethods` defaults to `false`: POST, PUT, PATCH, DELETE, and CONNECT requests are not retried. Set it to `true` to retry them as well. This applies to `AddWorkerHttpClient`, `AddRestClient`, and `AddResilientJsonClient`, which share these retry rules. `AddResilientJsonClient` shipped in `0.3.0-preview`, where unsafe methods were retried as well. To keep the `0.3.0-preview` behavior, set `Resilience:RetryUnsafeMethods` to `true`.
- `Resilience:Enabled` defaults to `true`. When the effective value after both callbacks is `false`, the resilience strategies do nothing: there are no retries, resilience timeouts, circuit breaker, or rate limiting (the standard handler otherwise limits concurrency to 1000 requests by default). In this case `HttpClient.Timeout` is `TotalRequestTimeoutSeconds`. This applies to `AddWorkerHttpClient`, `AddRestClient`, and `AddResilientJsonClient`. The relationships between the timeouts and the circuit-breaker sampling window are not validated then, and retry and circuit-breaker settings are not checked.
- Even with `Resilience:Enabled` set to `false`, `TotalRequestTimeoutSeconds` must be between 1 and 600 and `AttemptTimeoutSeconds` must be between 1 and 300. The default primary handler of every client still uses `AttemptTimeoutSeconds` as its connection timeout. `AddStreamingClient` never adds the resilience handler: regardless of `Resilience:Enabled`, its `HttpClient.Timeout` remains infinite and `AttemptTimeoutSeconds` remains its connection timeout.

A short total timeout must still satisfy the resilience rules: when retries are enabled, the total timeout must be greater than the attempt timeout, and the circuit-breaker sampling window must be at least twice the attempt timeout. When `Resilience:MaxRetryAttempts` is 0, `TotalRequestTimeoutSeconds` may be less than or equal to `AttemptTimeoutSeconds`. If the configured attempt timeout is longer than the total timeout, the effective attempt timeout is the total timeout. The sampling-window rule still uses the configured `AttemptTimeoutSeconds`. For a 5-second total timeout:

```json
"Billing": {
  "BaseAddress": "https://billing.example/",
  "Resilience": {
    "AttemptTimeoutSeconds": 2,
    "TotalRequestTimeoutSeconds": 5,
    "CircuitBreakerSamplingSeconds": 4
  }
}
```

### Response body and the total timeout

`AddWorkerHttpClient`, `AddRestClient`, and `AddResilientJsonClient` apply `Resilience:TotalRequestTimeoutSeconds` from the start of the send until the response body has been read. This includes a body that stalls or arrives slowly after the response headers, both when `SendAsync` buffers the body (`ResponseContentRead`, the default) and when the caller reads the body after `ResponseHeadersRead`. The limit applies whether `Resilience:Enabled` is `true` or `false`. When resilience is enabled, `HttpClient.Timeout` stays infinite, so it does not race this deadline.

A timeout while the body is read is reported the same way as a timeout before the headers: `AddWorkerHttpClient` and `AddRestClient` throw `TaskCanceledException` with an inner `TimeoutException`. `AddResilientJsonClient` throws `TimeoutRejectedException` when resilience is enabled, and `TaskCanceledException` with an inner `TimeoutException` when resilience is disabled. Cancellation requested by the caller is not reported as a timeout. A body timeout happens outside the retry strategy, so the request is not sent again, including POST when `RetryUnsafeMethods` is `true`.

**Behavior change:** a legitimate response whose body is still being read when the total limit expires now times out. Previously that read could continue until the server finished the body. Use `AddStreamingClient` for long transfers. `AddStreamingClient` does not apply this deadline.

Timeouts that happen before the response headers keep the exceptions they produced before this change.

### Resilience exceptions

Outside the resilience handler, Polly exceptions are translated for both `AddWorkerHttpClient` and `AddRestClient`:

- A timeout (`TimeoutRejectedException`) becomes `TaskCanceledException` with an inner `TimeoutException`, the same shape `HttpClient` uses for its own timeout. The Polly exception stays inside that `TimeoutException`.
- An open circuit (`BrokenCircuitException`) or a rejected rate-limiter lease (`RateLimiterRejectedException`) becomes `HttpRequestException` with the original exception as its inner exception.
- Cancellation requested by the caller is not changed.

`AddResilientJsonClient`, which shipped in `0.3.0-preview`, does not translate these exceptions and continues to throw the original Polly exceptions. With `Resilience:Enabled` set to `false`, its timeout comes from `HttpClient.Timeout` and is reported as `TaskCanceledException` with an inner `TimeoutException`.

## Calling endpoints with `WorkerRestClient`

`WorkerRestClient` supports both **explicit `JsonTypeInfo<T>`** overloads (compile-time verified for AOT) and **context-backed** convenience overloads (when registered with a `JsonSerializerContext`):

```csharp
// Explicit JsonTypeInfo<T> with structured query parameters
KeyValuePair<string, string?>[] query =
[
    new("latitude", "50.08"),
    new("longitude", "14.43"),
    new("optional", null), // omitted automatically
];

var forecast = await restClient.GetAsync(
    "forecast",
    WeatherJsonContext.Default.WeatherResponse,
    query,
    cancellationToken);

// Context-backed convenience overload
var created = await restClient.PostAsync<WeatherRequest, WeatherResponse>(
    "alerts",
    request,
    cancellationToken);

// application/x-www-form-urlencoded POST (e.g. OAuth token endpoints, Twilio SMS)
await restClient.PostFormAsync(
    "messages",
    [
        new KeyValuePair<string, string>("To", "+420123456789"),
        new KeyValuePair<string, string>("Body", "Hello"),
    ],
    cancellationToken);
```

Use `RestUri.AppendQuery(path, query)` whenever you need the same escaping and null-filtering rules manually. For custom per-request headers (such as idempotency keys or webhook/CloudEvents headers), construct an `HttpRequestMessage` and call `SendAsync`.

## PATCH: JSON Merge Patch, JSON Patch, and `If-Match`

`WorkerRestClient` supports three PATCH styles. Every PATCH method accepts an optional `If-Match` value for optimistic concurrency; pass it after the `CancellationToken`. The header is sent only when the value is not null or white space, and the value is sent exactly as supplied (include quotes for a strong ETag, for example `"\"v1\""`).

| Method | Body | `Content-Type` |
| --- | --- | --- |
| `PatchAsync` | JSON DTO serialized with `JsonTypeInfo<TRequest>` or the registered context | `application/json` |
| `PatchMergeAsync` | `JsonMergePatch` | `application/merge-patch+json` |
| `PatchJsonAsync` | `JsonPatch` | `application/json-patch+json` |

Each style has a no-body overload, a `<TResponse>` overload, and a `<TResponse, TError>` overload that returns `RestResult<TResponse, TError>`. Response and error types can be passed as explicit `JsonTypeInfo<T>` arguments or resolved from the registered `JsonSerializerContext`.

### JSON Merge Patch (RFC 7396)

`JsonMergePatch` is a reflection-free builder. A property that is not mentioned stays unchanged, `Clear` writes JSON `null` so the server removes the property, and `Set` writes a new value. Setting the same property twice keeps the last value.

```csharp
var patch = JsonMergePatch.Create()
    .Set("name", "Renamed")
    .Set("retries", 3)
    .Clear("description")                                   // "description": null
    .Set("address", JsonMergePatch.Create().Set("city", "Praha"))
    .Set("tags", new[] { "a", "b" }, AppJsonContext.Default.StringArray);

await restClient.PatchMergeAsync("items/42", patch, cancellationToken, "\"v7\"");
```

### JSON Patch (RFC 6902)

`JsonPatch` builds an ordered array of operations: `Add`, `Remove`, `Replace`, `Move`, `Copy`, and `Test`. Use `AddNull`, `ReplaceNull`, and `TestNull` to use JSON `null` as the value. Paths and `from` values are JSON Pointers (RFC 6901): the empty string addresses the whole document, and any other pointer must start with `/`. Invalid pointers throw `ArgumentException` when the operation is added.

```csharp
var patch = JsonPatch.Create()
    .Test("/version", 7)
    .Replace("/name", "Renamed")
    .Add("/tags/-", "new")
    .Remove("/obsolete")
    .Move("/draft", "/published")
    .Copy("/published", "/backup");

var result = await restClient.PatchJsonAsync<Item, ApiProblem>(
    "items/42",
    patch,
    cancellationToken,
    "\"v7\"");
```

## Error handling: `RestClientException` and `RestResult<TValue, TError>`

- **Default overloads** throw `RestClientException : HttpRequestException` on non-2xx responses. `RestClientException` carries:
  - `StatusCode`
  - `RequestUri` (sanitized: query string, fragment, and user info removed)
  - `ResponseBodySnippet` (truncated to 500 characters and redacted via `IRedactor` when available)
- **Typed error overloads** return `RestResult<TValue, TError>`:
  - `2xx` -> `IsSuccess == true`, `Value` populated.
  - Non-`2xx` with a JSON `Content-Type` (`application/json`, `text/json`, or `*+json` such as `application/problem+json`) that deserializes into `TError` -> `IsSuccess == false`, `StatusCode`, `Error` populated without throwing.
  - Non-`2xx` with a non-JSON body (such as an HTML `502 Bad Gateway` from a reverse proxy) or invalid JSON -> throws `RestClientException` with the redacted snippet.

```csharp
var result = await restClient.PostAsync<OrderRequest, OrderResponse, ApiProblem>(
    "orders",
    order,
    cancellationToken);

if (!result.IsSuccess)
{
    logger.LogWarning("Order rejected ({Status}): {Code}", result.StatusCode, result.Error.Code);
    return;
}

var created = result.Value;
```

## Declarative authentication (`Auth`)

Configure `Auth` under the endpoint section. The auth `DelegatingHandler` reads `IOptionsMonitor<HttpClientEndpointOptions>` on every request, so secret rotation via configuration reload takes effect without restarting the process. Per-request headers set explicitly on `HttpRequestMessage` take precedence.

```json
{
  "PartnerApi": {
    "BaseAddress": "https://api.partner.example/v1/",
    "Auth": {
      "Scheme": "Bearer",
      "Token": "set-via-env-or-secret-store",
      "DefaultHeaders": {
        "X-Tenant-Id": "acme"
      }
    }
  }
}
```

Supported `Auth:Scheme` values:

| Scheme | Required properties | Outgoing header |
| --- | --- | --- |
| `None` (default) | — | None |
| `Bearer` | `Token` | `Authorization: Bearer <Token>` |
| `Basic` | `Username`, `Password` | `Authorization: Basic <base64(Username:Password)>` |
| `ApiKey` | `HeaderName`, `ApiKey` | `<HeaderName>: <ApiKey>` |

Secret fields (`Auth:Token`, `Auth:Password`, `Auth:ApiKey`, `Tls:ClientCertificatePassword`) match WorkerKit's secret key rules and are masked by `check-config` and redacted by `IRedactor`.

## TLS, custom CA, pinning, and mTLS (`Tls`)

Configure `Tls` under the same endpoint section:

```json
{
  "PartnerApi": {
    "BaseAddress": "https://edge.internal.example/",
    "Tls": {
      "CaCertificatePath": "/etc/workerkit/certs/corp-ca.pem",
      "ClientCertificatePath": "/etc/workerkit/certs/client.pem",
      "ClientCertificateKeyPath": "/etc/workerkit/certs/client.key",
      "ClientCertificatePassword": "",
      "PinnedServerThumbprints": [
        "AA:BB:CC:..."
      ],
      "AllowUntrustedServerCertificate": false
    }
  }
}
```

- **Custom CA (`CaCertificatePath`):** Validates the server chain against the PEM CA bundle using `X509ChainTrustMode.CustomRootTrust`. Hostname mismatches (`RemoteCertificateNameMismatch`) are still rejected unless `AllowUntrustedServerCertificate` is `true`.
- **Mutual TLS (`ClientCertificatePath`):** Supports PEM certificates (combined or with `ClientCertificateKeyPath`, optionally encrypted with `ClientCertificatePassword`) and PKCS#12 (`.pfx`/`.p12`).
- **SHA-256 pinning (`PinnedServerThumbprints`):** Case-insensitive 64-character hex SHA-256 thumbprints (colons, hyphens, and spaces ignored). Works standalone or combined with a custom CA.
- **`AllowUntrustedServerCertificate`:** Defaults to `false`. When `true`, logs a warning and skips server trust validation (for local development or controlled appliances only).

## Validation (`check-config`) and resilience

`HttpClientEndpointOptionsValidator` runs both on startup and during `check-config`:

- Verifies `BaseAddress` (required for `AddRestClient` and `AddResilientJsonClient`, optional for `AddStreamingClient`).
- Verifies required `Auth` credential pairs for the selected scheme and rejects empty `DefaultHeaders` names.
- Verifies that configured `CaCertificatePath` and `ClientCertificatePath` files exist and load cleanly (including private key presence for mTLS), and that every entry in `PinnedServerThumbprints` is a valid 64-character SHA-256 hex string.
- Verifies `Resilience` bounds (`MaxRetryAttempts` 0 through 10, `RetryDelaySeconds`, `AttemptTimeoutSeconds`, `TotalRequestTimeoutSeconds`, circuit-breaker settings), or only the ranges of both timeouts when `Resilience:Enabled` is `false`.

## Samples

- `samples/OpenMeteo`: typed AOT REST client (`OpenMeteoClient`) using `OpenMeteoJsonContext`, `AddRestClient`, and structured query parameters.
- `samples/Outbound`: `TwilioSmsSender` using `AddRestClient`, `Auth` (`Basic`), and `WorkerRestClient.PostFormAsync`, with `Sms:Http` `Auth` and `Tls` configuration in `appsettings.json`.

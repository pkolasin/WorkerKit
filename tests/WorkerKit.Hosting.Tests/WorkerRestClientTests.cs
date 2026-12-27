using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using WorkerKit.Hosting.Configuration;
using WorkerKit.Hosting.Http;
using WorkerKit.Hosting.Security;

namespace WorkerKit.Hosting.Tests;

public sealed class WorkerRestClientTests
{
    [Fact]
    public async Task GetAsync_supports_explicit_type_info_and_query_parameters()
    {
        Uri? capturedUri = null;
        var stub = new StubHttpMessageHandler(request =>
        {
            capturedUri = request.RequestUri;
            return JsonResponse(HttpStatusCode.OK, """{"id":42,"name":"alpha"}""");
        });

        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/v1/") };
        var client = new WorkerRestClient(http);

        var item = await client.GetAsync(
            "items",
            TestRestJsonContext.Default.TestRestItem,
            [
                new KeyValuePair<string, string?>("q", "hello world"),
                new KeyValuePair<string, string?>("empty", null),
            ],
            CancellationToken.None);

        Assert.Equal(42, item.Id);
        Assert.Equal("alpha", item.Name);
        Assert.Equal("https://api.example.com/v1/items?q=hello%20world", capturedUri?.AbsoluteUri);
    }

    [Fact]
    public async Task Context_backed_overloads_support_get_post_put_patch_delete_and_send()
    {
        var methods = new List<(HttpMethod Method, string Path, string? Body)>();
        var stub = new StubHttpMessageHandler(request =>
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            methods.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            return request.Method == HttpMethod.Delete
                ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : JsonResponse(HttpStatusCode.OK, """{"id":7,"name":"updated"}""");
        });

        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);

        var got = await client.GetAsync<TestRestItem>("items/7", CancellationToken.None);
        Assert.Equal(7, got.Id);

        var created = await client.PostAsync<TestRestItem, TestRestItem>("items", new TestRestItem(1, "new"), CancellationToken.None);
        Assert.Equal("updated", created.Name);

        await client.PostAsync("items/notify", new TestRestItem(1, "fire"), CancellationToken.None);

        var replaced = await client.PutAsync<TestRestItem, TestRestItem>("items/7", new TestRestItem(7, "put"), CancellationToken.None);
        Assert.Equal(7, replaced.Id);

        var patched = await client.PatchAsync<TestRestItem, TestRestItem>("items/7", new TestRestItem(7, "patch"), CancellationToken.None);
        Assert.Equal(7, patched.Id);

        await client.DeleteAsync("items/7", cancellationToken: CancellationToken.None);

        using var custom = new HttpRequestMessage(HttpMethod.Get, "items/custom");
        custom.Headers.Add("X-Custom", "1");
        var customResult = await client.SendAsync<TestRestItem>(custom, CancellationToken.None);
        Assert.Equal(7, customResult.Id);

        Assert.Equal(
            [HttpMethod.Get, HttpMethod.Post, HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete, HttpMethod.Get],
            methods.Select(m => m.Method).ToArray());
    }

    [Fact]
    public async Task PostFormAsync_encodes_form_fields_and_deserializes_json_response()
    {
        string? contentType = null;
        string? body = null;
        var stub = new StubHttpMessageHandler(request =>
        {
            contentType = request.Content?.Headers.ContentType?.MediaType;
            body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse(HttpStatusCode.Created, """{"id":99,"name":"sent"}""");
        });

        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);

        var response = await client.PostFormAsync<TestRestItem>(
            "messages",
            [
                new KeyValuePair<string, string>("To", "+420123456789"),
                new KeyValuePair<string, string>("Body", "Hello world"),
            ],
            CancellationToken.None);

        Assert.Equal("application/x-www-form-urlencoded", contentType);
        Assert.Contains("To=%2B420123456789", body, StringComparison.Ordinal);
        Assert.Contains("Body=Hello+world", body, StringComparison.Ordinal);
        Assert.Equal(99, response.Id);
    }

    [Fact]
    public async Task Typed_error_result_returns_failure_for_json_and_problem_json_responses()
    {
        var stub = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("problem", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                {
                    Content = new StringContent(
                        """{"code":"INVALID_PHONE","detail":"Phone number is invalid"}""",
                        Encoding.UTF8,
                        "application/problem+json"),
                }
                : JsonResponse(HttpStatusCode.BadRequest, """{"code":"BAD_INPUT","detail":"Missing field"}"""));

        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);

        var badReq = await client.GetAsync<TestRestItem, TestRestError>("items/bad", CancellationToken.None);
        Assert.False(badReq.IsSuccess);
        Assert.Equal(HttpStatusCode.BadRequest, badReq.StatusCode);
        Assert.Equal("BAD_INPUT", badReq.Error.Code);

        var problem = await client.GetAsync<TestRestItem, TestRestError>("items/problem", CancellationToken.None);
        Assert.False(problem.IsSuccess);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, problem.StatusCode);
        Assert.Equal("INVALID_PHONE", problem.Error.Code);
    }

    [Fact]
    public async Task Typed_error_result_falls_back_to_RestClientException_on_html_or_invalid_json()
    {
        var stub = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("html", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                {
                    Content = new StringContent("<html><body>502 Bad Gateway</body></html>", Encoding.UTF8, "text/html"),
                }
                : new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("{not-valid-json", Encoding.UTF8, "application/json"),
                });

        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);

        var htmlEx = await Assert.ThrowsAsync<RestClientException>(() =>
            client.GetAsync<TestRestItem, TestRestError>("proxy/html", CancellationToken.None));
        Assert.Equal(HttpStatusCode.BadGateway, htmlEx.StatusCode);
        Assert.Contains("502 Bad Gateway", htmlEx.ResponseBodySnippet, StringComparison.Ordinal);

        var invalidJsonEx = await Assert.ThrowsAsync<RestClientException>(() =>
            client.GetAsync<TestRestItem, TestRestError>("proxy/broken", CancellationToken.None));
        Assert.Equal(HttpStatusCode.InternalServerError, invalidJsonEx.StatusCode);
        Assert.Contains("{not-valid-json", invalidJsonEx.ResponseBodySnippet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestClientException_redacts_secrets_truncates_body_and_sanitizes_request_uri()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Api:Auth:Token"] = "super-secret-token-value",
            })
            .Build();
        var catalog = new OptionsSectionCatalog();
        catalog.Remember("Api");
        using var redactor = new ConfigurationRedactor(config, catalog);

        var longBody = "Leaked super-secret-token-value " + new string('x', 800);
        var stub = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(longBody, Encoding.UTF8, "text/plain"),
        });

        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default, redactor);

        var ex = await Assert.ThrowsAsync<RestClientException>(() =>
            client.GetAsync<TestRestItem>("secure?api_key=should-not-leak", CancellationToken.None));

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal("https://api.example.com/secure", ex.RequestUri?.AbsoluteUri);
        Assert.NotNull(ex.ResponseBodySnippet);
        Assert.Equal(500, ex.ResponseBodySnippet!.Length);
        Assert.DoesNotContain("super-secret-token-value", ex.ResponseBodySnippet, StringComparison.Ordinal);
        Assert.Contains("****", ex.ResponseBodySnippet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Context_backed_overloads_throw_clear_error_when_context_or_type_is_missing()
    {
        var stub = new StubHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, "{}"));
        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };

        var noContext = new WorkerRestClient(http);
        var ex1 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            noContext.GetAsync<TestRestItem>("items", CancellationToken.None));
        Assert.Contains("JsonSerializerContext", ex1.Message, StringComparison.Ordinal);

        var withContext = new WorkerRestClient(http, TestRestJsonContext.Default);
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            withContext.GetAsync<UnregisteredRestDto>("items", CancellationToken.None));
        Assert.Contains("JsonSerializable", ex2.Message, StringComparison.Ordinal);
    }


    [Fact]
    public async Task Request_and_content_stay_alive_until_async_send_completes()
    {
        var handler = new YieldingBodyHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);
        var item = new TestRestItem(1, "alive");

        await client.GetAsync("items/1", TestRestJsonContext.Default.TestRestItem, CancellationToken.None);
        await client.PostAsync("items", item, TestRestJsonContext.Default.TestRestItem, CancellationToken.None);
        await client.PutAsync("items/1", item, TestRestJsonContext.Default.TestRestItem, CancellationToken.None);
        await client.PatchAsync("items/1", item, TestRestJsonContext.Default.TestRestItem, CancellationToken.None);
        await client.PostFormAsync(
            "items/form",
            [new KeyValuePair<string, string>("name", "alive")],
            CancellationToken.None);
        await client.DeleteAsync("items/1", cancellationToken: CancellationToken.None);

        Assert.Empty(handler.Failures);
        Assert.Equal(6, handler.Completed);
        Assert.Equal(
            [null, """{"id":1,"name":"alive"}""", """{"id":1,"name":"alive"}""", """{"id":1,"name":"alive"}""", "name=alive", null],
            handler.Bodies);
    }

    private sealed class YieldingBodyHandler : HttpMessageHandler
    {
        public List<string?> Bodies { get; } = [];

        public List<string> Failures { get; } = [];

        public int Completed { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Yield();
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            try
            {
                var body = request.Content is null
                    ? null
                    : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                Bodies.Add(body);
            }
            catch (Exception ex)
            {
                Failures.Add($"{request.Method} {request.RequestUri}: {ex.GetType().Name}: {ex.Message}");
                Bodies.Add("<disposed>");
            }

            Completed++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":1,"name":"alive"}""", Encoding.UTF8, "application/json"),
            };
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
}

internal sealed record TestRestItem(int Id, string Name);

internal sealed record TestRestError(string Code, string Detail);

internal sealed record UnregisteredRestDto(string Value);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TestRestItem))]
[JsonSerializable(typeof(TestRestError))]
internal sealed partial class TestRestJsonContext : JsonSerializerContext;

using System.Net;
using System.Text;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class JsonPatchTests
{
    [Fact]
    public void Merge_patch_distinguishes_omitted_properties_from_null_and_values()
    {
        var patch = JsonMergePatch.Create()
            .Set("name", "alpha")
            .Set("missing", (string?)null)
            .Clear("removed")
            .Set("count", 3)
            .Set("enabled", true)
            .Set("ratio", 1.5d)
            .Set("price", 2.25m)
            .Set("big", 9_000_000_000L);

        Assert.Equal(8, patch.Count);
        Assert.False(patch.IsEmpty);
        Assert.True(JsonMergePatch.Create().IsEmpty);
        Assert.Equal(
            """{"name":"alpha","missing":null,"removed":null,"count":3,"enabled":true,"ratio":1.5,"price":2.25,"big":9000000000}""",
            patch.ToJsonString());
    }

    [Fact]
    public void Merge_patch_writes_nested_objects_generic_values_and_replaces_duplicate_names()
    {
        var id = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");
        var when = new DateTimeOffset(2026, 12, 27, 10, 30, 0, TimeSpan.Zero);
        var patch = new JsonMergePatch()
            .Set("name", "first")
            .Set("name", "second")
            .Set("id", id)
            .Set("when", when)
            .Set("address", JsonMergePatch.Create().Set("city", "Praha").Clear("zip"))
            .Set("item", new TestRestItem(4, "nested"), TestRestJsonContext.Default.TestRestItem);

        Assert.Equal(5, patch.Count);
        Assert.Equal(
            """{"name":"second","id":"6f9619ff-8b86-d011-b42d-00c04fc964ff","when":"2026-12-27T10:30:00.0000000+00:00","address":{"city":"Praha","zip":null},"item":{"id":4,"name":"nested"}}""",
            patch.ToJsonString());
        Assert.Equal(patch.ToJsonString(), Encoding.UTF8.GetString(patch.ToUtf8Bytes()));
    }

    [Fact]
    public void Merge_patch_rejects_empty_property_names_and_null_nested_patch()
    {
        Assert.Throws<ArgumentException>(() => JsonMergePatch.Create().Set("", "x"));
        Assert.Throws<ArgumentNullException>(() => JsonMergePatch.Create().Clear(null!));
        Assert.Throws<ArgumentNullException>(() => JsonMergePatch.Create().Set("child", (JsonMergePatch)null!));
    }

    [Fact]
    public void Json_patch_serializes_all_six_operations()
    {
        var patch = JsonPatch.Create()
            .Add("/tags/-", "new")
            .Remove("/old")
            .Replace("/name", "renamed")
            .Move("/a", "/b")
            .Copy("/b", "/c")
            .Test("/version", 2)
            .AddNull("/nothing")
            .ReplaceNull("/cleared")
            .TestNull("/empty")
            .Add("/item", new TestRestItem(1, "x"), TestRestJsonContext.Default.TestRestItem)
            .Replace("/flag", true)
            .Test("/id", Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff"));

        Assert.Equal(12, patch.Count);
        Assert.False(patch.IsEmpty);
        Assert.True(new JsonPatch().IsEmpty);
        Assert.Equal(
            """[{"op":"add","path":"/tags/-","value":"new"},{"op":"remove","path":"/old"},{"op":"replace","path":"/name","value":"renamed"},{"op":"move","from":"/a","path":"/b"},{"op":"copy","from":"/b","path":"/c"},{"op":"test","path":"/version","value":2},{"op":"add","path":"/nothing","value":null},{"op":"replace","path":"/cleared","value":null},{"op":"test","path":"/empty","value":null},{"op":"add","path":"/item","value":{"id":1,"name":"x"}},{"op":"replace","path":"/flag","value":true},{"op":"test","path":"/id","value":"6f9619ff-8b86-d011-b42d-00c04fc964ff"}]""",
            patch.ToJsonString());
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("/", true)]
    [InlineData("/a~1b", true)]
    [InlineData("/a~0b", true)]
    [InlineData("a", false)]
    [InlineData("/a~2", false)]
    [InlineData("/a~", false)]
    [InlineData(null, false)]
    public void Json_patch_validates_json_pointer_syntax(string? pointer, bool expected)
    {
        Assert.Equal(expected, JsonPatch.IsValidPointer(pointer));
    }

    [Fact]
    public void Json_patch_rejects_invalid_pointers()
    {
        Assert.Throws<ArgumentException>(() => JsonPatch.Create().Remove("name"));
        Assert.Throws<ArgumentException>(() => JsonPatch.Create().Move("/ok", "bad"));
        Assert.Throws<ArgumentException>(() => JsonPatch.Create().Copy("bad", "/ok"));
        Assert.Throws<ArgumentNullException>(() => JsonPatch.Create().Add(null!, 1));
    }

    [Fact]
    public async Task PatchMergeAsync_sends_merge_patch_content_type_and_if_match()
    {
        var calls = new List<(HttpMethod Method, string? ContentType, string? IfMatch, string Body)>();
        var stub = new StubHttpMessageHandler(request =>
        {
            calls.Add((
                request.Method,
                request.Content?.Headers.ContentType?.MediaType,
                request.Headers.TryGetValues("If-Match", out var values) ? values.Single() : null,
                request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            return Json(HttpStatusCode.OK, """{"id":1,"name":"patched"}""");
        });
        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);
        var patch = JsonMergePatch.Create().Set("name", "patched").Clear("note");

        await client.PatchMergeAsync("items/1", patch, CancellationToken.None);
        var item = await client.PatchMergeAsync(
            "items/1",
            patch,
            TestRestJsonContext.Default.TestRestItem,
            CancellationToken.None,
            "\"v1\"");
        var contextItem = await client.PatchMergeAsync<TestRestItem>("items/1", patch, CancellationToken.None, "\"v2\"");
        var whitespace = await client.PatchMergeAsync<TestRestItem>("items/1", patch, CancellationToken.None, "   ");

        Assert.Equal("patched", item.Name);
        Assert.Equal("patched", contextItem.Name);
        Assert.Equal("patched", whitespace.Name);
        Assert.All(calls, call => Assert.Equal(HttpMethod.Patch, call.Method));
        Assert.All(calls, call => Assert.Equal("application/merge-patch+json", call.ContentType));
        Assert.All(calls, call => Assert.Equal("""{"name":"patched","note":null}""", call.Body));
        Assert.Equal("<none>|\"v1\"|\"v2\"|<none>", string.Join("|", calls.Select(c => c.IfMatch ?? "<none>")));
    }

    [Fact]
    public async Task PatchJsonAsync_sends_json_patch_content_type_and_returns_typed_errors()
    {
        var calls = new List<(string? ContentType, string? IfMatch, string Body)>();
        var stub = new StubHttpMessageHandler(request =>
        {
            calls.Add((
                request.Content?.Headers.ContentType?.MediaType,
                request.Headers.TryGetValues("If-Match", out var values) ? values.Single() : null,
                request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            return request.Headers.Contains("If-Match")
                ? new HttpResponseMessage(HttpStatusCode.PreconditionFailed)
                {
                    Content = new StringContent("""{"code":"STALE","detail":"ETag mismatch"}""", Encoding.UTF8, "application/problem+json"),
                }
                : Json(HttpStatusCode.OK, """{"id":2,"name":"ok"}""");
        });
        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);
        var patch = JsonPatch.Create().Replace("/name", "ok").Test("/version", 1);

        var ok = await client.PatchJsonAsync<TestRestItem, TestRestError>(
            "items/2",
            patch,
            TestRestJsonContext.Default.TestRestItem,
            TestRestJsonContext.Default.TestRestError,
            CancellationToken.None);
        var stale = await client.PatchJsonAsync<TestRestItem, TestRestError>(
            "items/2",
            patch,
            CancellationToken.None,
            "\"v1\"");
        await client.PatchJsonAsync("items/2", patch, CancellationToken.None);

        Assert.True(ok.IsSuccess);
        Assert.Equal(2, ok.Value.Id);
        Assert.False(stale.IsSuccess);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("STALE", stale.Error.Code);
        Assert.All(calls, call => Assert.Equal("application/json-patch+json", call.ContentType));
        Assert.All(calls, call => Assert.Equal("""[{"op":"replace","path":"/name","value":"ok"},{"op":"test","path":"/version","value":1}]""", call.Body));
        Assert.Equal("<none>|\"v1\"|<none>", string.Join("|", calls.Select(c => c.IfMatch ?? "<none>")));
    }

    [Fact]
    public async Task PatchAsync_if_match_overloads_keep_existing_calls_unambiguous()
    {
        var ifMatches = new List<string?>();
        var stub = new StubHttpMessageHandler(request =>
        {
            ifMatches.Add(request.Headers.TryGetValues("If-Match", out var values) ? values.Single() : null);
            return Json(HttpStatusCode.OK, """{"id":3,"name":"p"}""");
        });
        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://api.example.com/") };
        var client = new WorkerRestClient(http, TestRestJsonContext.Default);
        var body = new TestRestItem(3, "p");

        await client.PatchAsync("items/3", body, TestRestJsonContext.Default.TestRestItem, CancellationToken.None);
        await client.PatchAsync("items/3", body, CancellationToken.None);
        await client.PatchAsync("items/3", body, TestRestJsonContext.Default.TestRestItem, CancellationToken.None, "\"a\"");
        await client.PatchAsync("items/3", body, CancellationToken.None, "\"b\"");
        var typed = await client.PatchAsync<TestRestItem, TestRestItem>(
            "items/3",
            body,
            TestRestJsonContext.Default.TestRestItem,
            TestRestJsonContext.Default.TestRestItem,
            CancellationToken.None,
            "\"c\"");

        Assert.Equal(3, typed.Id);
        Assert.Equal("<none>|<none>|\"a\"|\"b\"|\"c\"", string.Join("|", ifMatches.Select(v => v ?? "<none>")));
    }

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
}

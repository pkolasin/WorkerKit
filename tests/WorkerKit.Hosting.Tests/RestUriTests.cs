using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Tests;

public sealed class RestUriTests
{
    [Fact]
    public void AppendQuery_returns_original_path_when_query_is_null_or_all_null_values()
    {
        Assert.Equal("items", RestUri.AppendQuery("items", null));
        Assert.Equal(
            "items",
            RestUri.AppendQuery("items", [new KeyValuePair<string, string?>("a", null)]));
    }

    [Fact]
    public void AppendQuery_escapes_keys_and_values_and_skips_null_values()
    {
        var result = RestUri.AppendQuery(
            "search",
            [
                new KeyValuePair<string, string?>("q", "hello world & more"),
                new KeyValuePair<string, string?>("skip", null),
                new KeyValuePair<string, string?>("filter[type]", "a+b"),
            ]);

        Assert.Equal("search?q=hello%20world%20%26%20more&filter%5Btype%5D=a%2Bb", result);
    }

    [Fact]
    public void AppendQuery_preserves_existing_query_and_fragment()
    {
        var result = RestUri.AppendQuery(
            "forecast?units=metric#current",
            [
                new KeyValuePair<string, string?>("lat", "50.08"),
                new KeyValuePair<string, string?>("lon", "14.43"),
            ]);

        Assert.Equal("forecast?units=metric&lat=50.08&lon=14.43#current", result);
    }

    [Fact]
    public void AppendQuery_does_not_duplicate_separator_when_path_ends_with_question_mark_or_ampersand()
    {
        Assert.Equal(
            "items?a=1",
            RestUri.AppendQuery("items?", [new KeyValuePair<string, string?>("a", "1")]));
        Assert.Equal(
            "items?a=1&b=2",
            RestUri.AppendQuery("items?a=1&", [new KeyValuePair<string, string?>("b", "2")]));
    }
}

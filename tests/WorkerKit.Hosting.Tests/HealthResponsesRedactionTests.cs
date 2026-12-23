using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Tests;

public sealed class HealthResponsesRedactionTests
{
    private const string Secret = "s3cr3t-password";

    [Fact]
    public void Summary_only_omits_entries()
    {
        var json = HealthResponses.Serialize(Report(), "probe", "1.2.3", new ReplaceRedactor(), includeDetails: false);

        Assert.Equal("{\"status\":\"Unhealthy\",\"instance\":\"probe\",\"version\":\"1.2.3\"}", json);
        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.TryGetProperty("entries", out _));
    }

    [Fact]
    public void Summary_only_without_a_redactor_omits_entries()
    {
        var json = HealthResponses.Serialize(Report(), "probe", "1.2.3", redactor: null, includeDetails: false);

        Assert.Equal("{\"status\":\"Unhealthy\",\"instance\":\"probe\",\"version\":\"1.2.3\"}", json);
    }

    [Fact]
    public void Detailed_redacts_descriptions_and_string_data_values()
    {
        var json = HealthResponses.Serialize(Report(), "probe", "1.2.3", new ReplaceRedactor());

        Assert.DoesNotContain(Secret, json, StringComparison.Ordinal);
        Assert.Contains("\"description\":\"login failed for ****\"", json, StringComparison.Ordinal);
        Assert.Contains("\"plain\":\"user ****\"", json, StringComparison.Ordinal);
        Assert.Contains("\"nested\":{\"inner\":\"****\"}", json, StringComparison.Ordinal);
        Assert.Contains("\"list\":[\"****\",2]", json, StringComparison.Ordinal);
        Assert.Contains("\"element\":\"****\"", json, StringComparison.Ordinal);
        Assert.Contains("\"count\":3", json, StringComparison.Ordinal);
        Assert.Contains("\"entries\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Detailed_is_the_default_and_a_null_redactor_keeps_the_original_output()
    {
        var original = HealthResponses.Serialize(Report(), "probe", "1.2.3");
        var explicitDetails = HealthResponses.Serialize(Report(), "probe", "1.2.3", redactor: null);
        var explicitTrue = HealthResponses.Serialize(Report(), "probe", "1.2.3", new ReplaceRedactor(), includeDetails: true);

        Assert.Equal(original, explicitDetails);
        Assert.Contains(Secret, original, StringComparison.Ordinal);
        Assert.Contains("\"entries\"", original, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, explicitTrue, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_rejects_a_null_report()
    {
        Assert.Throws<ArgumentNullException>(() => HealthResponses.Serialize(null!, "probe", "1.2.3", null, false));
    }

    private static HealthReport Report()
    {
        var data = new Dictionary<string, object>
        {
            ["plain"] = "user " + Secret,
            ["nested"] = new Dictionary<string, object?> { ["inner"] = Secret },
            ["list"] = new object[] { Secret, 2 },
            ["element"] = JsonDocument.Parse("{\"element\":\"" + Secret + "\"}").RootElement.GetProperty("element").Clone(),
            ["count"] = 3,
        };
        var entries = new Dictionary<string, HealthReportEntry>
        {
            ["db"] = new(HealthStatus.Unhealthy, "login failed for " + Secret, TimeSpan.FromMilliseconds(2), null, data),
        };
        return new HealthReport(entries, TimeSpan.FromMilliseconds(2));
    }

    private sealed class ReplaceRedactor : IRedactor
    {
        public bool IsSecretKey(string key) => false;

        public void MarkKey(string key)
        {
        }

        public void MarkValue(string value)
        {
        }

        public string Mask(string? value) => "****";

        public string Redact(string? text) => (text ?? "").Replace(Secret, "****", StringComparison.Ordinal);
    }
}

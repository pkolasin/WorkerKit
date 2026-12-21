using Microsoft.Extensions.Diagnostics.HealthChecks;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Tests;

public sealed class HealthJsonTests
{
    private static readonly DateTimeOffset LastSuccess = new(2026, 12, 17, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Serialize_writes_the_web_defaults_health_payload()
    {
        var json = HealthResponses.Serialize(SampleReport(), "probe", "1.2.3");

        Assert.Equal(
            "{\"status\":\"Unhealthy\",\"instance\":\"probe\",\"version\":\"1.2.3\",\"entries\":{\"self\":{\"status\":\"Healthy\",\"description\":\"process is running\",\"duration\":\"00:00:00.0020000\",\"data\":{}},\"workers\":{\"status\":\"Degraded\",\"description\":\"worker heartbeats\",\"duration\":\"00:00:00.0050000\",\"data\":{\"example-poll\":{\"status\":\"Degraded\",\"lastSuccess\":\"2026-12-17T15:00:00+00:00\",\"consecutiveFailures\":3,\"lastError\":\"ares timeout\",\"grace\":\"00:15:00\"}}},\"quoted\":{\"status\":\"Unhealthy\",\"description\":\"say \\u0022hi\\u0022\\nnext\",\"duration\":\"00:00:01\",\"data\":{\"n\":1,\"b\":true,\"z\":null}}}}",
            json);
    }

    [Fact]
    public void Serialize_writes_degraded_and_unhealthy_status_text()
    {
        var degraded = new HealthReport(
            new Dictionary<string, HealthReportEntry>
            {
                ["workers"] = new(HealthStatus.Degraded, "late", TimeSpan.FromSeconds(1), null, null),
            },
            TimeSpan.FromSeconds(1));
        var unhealthy = new HealthReport(
            new Dictionary<string, HealthReportEntry>
            {
                ["workers"] = new(HealthStatus.Unhealthy, "stopped", TimeSpan.FromSeconds(2), null, null),
            },
            TimeSpan.FromSeconds(2));

        Assert.Contains("\"status\":\"Degraded\"", HealthResponses.Serialize(degraded, "probe", "1.2.3"), StringComparison.Ordinal);
        Assert.Contains("\"status\":\"Unhealthy\"", HealthResponses.Serialize(unhealthy, "probe", "1.2.3"), StringComparison.Ordinal);
        Assert.Contains("\"description\":\"late\"", HealthResponses.Serialize(degraded, "probe", "1.2.3"), StringComparison.Ordinal);
        Assert.Contains("\"data\":{}", HealthResponses.Serialize(degraded, "probe", "1.2.3"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Health_json_file_keeps_indented_camel_case_and_a_trailing_newline()
    {
        var document = HealthReportFile.Create(
            SampleReport(),
            "probe",
            "1.2.3",
            LastSuccess,
            60,
            new PassThroughRedactor());
        var path = Path.Combine(Path.GetTempPath(), "wk-health-json-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await HealthReportFile.WriteAsync(path, document, CancellationToken.None);
            var json = await File.ReadAllTextAsync(path);
            Assert.Equal(
                "{\n  \"status\": \"Unhealthy\",\n  \"timestamp\": \"2026-12-17T15:00:00.0000000Z\",\n  \"publisherPeriodSeconds\": 60,\n  \"instance\": \"probe\",\n  \"version\": \"1.2.3\",\n  \"entries\": [\n    {\n      \"name\": \"quoted\",\n      \"status\": \"Unhealthy\",\n      \"description\": \"say \\u0022hi\\u0022\\nnext\",\n      \"duration\": \"00:00:01\"\n    },\n    {\n      \"name\": \"self\",\n      \"status\": \"Healthy\",\n      \"description\": \"process is running\",\n      \"duration\": \"00:00:00.0020000\"\n    },\n    {\n      \"name\": \"workers\",\n      \"status\": \"Degraded\",\n      \"description\": \"worker heartbeats\",\n      \"duration\": \"00:00:00.0050000\"\n    }\n  ]\n}\n",
                json);

            var evaluation = HealthReportFile.Evaluate(path, new WorkerKit.Abstractions.Options.HealthOptions(), LastSuccess);
            Assert.Equal(HealthReportFileKind.Fresh, evaluation.Kind);
            Assert.Equal("Unhealthy", evaluation.Document!.Status);
            Assert.Equal(3, evaluation.Document.Entries.Count);
            Assert.Equal("quoted", evaluation.Document.Entries[0].Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Evaluate_reads_pascal_case_health_json()
    {
        var path = Path.Combine(Path.GetTempPath(), "wk-health-pascal-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(
            path,
            """
            {
              "Status": "Degraded",
              "Timestamp": "2026-12-17T15:00:00.0000000Z",
              "PublisherPeriodSeconds": 60,
              "Instance": "probe",
              "Version": "1.2.3",
              "Entries": [
                { "Name": "self", "Status": "Degraded", "Description": "late", "Duration": "00:00:01" }
              ]
            }
            """);
        try
        {
            var evaluation = HealthReportFile.Evaluate(
                path,
                new WorkerKit.Abstractions.Options.HealthOptions(),
                LastSuccess);
            Assert.Equal(HealthReportFileKind.Fresh, evaluation.Kind);
            Assert.Equal(HealthExitCodes.Ok, evaluation.ExitCode);
            Assert.Equal("Degraded", evaluation.Document!.Status);
            Assert.Equal("self", evaluation.Document.Entries[0].Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static HealthReport SampleReport() =>
        new(
            new Dictionary<string, HealthReportEntry>
            {
                ["self"] = new(HealthStatus.Healthy, "process is running", TimeSpan.FromMilliseconds(2), null, null),
                ["workers"] = new(
                    HealthStatus.Degraded,
                    "worker heartbeats",
                    TimeSpan.FromMilliseconds(5),
                    null,
                    new Dictionary<string, object>
                    {
                        ["example-poll"] = new Dictionary<string, object?>
                        {
                            ["status"] = "Degraded",
                            ["lastSuccess"] = LastSuccess,
                            ["consecutiveFailures"] = 3,
                            ["lastError"] = "ares timeout",
                            ["grace"] = TimeSpan.FromMinutes(15).ToString("c"),
                        },
                    }),
                ["quoted"] = new(
                    HealthStatus.Unhealthy,
                    "say \"hi\"\nnext",
                    TimeSpan.FromSeconds(1),
                    null,
                    new Dictionary<string, object> { ["n"] = 1, ["b"] = true, ["z"] = null! }),
            },
            TimeSpan.FromMilliseconds(8));

    private sealed class PassThroughRedactor : IRedactor
    {
        public bool IsSecretKey(string key) => false;

        public void MarkKey(string key)
        {
        }

        public void MarkValue(string value)
        {
        }

        public string Mask(string? value) => value ?? "";

        public string Redact(string? text) => text ?? "";
    }
}

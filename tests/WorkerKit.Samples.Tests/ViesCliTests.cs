using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Samples.Vies;
using WorkerKit.Samples.Vies.Queue;
using WorkerKit.Testing;

namespace WorkerKit.Samples.Tests;

public sealed class ViesCliTests
{
    [Fact]
    public async Task Enqueue_writes_one_vat_id_and_stats_reports_pending()
    {
        await using var tester = Start();

        var enqueue = await tester.RunCommandAsync("vies", "enqueue", "DE123456789");
        var stats = await tester.RunCommandAsync("vies", "stats");

        Assert.Equal(0, enqueue.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(enqueue.StandardOutput));
        Assert.Equal(0, stats.ExitCode);
        Assert.Contains("pending=1", stats.StandardOutput, StringComparison.Ordinal);

        var queue = tester.Services.GetRequiredService<IWorkQueue<ViesQueuePayload>>();
        var claimed = await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal("cli", claimed[0].Headers?["source"]);
        Assert.Equal("DE", claimed[0].Payload.CountryCode);
        Assert.Equal("123456789", claimed[0].Payload.VatNumber);
    }

    [Fact]
    public async Task Enqueue_batch_reads_positional_ids_and_a_file()
    {
        await using var tester = Start();
        var path = Path.Combine(Path.GetTempPath(), "vies-ids-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, "FR12345678901" + Environment.NewLine + Environment.NewLine + "ATU12345678" + Environment.NewLine);
        try
        {
            var enqueue = await tester.RunCommandAsync("vies", "enqueue", "DE123456789", "--file", path);
            var stats = await tester.RunCommandAsync("vies", "stats");

            Assert.Equal(0, enqueue.ExitCode);
            Assert.Equal(0, stats.ExitCode);
            Assert.Contains("pending=3", stats.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Enqueue_rejects_a_missing_vat_id()
    {
        await using var tester = Start();

        var enqueue = await tester.RunCommandAsync("vies", "enqueue");

        Assert.Equal(1, enqueue.ExitCode);
        Assert.Contains("VAT id", enqueue.StandardError, StringComparison.Ordinal);
    }

    private static WorkerAppTester Start()
    {
        return WorkerAppTester.Create<ViesEnqueueCommand>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:Storage", "Sqlite")
            .UseSetting("Queue:vies-queue:SqliteDatabasePath", "vies-queue.db")
            .Build();
    }
}

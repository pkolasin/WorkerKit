using Microsoft.Extensions.DependencyInjection;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Hosting.Workers;
using WorkerKit.Samples.Vies;
using WorkerKit.Samples.Vies.Queue;
using WorkerKit.Testing;

namespace WorkerKit.Samples.Tests;

public sealed class ViesRefreshWorkerTests
{
    [Fact]
    public async Task Weekday_refresh_enqueues_configured_vat_ids_with_schedule_headers()
    {
        await using var tester = WorkerAppTester.Create<ViesRefreshWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Scheduled:vies-refresh:Cron", ViesRefreshWorker.DefaultCron)
            .UseSetting("Scheduled:vies-refresh:TimeZone", ViesRefreshWorker.DefaultTimeZoneId)
            .UseSetting("Scheduled:vies-refresh:RunOnStartup", "false")
            .UseSetting("Queue:vies-queue:VatIds:0", "DE123456789")
            .UseSetting("Queue:vies-queue:VatIds:1", "FR12345678901")
            .Build();

        var result = await tester.RunIterationAsync<ViesRefreshWorker>();

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(2, result.ItemCount);

        var queue = tester.Services.GetRequiredService<IWorkQueue<ViesQueuePayload>>();
        var claimed = await queue.ClaimAsync(2, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(2, claimed.Count);
        Assert.All(claimed, item => Assert.Equal("schedule", item.Headers?["source"]));
        Assert.Contains(claimed, item => item.Payload.CountryCode == "DE" && item.Payload.VatNumber == "123456789");
        Assert.Contains(claimed, item => item.Payload.CountryCode == "FR" && item.Payload.VatNumber == "12345678901");
    }

    [Fact]
    public async Task Weekday_refresh_deduplicates_against_an_item_already_on_the_queue()
    {
        await using var tester = WorkerAppTester.Create<ViesRefreshWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:VatIds:0", "DE123456789")
            .Build();

        var writer = tester.Services.GetRequiredService<IWorkQueueWriter<ViesQueuePayload>>();
        var payload = new ViesQueuePayload("DE", "123456789");
        var existing = await writer.EnqueueAsync(
            payload,
            new WorkItemEnqueueOptions(
                DeduplicationKey: "DE123456789",
                Headers: new Dictionary<string, string> { ["source"] = "cli" }));

        var result = await tester.RunIterationAsync<ViesRefreshWorker>();
        var queue = tester.Services.GetRequiredService<IWorkQueue<ViesQueuePayload>>();
        var pending = await queue.GetPendingCountAsync(CancellationToken.None);

        Assert.Equal(WorkerIterationStatus.Succeeded, result.Status);
        Assert.Equal(1, result.ItemCount);
        Assert.Equal(1, pending);

        var claimed = await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(existing, claimed[0].Id);
        Assert.Equal("cli", claimed[0].Headers?["source"]);
    }

    [Fact]
    public void Default_schedule_is_weekday_mornings_and_does_not_run_on_startup()
    {
        Assert.Equal("0 6 * * 1-5", ViesRefreshWorker.DefaultCron);
        var schedule = CronSchedule.Parse(ViesRefreshWorker.DefaultCron, CronSchedule.ResolveTimeZone("UTC"));
        var friday = new DateTimeOffset(2026, 12, 18, 6, 0, 0, TimeSpan.Zero);
        var next = schedule.GetNextOccurrence(friday);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 6, 0, 0, TimeSpan.Zero), next);
    }
}

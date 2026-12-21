using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkerKit.Abstractions.Queues;
using WorkerKit.Samples.Vies;
using WorkerKit.Samples.Vies.Queue;
using WorkerKit.Sql.Queues;
using WorkerKit.Testing;

namespace WorkerKit.Samples.Tests;

public sealed class ViesQueueTests
{
    [Fact]
    public async Task Configured_number_is_checked_when_the_queue_is_enabled()
    {
        var checker = new ScriptChecker();
        await using var tester = WorkerAppTester.Create<ViesQueueWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:Enabled", "true")
            .UseSetting("Queue:vies-queue:CountryCode", " de ")
            .UseSetting("Queue:vies-queue:VatNumber", "123456789")
            .UseSetting("Queue:vies-queue:MinIdleDelay", "00:00:00.200")
            .UseSetting("Queue:vies-queue:MaxIdleDelay", "00:00:00.200")
            .ConfigureServices(services =>
            {
                services.RemoveAll<IViesVatChecker>();
                services.AddSingleton<IViesVatChecker>(checker);
            })
            .Build();

        await tester.RunBatchAsync<ViesQueueWorker>();

        Assert.Equal(("DE", "123456789"), checker.Calls[0]);
        var pending = await tester.Services.GetRequiredService<IWorkQueue<ViesQueuePayload>>()
            .GetPendingCountAsync(CancellationToken.None);
        Assert.Equal(0, pending);
    }

    [Fact]
    public async Task Startup_enqueue_uses_the_writer_dedup_key_and_source_header()
    {
        await using var tester = StartQueue();
        await tester.RunBatchAsync<ViesQueueWorker>();

        var writer = tester.Services.GetRequiredService<IWorkQueueWriter<ViesQueuePayload>>();
        var queue = tester.Services.GetRequiredService<IWorkQueue<ViesQueuePayload>>();
        var payload = new ViesQueuePayload("DE", "123456789");
        var first = await writer.EnqueueAsync(payload, ViesEnqueueOptions("cli"));
        var second = await writer.EnqueueAsync(payload, ViesEnqueueOptions("cli"));
        Assert.Equal(first, second);

        var claimed = await queue.ClaimAsync(1, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal("cli", claimed[0].Headers?["source"]);
        Assert.Equal("DE123456789", claimed[0].Payload.CountryCode + claimed[0].Payload.VatNumber);
    }

    [Fact]
    public async Task Sqlite_storage_enqueues_from_the_writer_and_the_worker_drains_it()
    {
        var checker = new ScriptChecker();
        await using var tester = WorkerAppTester.Create<ViesQueueWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:Enabled", "true")
            .UseSetting("Queue:vies-queue:Storage", "Sqlite")
            .UseSetting("Queue:vies-queue:SqliteDatabasePath", "vies-queue.db")
            .UseSetting("Queue:vies-queue:MinIdleDelay", "00:00:00.200")
            .UseSetting("Queue:vies-queue:MaxIdleDelay", "00:00:00.200")
            .ConfigureServices(services =>
            {
                services.RemoveAll<IViesVatChecker>();
                services.AddSingleton<IViesVatChecker>(checker);
            })
            .Build();

        var writer = tester.Services.GetRequiredService<IWorkQueueWriter<ViesQueuePayload>>();
        await writer.EnqueueAsync(
            new ViesQueuePayload("FR", "12345678901"),
            ViesEnqueueOptions("cli"));
        await tester.RunBatchAsync<ViesQueueWorker>();

        Assert.Equal(("FR", "12345678901"), checker.Calls[0]);
        Assert.IsType<SqlWorkQueue<ViesQueuePayload>>(tester.Services.GetRequiredService<IWorkQueue<ViesQueuePayload>>());
    }

    [Theory]
    [InlineData("PostgreSql", "Host=localhost;Database=vies;Username=vies;Password=secret")]
    [InlineData("SqlServer", "Server=localhost;Database=vies;User Id=vies;Password=secret;TrustServerCertificate=True")]
    public async Task Sql_storage_registers_the_sql_queue(string storage, string connectionString)
    {
        await using var tester = WorkerAppTester.Create<ViesQueueWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:Storage", storage)
            .UseSetting("Queue:vies-queue:ConnectionString", connectionString)
            .Build();

        Assert.IsType<SqlWorkQueue<ViesQueuePayload>>(tester.Services.GetRequiredService<IWorkQueue<ViesQueuePayload>>());
        Assert.IsType<SqlWorkQueue<ViesQueuePayload>>(tester.Services.GetRequiredService<IWorkQueueWriter<ViesQueuePayload>>());
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Check_config_requires_a_connection_string_for_server_storage(string storage)
    {
        await using var tester = WorkerAppTester.Create<ViesQueueWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:Storage", storage)
            .UseSetting("Queue:vies-queue:ConnectionString", "")
            .UseSetting("Data:ConnectionString", "")
            .Build();

        var capture = await tester.RunCommandAsync("check-config");

        Assert.Equal(1, capture.ExitCode);
        Assert.Contains("Queue:vies-queue:ConnectionString", capture.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_config_rejects_an_unknown_storage_mode()
    {
        await using var tester = WorkerAppTester.Create<ViesQueueWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:Storage", "Memory")
            .Build();

        var capture = await tester.RunCommandAsync("check-config");

        Assert.Equal(1, capture.ExitCode);
        Assert.Contains("Queue:vies-queue:Storage", capture.StandardError, StringComparison.Ordinal);
    }

    private static WorkerAppTester StartQueue()
    {
        return WorkerAppTester.Create<ViesQueueWorker>()
            .ConfigureApp(app =>
            {
                app.AddVies();
                app.AddViesQueue();
            })
            .UseSetting("Queue:vies-queue:Enabled", "true")
            .UseSetting("Queue:vies-queue:CountryCode", "DE")
            .UseSetting("Queue:vies-queue:VatNumber", "123456789")
            .UseSetting("Queue:vies-queue:MinIdleDelay", "00:00:00.200")
            .UseSetting("Queue:vies-queue:MaxIdleDelay", "00:00:00.200")
            .ConfigureServices(services =>
            {
                services.RemoveAll<IViesVatChecker>();
                services.AddSingleton<IViesVatChecker>(new ScriptChecker());
            })
            .Build();
    }

    private static WorkItemEnqueueOptions ViesEnqueueOptions(string source) =>
        new(DeduplicationKey: "DE123456789", Headers: new Dictionary<string, string> { ["source"] = source });

    private sealed class ScriptChecker : IViesVatChecker
    {
        public List<(string Country, string Number)> Calls { get; } = [];

        public Task<ViesVatResult> CheckAsync(string countryCode, string vatNumber, CancellationToken cancellationToken)
        {
            var country = ViesVatNumber.NormalizeCountry(countryCode);
            var number = ViesVatNumber.NormalizeNumber(country, vatNumber);
            Calls.Add((country, number));
            return Task.FromResult(new ViesVatResult(country, number, true, null, null, DateTime.UtcNow));
        }
    }
}

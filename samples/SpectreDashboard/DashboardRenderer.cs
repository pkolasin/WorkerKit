using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace WorkerKit.Samples.SpectreDashboard;

/// <summary>Builds Spectre.Console renderables and plain-text snapshots for <see cref="DashboardSnapshot"/>.</summary>
public static class DashboardRenderer
{
    /// <summary>Minimum console width required to include the compact <see cref="BarChart"/>.</summary>
    public const int MinimumBarChartWidth = 80;

    /// <summary>Minimum console height required to include the compact <see cref="BarChart"/>.</summary>
    public const int MinimumBarChartHeight = 30;

    /// <summary>Builds the full Spectre.Console layout for live rendering.</summary>
    public static IRenderable Render(DashboardSnapshot snapshot, int consoleWidth, int consoleHeight = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var sections = new List<IRenderable>
        {
            BuildHeaderPanel(snapshot),
        };

        if (snapshot.Inspect is { } inspect)
        {
            sections.Add(BuildInspectPanel(inspect));
        }

        sections.Add(BuildHealthTable(snapshot));

        if (snapshot.Metrics.Count > 0)
        {
            sections.Add(BuildMetricsTable(snapshot));

            if (consoleWidth >= MinimumBarChartWidth && consoleHeight >= MinimumBarChartHeight)
            {
                sections.Add(BuildMetricsBarChart(snapshot, consoleWidth));
            }
        }

        sections.Add(BuildHeartbeatsFooter(snapshot));
        return new Rows(sections);
    }

    /// <summary>Formats a plain-text snapshot with zero ANSI escape sequences.</summary>
    public static string FormatPlainText(DashboardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var sb = new StringBuilder();
        sb.AppendLine(FormattableString.Invariant(
            $"{snapshot.AppName} [{snapshot.InstanceName}] | mode={snapshot.Mode} | status={snapshot.OverallStatus} | uptime={snapshot.UptimeSeconds:F1}s | refresh={snapshot.RefreshMs}ms"));

        if (snapshot.Inspect is { } inspect)
        {
            sb.AppendLine(FormattableString.Invariant(
                $"Inspect: source={inspect.Source} kind={inspect.Kind} age={inspect.AgeSeconds:F1}s staleAfter={inspect.StaleAfterSeconds:F1}s"));
            sb.AppendLine($"Message: {inspect.Message}");
        }

        sb.AppendLine("Health Checks:");
        if (snapshot.HealthChecks.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var check in snapshot.HealthChecks)
            {
                var desc = string.IsNullOrWhiteSpace(check.Description) ? string.Empty : $" - {check.Description}";
                sb.AppendLine(FormattableString.Invariant(
                    $"  {check.Name}: {check.Status} ({check.DurationMs:F1}ms){desc}"));
            }
        }

        if (snapshot.Metrics.Count > 0)
        {
            sb.AppendLine("Live Metrics:");
            foreach (var m in snapshot.Metrics)
            {
                var pending = m.QueuePending.HasValue
                    ? m.QueuePending.Value.ToString(CultureInfo.InvariantCulture)
                    : "-";
                sb.AppendLine(FormattableString.Invariant(
                    $"  {m.Worker}: iterations={m.Iterations} failed={m.FailedIterations} items={m.ItemsProcessed} avg={m.AvgDurationMs:F2}ms pending={pending}"));
            }
        }

        sb.AppendLine("Heartbeats:");
        if (snapshot.Heartbeats.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var hb in snapshot.Heartbeats)
            {
                var last = hb.LastSuccessUtc.HasValue
                    ? hb.LastSuccessUtc.Value.ToString("O", CultureInfo.InvariantCulture)
                    : "never";
                sb.AppendLine(FormattableString.Invariant(
                    $"  {hb.Worker}: lastSuccess={last} failures={hb.ConsecutiveFailures} grace={hb.GraceMs:F0}ms"));
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static Panel BuildHeaderPanel(DashboardSnapshot snapshot)
    {
        var statusColor = StatusColor(snapshot.OverallStatus);
        var hint = snapshot.Interactive ? "[grey]Ctrl+C to exit[/]" : "[grey]snapshot[/]";
        var content = new Markup(
            $"[bold]{Markup.Escape(snapshot.AppName)}[/]  " +
            $"[grey]instance:[/] [cyan]{Markup.Escape(snapshot.InstanceName)}[/]  " +
            $"[grey]mode:[/] [white]{Markup.Escape(snapshot.Mode)}[/]  " +
            $"[grey]status:[/] [{statusColor}]{Markup.Escape(snapshot.OverallStatus)}[/]  " +
            $"[grey]uptime:[/] {snapshot.UptimeSeconds.ToString("F1", CultureInfo.InvariantCulture)}s  " +
            $"[grey]refresh:[/] {snapshot.RefreshMs.ToString(CultureInfo.InvariantCulture)}ms  " +
            hint);

        return new Panel(content)
        {
            Header = new PanelHeader(" WorkerKit Dashboard "),
            Border = BoxBorder.Rounded,
            Expand = true,
        };
    }

    private static Panel BuildInspectPanel(DashboardInspectInfo inspect)
    {
        var content = new Markup(
            $"[grey]source:[/] {Markup.Escape(inspect.Source)}\n" +
            $"[grey]kind:[/] [bold]{Markup.Escape(inspect.Kind)}[/]  " +
            $"[grey]age:[/] {inspect.AgeSeconds.ToString("F1", CultureInfo.InvariantCulture)}s  " +
            $"[grey]staleAfter:[/] {inspect.StaleAfterSeconds.ToString("F1", CultureInfo.InvariantCulture)}s\n" +
            $"[grey]message:[/] {Markup.Escape(inspect.Message)}");

        return new Panel(content)
        {
            Header = new PanelHeader(" External Health Report "),
            Border = BoxBorder.Rounded,
            Expand = true,
        };
    }

    private static Table BuildHealthTable(DashboardSnapshot snapshot)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title("[bold]Health Checks[/]")
            .AddColumn("Check")
            .AddColumn("Status")
            .AddColumn(new TableColumn("Duration (ms)").RightAligned())
            .AddColumn("Description");

        if (snapshot.HealthChecks.Count == 0)
        {
            table.AddRow("[grey](none)[/]", "[grey]-[/]", "[grey]-[/]", "[grey]-[/]");
            return table;
        }

        foreach (var entry in snapshot.HealthChecks)
        {
            var color = StatusColor(entry.Status);
            table.AddRow(
                Markup.Escape(entry.Name),
                $"[{color}]{Markup.Escape(entry.Status)}[/]",
                entry.DurationMs.ToString("F1", CultureInfo.InvariantCulture),
                Markup.Escape(entry.Description ?? string.Empty));
        }

        return table;
    }

    private static Table BuildMetricsTable(DashboardSnapshot snapshot)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title("[bold]Live Metrics (Meter: WorkerKit)[/]")
            .AddColumn("Worker")
            .AddColumn(new TableColumn("Iterations").RightAligned())
            .AddColumn(new TableColumn("Items").RightAligned())
            .AddColumn(new TableColumn("Avg (ms)").RightAligned())
            .AddColumn(new TableColumn("Pending").RightAligned())
            .AddColumn("Last Success");

        foreach (var metric in snapshot.Metrics)
        {
            var pending = metric.QueuePending.HasValue
                ? metric.QueuePending.Value.ToString(CultureInfo.InvariantCulture)
                : "-";
            var lastSuccess = metric.LastSuccessUtc.HasValue
                ? metric.LastSuccessUtc.Value.ToString("HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
                : "-";

            table.AddRow(
                Markup.Escape(metric.Worker),
                metric.Iterations.ToString(CultureInfo.InvariantCulture),
                metric.ItemsProcessed.ToString(CultureInfo.InvariantCulture),
                metric.AvgDurationMs.ToString("F2", CultureInfo.InvariantCulture),
                pending,
                lastSuccess);
        }

        return table;
    }

    private static BarChart BuildMetricsBarChart(DashboardSnapshot snapshot, int consoleWidth)
    {
        var chart = new BarChart()
            .Width(Math.Min(consoleWidth - 4, 76))
            .Label("[bold]Items Processed[/]");

        Color[] palette = [Color.Green, Color.Cyan1, Color.Yellow, Color.Blue];
        for (var i = 0; i < snapshot.Metrics.Count; i++)
        {
            var metric = snapshot.Metrics[i];
            var value = metric.ItemsProcessed > 0 ? metric.ItemsProcessed : metric.Iterations;
            chart.AddItem(Markup.Escape(metric.Worker), value, palette[i % palette.Length]);
        }

        return chart;
    }

    private static IRenderable BuildHeartbeatsFooter(DashboardSnapshot snapshot)
    {
        var lines = new List<IRenderable> { new Rule("[grey]Heartbeats[/]").LeftJustified() };
        if (snapshot.Heartbeats.Count == 0)
        {
            lines.Add(new Markup("[grey]No registered worker heartbeats in this process.[/]"));
            return new Rows(lines);
        }

        foreach (var hb in snapshot.Heartbeats)
        {
            var last = hb.LastSuccessUtc.HasValue
                ? hb.LastSuccessUtc.Value.ToString("HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
                : "never";
            var failColor = hb.ConsecutiveFailures == 0 ? "green" : "red";
            lines.Add(new Markup(
                $"[cyan]{Markup.Escape(hb.Worker)}[/]  " +
                $"[grey]last:[/] {last}  " +
                $"[grey]failures:[/] [{failColor}]{hb.ConsecutiveFailures.ToString(CultureInfo.InvariantCulture)}[/]  " +
                $"[grey]grace:[/] {hb.GraceMs.ToString("F0", CultureInfo.InvariantCulture)}ms"));
        }

        return new Rows(lines);
    }

    private static string StatusColor(string status) => status switch
    {
        "Healthy" => "green",
        "Degraded" => "yellow",
        _ => "red",
    };
}

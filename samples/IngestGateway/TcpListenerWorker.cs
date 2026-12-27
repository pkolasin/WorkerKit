using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WorkerKit.Abstractions.Pipeline;
using WorkerKit.Hosting.Pipeline;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Samples.IngestGateway;

/// <summary>
/// Configured <see cref="ContinuousWorker"/> that accepts newline-delimited TCP messages and fans them out via <see cref="IMessageRouter{T}"/>.
/// </summary>
public sealed class TcpListenerWorker : ContinuousWorker
{
    private readonly IPAddress _address;
    private readonly int _port;
    private readonly GatewayQueues _queues;
    private readonly GatewaySink _sink;

    public TcpListenerWorker(ConfiguredWorkerContext context)
        : base(context.Services.GetRequiredService<WorkerContext>(), context.Name)
    {
        var addressText = context.Configuration["ListenAddress"];
        _address = string.IsNullOrWhiteSpace(addressText) ? IPAddress.Loopback : IPAddress.Parse(addressText);
        var portText = context.Configuration["Port"];
        _port = string.IsNullOrWhiteSpace(portText) ? 0 : int.Parse(portText, CultureInfo.InvariantCulture);
        _queues = context.Services.GetRequiredService<GatewayQueues>();
        _sink = context.Services.GetRequiredService<GatewaySink>();
    }

    protected override WorkerPipelinePhase ShutdownPhase => WorkerPipelinePhase.Input;

    public static IReadOnlyList<string> ValidateConfiguration(Microsoft.Extensions.Configuration.IConfigurationSection section)
    {
        var errors = new List<string>();
        if (section["ListenAddress"] is { } addr && !string.IsNullOrWhiteSpace(addr) && !IPAddress.TryParse(addr, out _))
        {
            errors.Add($"Invalid ListenAddress '{addr}'.");
        }

        if (section["Port"] is { } portText && !string.IsNullOrWhiteSpace(portText))
        {
            if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port < 0 || port > 65535)
            {
                errors.Add($"Invalid Port '{portText}'. Must be between 0 and 65535.");
            }
        }

        return errors;
    }

    protected override async Task RunAsync(CancellationToken cancellationToken)
    {
        var listener = new TcpListener(_address, _port);
        listener.Start();
        try
        {
            var actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _sink.BoundPorts[WorkerName] = actualPort;
            SetDetail("endpoint", $"{_address}:{actualPort}");
            Logger.LogInformation("TCP listener {Worker} listening on {Address}:{Port}", WorkerName, _address, actualPort);
            ReportActivity();

            while (!cancellationToken.IsCancellationRequested)
            {
                await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
                using var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                await HandleClientAsync(client, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!cancellationToken.IsCancellationRequested)
        {
            await WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var message = new GatewayMessage(WorkerName, line, Context.Time.GetUtcNow());
            await _queues.Router.RouteAsync(message, cancellationToken).ConfigureAwait(false);
            ReportSuccess();
        }
    }
}

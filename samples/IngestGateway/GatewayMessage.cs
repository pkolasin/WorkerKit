namespace WorkerKit.Samples.IngestGateway;

/// <summary>Message ingested from a configured TCP listener and routed through the pipeline.</summary>
/// <param name="Source">Name of the listener worker that received the line.</param>
/// <param name="Payload">Raw line payload.</param>
/// <param name="ReceivedAt">UTC timestamp when the line was received.</param>
public sealed record GatewayMessage(string Source, string Payload, DateTimeOffset ReceivedAt);

# IngestGateway Sample

End-to-end reference host combining **Continuous Workers** and **Unified Pipeline & Local IPC Control**:

- **Module catalog:** `GatewayModule : IWorkerModule` declares `WorkerTypes => ["tcp-listener"]`.
- **Configured input workers:** Two `tcp-listener` instances (`listener-a` on port `5101`, `listener-b` on port `5102`) with `ActivityWatchdog` and `ShutdownPhase = Input`.
- **Fan-out router:** `MessageRouter<GatewayMessage>` dispatches every ingested line to:
  - `primary` (`BoundedMemoryQueue<GatewayMessage>`, `Required` / `Wait`)
  - `secondary` (`BoundedMemoryQueue<GatewayMessage>`, `BestEffort` / `DropOldest`)
- **Output workers (`ShutdownPhase = Output`):**
  - `primary-output` uses pinned batch processing (`PeekBatchAsync` / `AcknowledgeAsync` / `DeadLetterAsync` for malformed `BAD:` lines).
  - `secondary-output` drains via `ReadAllAsync`.
- **Ordered two-phase shutdown:** Stops `Input` listeners first, completes and drains both queues, and only then stops `Output` workers.
- **Live status & runtime control over local IPC:**
  - `dotnet run -- workers` (live over IPC, falls back to `workers.json` when stopped)
  - `dotnet run -- workers pause listener-a`
  - `dotnet run -- workers resume listener-a`
  - `dotnet run -- workers restart listener-a`
  - `dotnet run -- modules` (lists `ingest-gateway` with worker type `tcp-listener`)

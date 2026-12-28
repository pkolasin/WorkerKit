# WorkerKit.Abstractions

WorkerKit.Abstractions defines the contracts shared by a WorkerKit connector and its host: commands, queues, pipeline messages, worker status and control, identity, options, and secret redaction.

- queues (`IWorkQueue<T>`, `IWorkQueueWriter<T>`, `WorkItem<T>`, `WorkItemEnqueueOptions`, `IWorkItemHandler<T>`, `PermanentWorkItemException`, `WorkQueueFullException`)
- pipeline contracts (`BoundedQueueFullMode`, `MessageDeliveryMode`, `MessageEnqueueResult`, `DeadLetterEntry<T>`, `IMessageDeadLetterSink<T>`, `WorkerPipelinePhase`)
- worker status and runtime control (`IWorkerController`, `WorkerControlAction`, `WorkerControlOutcome`, `WorkerControlResult`), plus worker heartbeats and iteration observers
- `IInstanceContext`
- `WorkerAppIdentity`
- `IDbConnectionFactory` (no database implementation in this package; `WorkerKit.Sql` registers one for `SqlServer`, `PostgreSQL`, and `Sqlite`)
- framework option types (`Health`, `Data`, `Instance`, `LogFile`, `Queue`, HTTP client endpoints, including optional streaming `BaseAddress` and `AutomaticDecompression`)
- reflection-free commands (`IWorkerCommand`, `CommandSpec`, `CommandOption<T>`, `CommandArgument<T>`, `EnumCommandOption<TEnum>`, `EnumCommandArgument<TEnum>`, `ICommandArgs`, `ICommandOutput`, `CommandOutputScope`). `CommandSpec.Parameters` exposes each parameter's `ValueType`, `IsRequired`, `AllowedValues`, and `IsSensitive`. Agent exposure is opt-in: `ForAgents(CommandRisk)` sets `AgentVisible` and a `CommandRisk` of `ReadOnly`, `Mutating`, or `Destructive`. The default is hidden
- secret redaction (`IRedactor`, `SecretKeyRules`, `SecretMask`)

This package does not reference the generic host, a logging provider, OpenTelemetry, or System.CommandLine.
A command declares a static `CommandSpec`. `WorkerKit.Hosting` turns that spec into System.CommandLine and resolves the command from DI when it runs.

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit

# WorkerKit.Abstractions

Contracts for a WorkerKit connector:

- queues (`IWorkQueue<T>`, `IWorkQueueWriter<T>`, `WorkItem<T>`, `WorkItemEnqueueOptions`, `IWorkItemHandler<T>`, `PermanentWorkItemException`)
- worker heartbeats and iteration observers
- `IInstanceContext`
- `WorkerAppIdentity`
- `IDbConnectionFactory` (no database implementation in this package; `WorkerKit.Sql` registers one for `SqlServer` and `PostgreSQL`)
- framework option types (`Health`, `Data`, `Instance`, `LogFile`, `Queue`, HTTP client endpoints, including optional streaming `BaseAddress` and `AutomaticDecompression`)
- reflection-free commands (`IWorkerCommand`, `CommandSpec`, `CommandOption<T>`, `CommandArgument<T>`, `EnumCommandOption<TEnum>`, `EnumCommandArgument<TEnum>`, `ICommandArgs`, `ICommandOutput`, `CommandOutputScope`). `CommandSpec.Parameters` exposes each parameter's `ValueType`, `IsRequired`, `AllowedValues`, and `IsSensitive`. Agent exposure is opt-in: `ForAgents(CommandRisk)` sets `AgentVisible` and a `CommandRisk` of `ReadOnly`, `Mutating`, or `Destructive`. The default is hidden
- secret redaction (`IRedactor`, `SecretKeyRules`, `SecretMask`)

This package does not reference the generic host, a logging provider, OpenTelemetry, or System.CommandLine.
A command declares a static `CommandSpec`. `WorkerKit.Hosting` turns that spec into System.CommandLine and resolves the command from DI when it runs.

Repository: https://github.com/pkolasin/WorkerKit

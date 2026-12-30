# WorkerKit repository

This file is for agents changing https://github.com/pkolasin/WorkerKit. It is the repo-wide source for principles, the build and test commands, and the core contracts. Detailed rules for matching paths live in `.cursor/rules/`. Pull request review checks live in `.cursor/BUGBOT.md`. A generated connector has its own `AGENTS.md`. Narrative docs are indexed in [llms.txt](llms.txt).

## Build and test

SDK 10 (`global.json`) and the .NET 8 targeting pack. The libraries multi-target `net8.0` and `net10.0`. .NET 9 projects use the `net8.0` assets. There is no `net9.0` target.

```bash
dotnet test WorkerKit.sln --nologo -warnaserror
```

Keep that command green. `TreatWarningsAsErrors` is already set. Do not weaken either switch to get a change through.

In-repo projects reference WorkerKit with `ProjectReference`. A `PackageReference` to `WorkerKit.*` fails the build, because it would compile against a cached nupkg.

## Packages

Publishable projects are WorkerKit.Abstractions, WorkerKit.Hosting, WorkerKit.Logging.Serilog, WorkerKit.Mcp, WorkerKit.Soap, WorkerKit.Sql, WorkerKit.Sql.PostgreSql, WorkerKit.Sql.Sqlite, WorkerKit.Sql.SqlServer, WorkerKit.Testing, and WorkerKit.Templates. Projects under `samples/` (including `samples/ExampleHost`) are not packed. Local and CI packs are `0.1.1-dev.<build>`. A version with no `-dev` suffix is produced only by the release workflow from a tag. CI and release pack lines live in `.github/workflows` and are maintained outside agent changes. Those workflows pack Abstractions, Hosting, Mcp, Soap, Sql, Testing, and Templates. WorkerKit.Logging.Serilog and the three SQL provider packages are packed from this repository; adding them to those workflow pack lines is an owner change.

## Public API and XML docs

WorkerKit.Abstractions, WorkerKit.Hosting, WorkerKit.Logging.Serilog, WorkerKit.Mcp, WorkerKit.Soap, WorkerKit.Sql, WorkerKit.Sql.PostgreSql, WorkerKit.Sql.Sqlite, WorkerKit.Sql.SqlServer, and WorkerKit.Testing ship XML documentation. Every public and protected member needs a `///` comment that matches the code: `summary`, and `param`, `typeparam`, `returns`, and `exception` where they apply. A new or changed public API belongs in that project's `PublicAPI.Unshipped.txt`. Leave `PublicAPI.Shipped.txt` unchanged for an unreleased API.

Where those switches are set, and the `IsAotCompatible` constraint on WorkerKit.Abstractions, WorkerKit.Hosting, WorkerKit.Mcp, WorkerKit.Sql, WorkerKit.Sql.PostgreSql, WorkerKit.Sql.Sqlite, and WorkerKit.Testing, is in `.cursor/rules/public-api.mdc`.

## AOT compatibility

AOT-compatible packages set `<IsAotCompatible>true</IsAotCompatible>` and must build with zero IL2xxx/IL3xxx warnings under `-warnaserror`: WorkerKit.Abstractions, WorkerKit.Hosting, WorkerKit.Mcp, WorkerKit.Sql, WorkerKit.Sql.PostgreSql, WorkerKit.Sql.Sqlite, and WorkerKit.Testing. Future WorkerKit.Queues.Sql packages join this tier when they land.

Non-AOT packages, because of external reflection dependencies: WorkerKit.Logging.Serilog, WorkerKit.Soap, and WorkerKit.Sql.SqlServer.

Do not remove `<IsAotCompatible>true</IsAotCompatible>` from an AOT-tier package. Do not add `#pragma warning disable` for IL2xxx/IL3xxx, a `<NoWarn>` that includes those warnings, or `[UnconditionalSuppressMessage("Trimming"|"AOT", ...)]` without explicit justification and approval. A new public API in an AOT-tier package stays free of runtime reflection unless it is marked `[RequiresUnreferencedCode]` or `[RequiresDynamicCode]`, and even then prefer an AOT-safe design.

`AotCompatibilityContractTests` in `tests/WorkerKit.Hosting.Tests` checks `IsTrimmable` assembly metadata, `IsAotCompatible` metadata when the target framework emits it, and the project switch.

## CLI output

`--json` is a recursive global option. Success writes one document, `{ "ok": true, "data": ... }`. Failure writes `{ "ok": false, "error": { "code": "...", "message": "..." } }`. The stable `error.code` values are `invalid_configuration` and `command_failed` (`CommandErrorCodes`). `run` accepts the flag and ignores it. Its console logs stay on standard output, and a host failure is written to standard error. `mcp serve` accepts the flag and ignores it, because standard output is the MCP protocol. Every other command sends console logs to standard error, so standard output stays the command result.

Handlers write through `ICommandOutput` in `WorkerKit.Abstractions.Commands`. `WriteResult<T>` serializes with a `JsonTypeInfo<T>`. `CommandOutputScope` is an `AsyncLocal` scope: a singleton handler writes into whichever scope is active on the calling flow. `IRedactor` in `WorkerKit.Abstractions.Security` masks secret configuration in that output and in exception text.

`CommandJsonTests`, `ConsoleLogRoutingTests`, and `RedactorTests` in `tests/WorkerKit.Hosting.Tests/CliOutputContractTests.cs` cover the envelope, the log streams, and redaction.

## Do not

- Edit `.github/workflows`. Action versions and release publishing are maintained outside agent changes.
- Add private product names. Sample names in this repo are ExampleHost, VIES, Open-Meteo, and Outbound.
- Clear the NuGet global packages folder. Template tests and documentation pack tests use a private `NUGET_PACKAGES` directory and `WorkerKitIsolatedIntermediate`.
- Invent host behavior. `README.md` and the XML docs describe the commands, the instance lock, telemetry opt-in, and `IsEnabled`.

## Generated and checked-in files

`doc/cli.md` is the checked-in ExampleHost `help --markdown` output. `Cli_reference_in_doc_is_up_to_date` in `tests/ExampleHost.Tests/CliHelpTests.cs` fails when the file does not match the command tree. Regenerate it from the repository root:

```bash
dotnet run --project samples/ExampleHost --no-launch-profile -- help --markdown > doc/cli.md
```

`--no-launch-profile` keeps the launch-settings banner out of the file.

`samples/Vies/Generated/CheckVatService.cs` is generated by `dotnet-svcutil` 8.0.0 from `samples/Vies/wsdl/checkVatService.wsdl`. The solution build does not run the generator and does not download the WSDL. Do not edit that file by hand. Regenerate it with `samples/Vies/regenerate-vies.sh`. The tool runs on the .NET 9 runtime:

```bash
dotnet tool install --global dotnet-svcutil --version 8.0.0
./samples/Vies/regenerate-vies.sh
```

The script writes `samples/Vies/Generated/CheckVatService.cs` and removes the net6-era `CloseAsync` `#if` block, because `ClientBase<T>` already provides `CloseAsync`.

## Paths with their own rules

- Deploy scripts under `src/WorkerKit.Hosting/build/deploy/` read the service name, environment prefix, executable, and install paths from `workerkit.app.json`. PowerShell 5.1 syntax, `shellcheck`, and line endings are in `.cursor/rules/deploy-scripts.mdc`.
- SQL dialect changes cover SQL Server, PostgreSQL, and SQLite. Quoting, insert-if-missing, and the integration-test skip are in `.cursor/rules/sql-dialects.mdc`.
- When host behavior or a connector convention changes, update `src/WorkerKit.Templates/content/workerkit-connector/` and its `AGENTS.md` in the same change. Tokens and `dotnet new` conditionals are in `.cursor/rules/template.mdc`.

## Optional integration tests

SQL integration tests in `tests/WorkerKit.Sql.Tests/SqlIntegrationTests.cs` use `IntegrationFact` and the trait `Category=Integration`. They skip unless `WORKERKIT_INTEGRATION` is `1`. They start Testcontainers (`mcr.microsoft.com/mssql/server:2022-latest` and `postgres:17`) and need Docker. The default `dotnet test WorkerKit.sln --nologo -warnaserror` does not start a container. To run them against an existing server without Docker, also set `WORKERKIT_TEST_POSTGRESQL` and/or `WORKERKIT_TEST_SQLSERVER` to a connection string; a test for that provider then uses that server instead of starting a container.

```bash
WORKERKIT_INTEGRATION=1 dotnet test tests/WorkerKit.Sql.Tests/WorkerKit.Sql.Tests.csproj --nologo -warnaserror --filter Category=Integration
```

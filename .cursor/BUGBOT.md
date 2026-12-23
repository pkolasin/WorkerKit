# WorkerKit review

Flag a diff that breaks one of the checks below. `AGENTS.md` is the repo-wide contract. Path-specific detail is in `.cursor/rules/`.

## Public API

Applies to `src/WorkerKit.Abstractions`, `src/WorkerKit.Hosting`, `src/WorkerKit.Logging.Serilog`, `src/WorkerKit.Mcp`, `src/WorkerKit.Soap`, `src/WorkerKit.Sql`, `src/WorkerKit.Sql.PostgreSql`, `src/WorkerKit.Sql.Sqlite`, `src/WorkerKit.Sql.SqlServer`, and `src/WorkerKit.Testing`.

- A new or changed public or protected API must be added to that project's `PublicAPI.Unshipped.txt`.
- `PublicAPI.Shipped.txt` stays unchanged for an unreleased API.
- Public and protected members need a `///` comment (`summary`, and `param`, `typeparam`, `returns`, and `exception` where they apply). CS1591 is an error on these projects.
- `WorkerKit.Abstractions`, `WorkerKit.Hosting`, `WorkerKit.Mcp`, `WorkerKit.Sql`, `WorkerKit.Sql.PostgreSql`, `WorkerKit.Sql.Sqlite`, and `WorkerKit.Testing` set `IsAotCompatible`. Flag a new public API on those packages that needs runtime reflection, unless the API is already marked `[RequiresUnreferencedCode]` or `[RequiresDynamicCode]`. Prefer an AOT-safe design even when those attributes would be legal.
- Flag removal of `<IsAotCompatible>true</IsAotCompatible>` from any AOT-tier package.
- Flag a new `#pragma warning disable` for IL2xxx or IL3xxx, a `<NoWarn>` that adds IL2xxx or IL3xxx, or `[UnconditionalSuppressMessage("Trimming"|"AOT", ...)]` without explicit justification and approval.
- Non-AOT packages, due to external reflection dependencies, are WorkerKit.Logging.Serilog, WorkerKit.Soap, and WorkerKit.Sql.SqlServer. Future WorkerKit.Queues.Sql joins the AOT tier when it lands.

## CLI output

- `run` keeps console logs on standard output, ignores `--json`, and writes a host failure to standard error. Every other command sends diagnostic and log output to standard error. Flag a log or diagnostic written to standard output outside `run`.
- Command handlers write through `ICommandOutput` (`WriteLine`, `WriteError`, or `WriteResult<T>` with a `JsonTypeInfo<T>`). Flag a handler that writes with `Console` directly.
- Secret configuration and error text go through `IRedactor`. Flag a command result, JSON envelope, or exception message that includes a secret value without it.
- `--json` stays one document: `{ "ok": true, "data": ... }` or `{ "ok": false, "error": { "code": "...", "message": "..." } }`. Flag a second document or a different shape.

## Build strictness

- Flag a change that turns off `TreatWarningsAsErrors`, removes `-warnaserror` from the documented `dotnet test WorkerKit.sln` command, or drops CS1591 from `WarningsAsErrors` on the library projects.
- In-repo projects reference WorkerKit with `ProjectReference`. Flag a new `PackageReference` whose `Include` starts with `WorkerKit.` inside `WorkerKit.sln`. The connector template under `src/WorkerKit.Templates/content/workerkit-connector/` references the packages on purpose and switches to `ProjectReference` when `-p:UseLocalWorkerKit` is set.

## Workflows and names

- Flag edits under the repository `.github/workflows` directory. Action versions and release publishing are maintained outside agent changes. `src/WorkerKit.Templates/content/workerkit-connector/.github/workflows/ci.yml` is template content, not this repository's workflow.
- Flag a private product name added to the repository. Sample names this repository uses are ExampleHost, VIES, Open-Meteo, and Outbound.

## Generated files

- `doc/cli.md` is generated. Flag a hand edit. Regenerate with `dotnet run --project samples/ExampleHost --no-launch-profile -- help --markdown > doc/cli.md`. A command-tree change that leaves the file stale fails `Cli_reference_in_doc_is_up_to_date`.
- `samples/Vies/Generated/CheckVatService.cs` is generated. Flag a hand edit. Regenerate with `samples/Vies/regenerate-vies.sh`.

## Deploy scripts

For files under `src/WorkerKit.Hosting/build/deploy/`:

- PowerShell must parse on Windows PowerShell 5.1. Flag `? :`, `&&`, `||`, or `??` in script code. Comments that document the ban are fine.
- Bash must pass `shellcheck -x`.
- Service names, the environment prefix, and install paths come from `workerkit.app.json`. Flag a hard-coded service name.
- Flag a `*.ps1` file saved with LF, or a `*.sh` file saved with CRLF. `.gitattributes` requires CRLF for `*.ps1` and LF for `*.sh`.

## SQL dialects

A change to SQL text, identifier quoting, or error classification must cover `SqlServerDialect`, `PostgreSqlDialect`, and `SqliteDialect`. Shared rendering lives in `WorkerKitSqlDialect`. Flag a one-sided change. Identifiers go through `QuoteIdentifier`.

SQL Server `WorkerKitInsert.InsertIfMissingAsync` re-reads after errors 2601 or 2627 only when `transaction` is null. When a caller transaction is set, SQL Server uses the hold-lock insert. Flag a SQL Server unique-violation retry of the plain `INSERT` ... `OUTPUT` statement inside a transaction.

## Template

A change to host behavior or connector conventions must update `src/WorkerKit.Templates/content/workerkit-connector/` and `src/WorkerKit.Templates/content/workerkit-connector/AGENTS.md` in the same pull request. Flag a host change that leaves that template or its `AGENTS.md` stale.

Flag a checked-in template edit that substitutes a replacement token (`Contoso.Billing`, `ContosoBilling`, `contoso-billing`, `CONTOSOBILLING`, `WKVER`, `__TARGET_FRAMEWORK__`, `__SDK_VERSION__`, `__DOTNET_IMAGE_TAG__`, `__WORKERKIT_VERSION__`, `CONNECTOR_NAME_VALUE`, `aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee`) or that adds a C# `#if` where `dotnet new` would treat it as a template conditional. JSON conditionals stay `//#if` / `//#endif`.

# WorkerKit review rules

Cursor Bugbot reads [`.cursor/BUGBOT.md`](.cursor/BUGBOT.md), which links to this file. Flag a diff that breaks one of the checks below. `AGENTS.md` is the repository instruction file.

## Public API

Applies to `src/WorkerKit.Abstractions`, `src/WorkerKit.Hosting`, `src/WorkerKit.Soap`, `src/WorkerKit.Sql`, and `src/WorkerKit.Testing`.

- A new or changed public or protected API must be added to that project's `PublicAPI.Unshipped.txt`.
- `PublicAPI.Shipped.txt` stays unchanged for an unreleased API.
- Public and protected members need a `///` comment (`summary`, and `param`, `typeparam`, `returns`, and `exception` where they apply). CS1591 is an error on these projects.

## Build strictness

- Flag a change that turns off `TreatWarningsAsErrors`, removes `-warnaserror` from the documented `dotnet test WorkerKit.sln` command, or drops CS1591 from `WarningsAsErrors` on the library projects.
- In-repo projects reference WorkerKit with `ProjectReference`. Flag a new `PackageReference` whose `Include` starts with `WorkerKit.` inside `WorkerKit.sln`. The connector template under `src/WorkerKit.Templates/content/workerkit-connector/` references the packages on purpose and switches to `ProjectReference` when `-p:UseLocalWorkerKit` is set.

## Workflows and names

- Flag edits under the repository `.github/workflows` directory. Action versions and release publishing are maintained outside agent changes. `src/WorkerKit.Templates/content/workerkit-connector/.github/workflows/ci.yml` is template content, not this repository's workflow.
- Flag a private product name added to the repository. Sample names this repository uses are ExampleHost, VIES, Open-Meteo, and Outbound. The full rule is in `AGENTS.md`.

## Generated files

- `doc/cli.md` is generated. Flag a hand edit. Regenerate with `dotnet run --project src/ExampleHost --no-launch-profile -- help --markdown > doc/cli.md`. A command-tree change that leaves the file stale fails `Cli_reference_in_doc_is_up_to_date`.
- `samples/Vies/Generated/CheckVatService.cs` is generated. Flag a hand edit. Regenerate with `samples/Vies/regenerate-vies.sh`.

## Deploy scripts

For files under `src/WorkerKit.Hosting/build/deploy/`:

- PowerShell must parse on Windows PowerShell 5.1. Flag `? :`, `&&`, `||`, or `??` in script code. Comments that document the ban are fine.
- Bash must pass `shellcheck -x`.
- Service names, the environment prefix, and install paths come from `workerkit.app.json`. Flag a hard-coded service name.

## SQL dialects

A change to SQL text, identifier quoting, or error classification must cover both `SqlServerDialect` and `PostgreSqlDialect`. Shared rendering lives in `WorkerKitSqlDialect`. Flag a one-sided change. Identifiers go through `QuoteIdentifier`.

## Template

A change to host behavior or connector conventions must update `src/WorkerKit.Templates/content/workerkit-connector/` and `src/WorkerKit.Templates/content/workerkit-connector/AGENTS.md` in the same pull request. Flag a host change that leaves that template or its `AGENTS.md` stale.

Flag a checked-in template edit that substitutes a replacement token (`Contoso.Billing`, `ContosoBilling`, `contoso-billing`, `CONTOSOBILLING`, `WKVER`, `__TARGET_FRAMEWORK__`, `__SDK_VERSION__`, `__DOTNET_IMAGE_TAG__`, `__WORKERKIT_VERSION__`, `CONNECTOR_NAME_VALUE`, `aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee`) or that adds a C# `#if` where `dotnet new` would treat it as a template conditional. JSON conditionals stay `//#if` / `//#endif`.

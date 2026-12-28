# Contributing

WorkerKit lives at https://github.com/pkolasin/WorkerKit. The libraries under `src/WorkerKit.*` are the packages. Projects under `samples/` (including `samples/ExampleHost`) are examples and are not published.

## Build and test

Install the .NET SDK 10 (see `global.json`) and the .NET 8 targeting pack, then run:

```bash
dotnet test WorkerKit.sln --nologo -warnaserror
```

## Generated agent reference and Agent Skill copies

`llms-full.txt` is generated from `README.md`, the guides in `doc/`, the package READMEs, and `skills/workerkit-connector/SKILL.md`. `Llms_full_reference_is_up_to_date` in `tests/ExampleHost.Tests` fails when it is stale. Regenerate it with:

```powershell
$env:WORKERKIT_UPDATE_LLMS_FULL="1"
dotnet test tests/ExampleHost.Tests/ExampleHost.Tests.csproj --filter Llms_full_reference_is_up_to_date
Remove-Item Env:WORKERKIT_UPDATE_LLMS_FULL
```

`skills/workerkit-connector/SKILL.md` is the canonical Agent Skill. When it changes, copy it unchanged to `.agents/skills/workerkit-connector/SKILL.md` and to `src/WorkerKit.Templates/content/workerkit-connector/.agents/skills/workerkit-connector/SKILL.md`. `Agent_skill_copies_are_identical` checks that the three files are byte-for-byte identical.

A local pack is a prerelease, `0.1.1-dev.local`, unless `WorkerKitBuildNumber` is set. Publishing to nuget.org is done by the release workflow from a `v*` tag, not from a pull request.

## Pull requests

Open a pull request against `main`. Keep the test command above green. Describe the behavior change in the pull request. Security reports go through [SECURITY.md](SECURITY.md), not a public issue.

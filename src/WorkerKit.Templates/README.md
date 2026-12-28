# WorkerKit.Templates

WorkerKit.Templates is the `dotnet new` template package that generates a WorkerKit connector project with a host, tests, CLI reference, and optional Docker files. Install the nupkg, then generate a project:

```bash
dotnet new install WorkerKit.Templates.<version>.nupkg
dotnet new workerkit-connector -n Contoso.Billing
```

`-n` is the product name and the C# namespace. It must match `^[A-Za-z][A-Za-z0-9]*(\.[A-Za-z][A-Za-z0-9]*)*$`. The host project is `src/<Name>.Host`, and the environment prefix is derived from that name (`Contoso.Billing` becomes `CONTOSOBILLING`).

```text
--env-prefix <prefix>       letters, digits, and single underscores between them (no leading, trailing, or consecutive `_`); empty derives the prefix from the name
--framework net10.0|net8.0  host and test target framework (default net10.0)
--workerkit-version <ver>   WorkerKit package version (default is this template package's version)
--queue                     add a sample in-memory queue worker (default off)
--docker                    include Dockerfile and .dockerignore (default on)
```

`dotnet publish` of the generated host writes `deploy/` and `workerkit.app.json` from the WorkerKit.Hosting package. Build against a local WorkerKit checkout with `-p:UseLocalWorkerKit=<path>`.

## Agent skill

Coding agents can use the `workerkit-connector` Agent Skill. Copy [`.agents/skills/workerkit-connector`](https://github.com/pkolasin/WorkerKit/tree/main/.agents/skills/workerkit-connector) (identical to [`skills/workerkit-connector`](https://github.com/pkolasin/WorkerKit/tree/main/skills/workerkit-connector)) into the `.agents/skills/` directory of the connector repository, or into `~/.agents/skills/` for the current user.

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit

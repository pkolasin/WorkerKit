# Native AOT and trimming

WorkerKit.Abstractions, WorkerKit.Hosting, WorkerKit.Mcp, WorkerKit.Sql, WorkerKit.Sql.PostgreSql, WorkerKit.Sql.Sqlite, and WorkerKit.Testing set `IsAotCompatible`. A few public APIs in these packages still use reflection. They are annotated with `RequiresUnreferencedCode` and `RequiresDynamicCode`, so a Native AOT publish reports IL2026 and IL3050 at each call. This page lists them and their replacements.

## Reflection-based public APIs

| API | Package | Status | Replacement |
| --- | --- | --- | --- |
| `AddValidatedOptions<TOptions>` | WorkerKit.Hosting | Reflection binding and data-annotation validation | `AddBoundOptions<TOptions>` with an application bind delegate and an `IValidateOptions<TOptions>` |
| `AddResilientJsonClient<TClient, TImplementation, TOptions>` | WorkerKit.Hosting | Obsolete since 0.5. Reflection options binding | `AddRestClient` with a source-generated `JsonSerializerContext`; extra options through `AddBoundOptions` |
| `AddStreamingClient<TClient, TImplementation, TOptions>` | WorkerKit.Hosting | Obsolete since 0.5. Reflection options binding | `AddStreamingClient(name, section)` with `AddTypedClient`, or `AddStreamingClient<TClient, TImplementation>(section)` |

`ReflectionOptionsBinder` is internal and is used only by `AddValidatedOptions`.

See [Migrating from the reflection-based HTTP clients](http-client.md#migrating-from-the-reflection-based-http-clients).

## SQL

WorkerKit.Sql, WorkerKit.Sql.PostgreSql, and WorkerKit.Sql.Sqlite set `IsAotCompatible` and are AOT-compatible with these caveats:

- Queue payloads need a source-generated `JsonTypeInfo<T>`: register `AddSqlWorkQueue<T>(jsonTypeInfo, configure)`. The SQL packages do not use an object mapper such as Dapper; `BulkColumn<T>` reads values with a caller-supplied selector.
- None of the SQL packages marks an API `RequiresUnreferencedCode` or `RequiresDynamicCode`. The constructor, `ClrType` property, and `For` method of `BulkColumn<T>` carry `DynamicallyAccessedMembers(PublicFields | PublicProperties)`, which preserves those members for the SQL Server bulk stage writer.
- A Native AOT publish that uses bulk copy through `BulkColumn<T>` currently reports one trimming warning, IL2078, at the getter of `BulkColumn<T>.ClrType`. With warnings treated as errors, that publish fails. The library itself builds without warnings. A probe that used the SQLite queue, schema migrations, and bulk copy ran correctly under Native AOT.

WorkerKit.Sql.SqlServer is outside the AOT tier because Microsoft.Data.SqlClient reports trimming and AOT warnings.

## Packages outside the AOT tier

| Package | Notes |
| --- | --- |
| WorkerKit.Hosting.AspNetCore | `IsAotCompatible` is not set. |
| WorkerKit.Logging.Serilog | External reflection dependencies in Serilog configuration. |
| WorkerKit.Soap | Not documented as AOT-compatible. |
| WorkerKit.Sql.SqlServer | Not AOT-compatible because of Microsoft.Data.SqlClient. |
| WorkerKit.Templates | Template package, not a runtime library. |

## Binding options without reflection

`AddBoundOptions<TOptions>` calls the bind delegate, validates on start, reloads when configuration changes, and records the section so `check-config` lists its keys. It does not validate data annotations by itself. Register an `IValidateOptions<TOptions>`, preferably a source-generated `[OptionsValidator]` partial class, and enable the configuration binding generator in the application project:

```xml
<PropertyGroup>
  <EnableConfigurationBindingGenerator>true</EnableConfigurationBindingGenerator>
</PropertyGroup>
```

```csharp
services.AddBoundOptions<PartnerOptions>(
    configuration.GetSection("Partner"),
    static (options, section) => section.Bind(options));
services.AddSingleton<IValidateOptions<PartnerOptions>, PartnerOptionsValidator>();

[OptionsValidator]
public sealed partial class PartnerOptionsValidator : IValidateOptions<PartnerOptions>;
```

Without the binding generator, `configuration.Bind(options)` itself uses reflection and reports IL2026 and IL3050.

The generated validator reports SYSLIB1212 when a member type has validation annotations and the member has no `[ValidateObjectMembers]`, for example `HttpClientEndpointOptions.Resilience`. This is a compiler warning, not an IL warning. Endpoint rules are already checked by `HttpClientEndpointOptionsValidator<TOptions>`, which a derived HTTP options type can register as well:

```csharp
services.AddSingleton<IValidateOptions<PartnerOptions>>(
    new HttpClientEndpointOptionsValidator<PartnerOptions>(requireBaseAddress: true));
```

The `workerkit-connector` template binds `SampleWorkerOptions` this way and enables the binding generator.

## AOT publish check

The `AOT` workflow publishes the generated connector template, `samples/IngestGateway`, and `samples/SpectreDashboard` for linux-x64 with Native AOT and treats warnings as errors. The manual macOS workflow publishes `samples/IngestGateway` for osx-arm64.

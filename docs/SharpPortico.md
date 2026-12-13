# SharpPortico — Developer Guide

SharpPortico is an **incremental source generator** (built with C# 15, running on .NET 11) that converts OpenAPI 3.0/3.1 specs (YAML/JSON) into production-ready **gRPC services, protobuf messages and modern C# clients** at compile time. It is fully **reflection-free and NativeAOT-safe**.

The optional **proxy mode** turns SharpPortico into a gRPC↔REST gateway: local .NET apps call a generated gRPC service, while the server forwards to a legacy REST API (with X-Api-Key / OAuth2 outbound auth and an optional response cache).

**The rest of the documentation:** [index](README.md) · [alternatives](alternatives.md) · [reference](reference.md) · [presence](presence.md) · [diagnostics](diagnostics.md) · [changelog](../CHANGELOG.md).

---

## 1. NuGet packages

| Package | What it contains |
| --- | --- |
| `SharpPortico.SourceGenerator` | The generator (reference as an Analyzer) |
| `SharpPortico.Runtime` | AOT-safe runtime helpers incl. the proxy pipeline (`IRestClient`, `IProxyCache`, `IKeyProvider`, `IClientKeyValidator`, audit) |
| `SharpPortico.Cli` | `dotnet sharpportico generate` — spec preview/validation: what the mapping makes of a spec, and the `.proto` descriptor a build of it would embed |

> All packages carry the SharpPortico logo icon and a short NuGet readme (see `src/*/README.md`). Current version: **2.1.1**, defined once in `Directory.Build.props` (`SharpPorticoProductVersion`) — see [CHANGELOG](../CHANGELOG.md). It is a minor release over `2.0.0`: the generated code, the runtime API and every mapping rule are unchanged, so upgrading is a version number and nothing else. What moved is underneath — YAML is read by this repository now (SharpYaml `3.18.0`, which `Microsoft.OpenApi.YamlReader` cannot load beside), the toolchain names C# 15 instead of `preview`, and the AOT/trim analyzers run on `SharpPortico.Runtime` in every build. Two changes are worth knowing before you upgrade: `HttpRestClient` takes an optional `compressRequests`, and `AddSharpPorticoProxyCore` refuses a configuration that cannot work at registration instead of letting the first call fail. The `net11.0` requirement is unchanged since `2.0.0`, so a project still on `net10.0` stays on `1.5.0`. The survey behind those decisions is [docs/research/csharp15-dotnet11.md](research/csharp15-dotnet11.md).

---

## 2. Quick start — generate a gRPC service

```xml
<ItemGroup>
  <ProjectReference Include="..\..\src\SharpPortico.SourceGenerator\SharpPortico.SourceGenerator.csproj"
                    ReferenceOutputAssembly="false"
                    OutputItemType="Analyzer"
                    PrivateAssets="all" />
  <!-- The parser, and the closure it loads: Roslyn resolves an analyzer's dependencies from the folder it
       found the analyzer in, which is what a NuGet package's analyzers/dotnet/cs folder does by itself. -->
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)Microsoft.OpenApi.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)SharpYaml.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Text.Json.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Text.Encodings.Web.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)Microsoft.Bcl.AsyncInterfaces.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Buffers.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Memory.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Numerics.Vectors.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Runtime.CompilerServices.Unsafe.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Threading.Tasks.Extensions.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.IO.Pipelines.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)System.Collections.Immutable.dll" />
  <Analyzer Include="$(SharpPorticoGeneratorOutDir)SharpPortico.Abstractions.dll" />
</ItemGroup>
```

> The samples do the same through a target that registers every DLL in that folder except the compiler's own and
> the generator itself (see `AddGeneratorDependencies` in `samples/*/*.csproj`), so a dependency added to the
> package cannot be forgotten here one at a time.

Declare the spec **either** via an assembly attribute **or** `<AdditionalFiles>`:

```csharp
// AssemblyInfo.cs
using SharpPortico;

[assembly: OpenApiToGrpc("openapi/users.yaml", "UserService", "MyApp.Generated")]
```

```xml
<ItemGroup>
  <AdditionalFiles Include="openapi/**/*.yaml" />
</ItemGroup>
```

Use the generated client:

```csharp
using var channel = GrpcChannel.ForAddress("http://localhost:50051");
var client = UserServiceClient.Create(channel);

var user = await client.GetUserAsync(42);                     // scalar overload
var created = await client.CreateUserAsync(new CreateUserRequest { ... });
```

Generated per spec `users.yaml` (namespace `MyApp.Generated`):

- `Users.g.cs` — protobuf messages, `UserService` contract, `UserServiceBase`, `UserServiceClient`, DI
- `Users.proto.cs` — the `.proto` descriptor (const string)

---

## 3. Proxy mode — gRPC clients → legacy REST

> For the adoption view — the topology, and everything you can do **without changing the legacy service** (and
> where that promise runs out) — see [proxy-gateway.md](proxy-gateway.md).

### 3.1 Enable + host

```csharp
[assembly: OpenApiToGrpc("openapi/users.yaml", "UserService", "MyApp.Generated",
    EnableProxyGeneration = true,
    ProxyBaseUrl = "https://corporate.example",
    ProxyApiKeyHeaderName = "X-Api-Key",
    ProxyCacheTtlSeconds = 60,
    ProxyClientKeyMode = ClientKeyMode.None,
    ProxyAuditEnabled = true)]
```

```csharp
// Host the generated proxy in your gRPC server
var options = new ProxyOptions
{
    BaseUrl = "https://corporate.example",
    ApiKeyHeaderName = "X-Api-Key",
    CacheTtl = TimeSpan.FromSeconds(60),
    ClientKeyMode = ClientKeyMode.None
};

using var http = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
var rest = new HttpRestClient(http, options.BaseUrl);

server.Services.Add(UserService.BindService(
    new UserServiceProxy(options, rest, cache: new MemoryProxyCache(memoryCache), keys: keyProvider)));
```

### 3.2 Caching + per-call bypass

GET responses are cached (respecting `CacheTtl`). Clients can bypass per call:

```csharp
using var headers = new Metadata { { "x-portico-bypass-cache", "true" } };
var fresh = await client.GetUserAsync(new GetUserRequest { Id = 42 }, headers);
```

### 3.3 Client authentication (`ProxyClientKeyMode`)

- `None` — no inbound check.
- `Forward` — the client key (`x-portico-key`) is forwarded 1:1 as the outbound API key.
- `Own` — validate a ULID-shaped client key against an allowed list (`UlidClientKeyValidator` / `IClientKeyValidator`), then use the configured outbound key.

### 3.4 Keys are never hardcoded

Outbound keys always come from `IKeyProvider`:

```csharp
// config-backed
services.AddSingleton<IKeyProvider>(_ => new ConfigurationKeyProvider(configuration));

// Key Vault / custom
services.AddSingleton<IKeyProvider>(_ =>
    new DelegateKeyProvider(name => secretClient.GetSecret(name).Value.Value));

// composite (first hit wins)
services.AddSingleton<IKeyProvider>(_ =>
    new CompositeKeyProvider(configProvider, vaultProvider));
```

### 3.5 Audit logging

Set `ProxyAuditEnabled = true` (or inject `IProxyAuditLogger`). The default logs: **service, RPC, client key id, peer, cache-hit, HTTP status, timestamp**.

---

## 4. Mapping rules (summary)

| OpenAPI | gRPC / protobuf |
| --- | --- |
| paths + HTTP verb | Unary RPC (streaming via `x-grpc-streaming` or large POST) |
| path/query/header params | Single `*Request` message |
| body | Nested message; `application/octet-stream` → `bytes` |
| response | `*Response` message (+ google.rpc.Status-shaped error wrapper) |
| components/schemas | `message` definitions (`$ref`, `allOf`, `oneOf`/`anyOf`) |
| free-form object (`additionalProperties`) | `google.protobuf.Struct`, with the descriptor importing `google/protobuf/struct.proto` |
| arrays | `repeated` |
| `nullable: true` (3.0), or `"null"` among a 3.1 type array's members | `optional` on a singular scalar — proto3 presence, so "never set" and "set to the default" stay different answers, and the message gains `Has…`/`Clear…` members. A nullable array or element is reported (`SP2000`) instead: a repeated field can neither be null nor hold an absent element |
| enums | protobuf enums |
| auth | metadata helpers + a `{Service}AuthInterceptor` client interceptor that attaches the credential to every call |
| pagination | `page/limit/cursor/next_page_token` detection |
| 3.1 `type` array (`["string", "null"]`) | the one type the members name — `optional` when `null` is one of them — or `google.protobuf.Value` when several types are |
| 3.1 `const` | the one-member enumeration the value already is |
| 3.1 tuple (`prefixItems`) | `repeated` — the fixed length and the per-position types are reported, not carried |
| 3.1 `contentEncoding: base64` | `bytes` |
| 3.1 numeric `exclusiveMinimum` / `exclusiveMaximum` | the 3.0 `minimum`/`maximum` + flag pair (protobuf carries no bound) |
| 3.1 `$defs` reference | the definition, hoisted to where the parser resolves it |
| 3.1 `webhooks` | an RPC like every other operation — a webhook is a call the API makes to *you* |

A 3.1 document is rewritten to the 3.0 form the bundled parser reads before it is parsed, and nothing in that rewrite is silent: `SP1002` says the document was read that way, and `SP1003` names each construct and what it became. A 3.0 document is left untouched, byte for byte. `x-sharpportico-json-value: true` on a schema asks for `google.protobuf.Value` where the mapping cannot infer the JSON type.

### 4.1 Nullable fields and proto3 presence

`nullable: true` on a singular scalar — and, in 3.1, `"null"` among a type array's members — becomes the proto3 `optional` label. The message then gains `Has{X}` and `Clear{X}()`, and "never set" and "set to the default" stop being the same answer: an absent field writes no bytes, a field set to `0` writes its tag and its value, `Equals` and `GetHashCode` include presence, and `Clone`/`MergeFrom` copy only what was set. The gateway asks `Has{X}` rather than comparing against a default, so an explicit `0` is forwarded and a JSON `null` reads back as absent.

Nullable **arrays** and nullable **elements** cannot be expressed — a repeated field has neither an "unset" state nor per-element presence — so they map as `repeated` and the loss is reported as `SP2000`. A nullable property whose `Has…`/`Clear…` member the schema already declares is refused with `SP2008`.

The full behaviour, including the wire format and how to upgrade, is in [presence](presence.md).

### 4.2 Diagnostics

Every diagnostic carries an `SP` id: `1xxx` while reading, `2xxx` while mapping, `3xxx` while emitting. An **error** refuses the contract and emits nothing for it; a **warning** means it mapped and something did not survive. `EmitDiagnosticsForUnmappableConstructs` (default `true`) controls the loss warnings only.

The ids, their exact messages and the fix for each are in [diagnostics](diagnostics.md).

---

## 5. CLI

```bash
# What the mapping makes of the spec: service, namespace, package, RPC surface, message/enum counts, diagnostics
dotnet run --project src/SharpPortico.Cli -- generate openapi/petstore.yaml

# The same result as one document, for a CI job that must not parse text
dotnet run --project src/SharpPortico.Cli -- generate openapi/petstore.yaml --format json

# And the descriptor the generator would embed, as a file
dotnet run --project src/SharpPortico.Cli -- generate openapi/petstore.yaml --out out/
```

| Option | Effect |
| --- | --- |
| `--out DIR\|FILE` | Write the descriptor — a directory gets `<hint>.proto`, where the hint is the `--service-name` value or, without it, the specification's file stem |
| `--service-name NAME` | Base name of the generated service (`Service` is appended when absent; defaults to the spec's file name) |
| `--namespace NS` | Namespace of the generated C#, as the declaration's third argument (defaults to the service name) |
| `--format text\|json` | `text` (default) prints the summary; `json` prints one machine-readable document on stdout |

The descriptor comes from `ProtoEmitter`, the emitter the generator itself calls, and is LF-normalized exactly as the generated `{Service}Proto.Text` const holds it, so the file and a build of the same spec cannot disagree. The diagnostics are the generator's own, with the ids and messages the compiler reports. That makes the CLI a check as well as a preview: CI runs it over every sample spec and compiles each descriptor with `protoc` (`.github/scripts/check-protos.sh`), which is the only check for what the C# compiler never reads — a name `protoc` rejects, or an import left out of the descriptor.

The machine-readable format is a compatibility surface of its own: one JSON object on stdout, UTF-8 without a byte-order mark, two-space indentation, `\n` line endings and exactly one trailing newline, with `formatVersion` 1. Standard output holds that document and nothing else — diagnostics travel inside it with their id, severity and message — and a refused contract still produces one, with `severity: "error"` on the refusal and exit code 1, so a gate decides from the document alone. The same spec and options produce the same bytes on every run and every operating system; `tests/SharpPortico.Tests/openapi/petstore.report.json` pins the report and a Linux CI step regenerates and diffs it.

The document has seven members; `service` and `descriptor` appear only when there is one to report:

| Member | Meaning |
| --- | --- |
| `formatVersion` | The shape of the document. Bumped only when a reader would misread it; `1` today. |
| `spec` | The path exactly as it was typed — resolved by nobody, so CI and a developer see their own spelling. |
| `service` | `name`, `namespace` and `package` as a build would derive them. **Omitted when the contract was refused**, because no model means no identity to report, and inventing one from the command line would be a second copy of the defaults. |
| `services` | Each mapped service with its `rpcs` (`name`, `httpMethod`, `path`, `kind`); empty when nothing was mapped. |
| `counts` | `messages` and `enums` the descriptor declares — present as `0`/`0` on a refusal rather than omitted, so a reader never distinguishes "none" from "absent". |
| `diagnostics` | Every diagnostic the generator reported: `id`, `severity` (`error` / `warning` / `info`), `message`, and `line` when a source tree is known. Today the generator supplies none, so the member is absent — an absent line, never line 0. |
| `descriptor` | The `path` `--out` wrote, present only after it was written successfully, so a document never names a file that is not there. |

```bash
sharpportico generate openapi/petstore.yaml --format json
```

```json
{
  "formatVersion": 1,
  "spec": "openapi/petstore.yaml",
  "service": { "name": "PetstoreService", "namespace": "PetstoreService", "package": "petstoreservice" },
  "services": [
    { "name": "PetstoreService", "rpcs": [ { "name": "ListPets", "httpMethod": "GET", "path": "/pets", "kind": "Unary" } ] }
  ],
  "counts": { "messages": 7, "enums": 1 },
  "diagnostics": []
}
```

(One operation shown; the real document indents every member over its own lines and `services[0].rpcs` holds all
three. The default encoder writes a single quote as `\u0027`, which is why a diagnostic message reads that way — the
document is safe to paste into HTML, and a JSON reader sees the quote.)

A refused contract is the case the format exists for — the process exits `1`, `service` is absent, and the reason is
in the document rather than in a paragraph of text:

```json
{
  "formatVersion": 1,
  "spec": "openapi/search.yaml",
  "services": [],
  "counts": { "messages": 0, "enums": 0 },
  "diagnostics": [
    {
      "id": "SP2005",
      "severity": "error",
      "message": "SharpPortico cannot map 'openapi/search.yaml': the message name 'SearchRequest' is produced twice ..."
    }
  ]
}
```

A gate reads the exit code first and the document second, so a pipeline names the defect instead of only reporting
that a step failed:

```yaml
- name: The contract still maps
  run: sharpportico generate openapi/petstore.yaml --format json > report.json

- name: Nothing in it is an error
  run: |
    jq -e '[.diagnostics[] | select(.severity == "error")] | length == 0' report.json
    jq -e '.service.name == "PetstoreService"' report.json
```

The CLI targets `net11.0` only, so no `--framework` is needed; `dotnet tool install -g SharpPortico.Cli --version 2.1.1` gives you `sharpportico generate` without it. `2.1.1` is a stable release, so a bare install resolves this same build — the version is still pinned in this guide so that the guide and the package it explains cannot drift apart.

---

## 6. Samples

- **GrpcServerExample** — plain unary gRPC server + client (petstore).
- **MinimalApiExample** — ASP.NET Minimal API over the generated client.
- **LegacyProxyExample** — mock legacy REST (X-Api-Key check + call counter), generated proxy, cache hit + bypass demo:

```
gRPC server listening on 50053
GetPet(1)          -> Rex   (REST calls: 2)
GetPet(1) cached   -> Rex   (REST calls: 2)   <- cache hit
GetPet(1) bypass   -> Rex   (REST calls: 3)   <- forced fresh
ListPets           -> 2 pets (REST calls: 4)
CreatePet          -> id=3 Luna (REST calls: 4)
TOTAL REST calls: 4 (expected 4)
```

- **NativeAotExample** — the OpenAPI **3.1** sample, and the AOT proof: a 3.1 contract that uses the constructs the 3.0 reader cannot read (`type` arrays, `const`, `prefixItems`, `contentEncoding: base64`, a numeric `exclusiveMinimum`, `$defs`, `webhooks`, `jsonSchemaDialect`), published as a **native image** and driven end to end in one process — the generated `Grpc.Core` server and the generated client:

```bash
dotnet publish samples/NativeAotExample -c Release -f net11.0 -r win-x64
```

```
FleetService (NativeAOT)
dynamic code:      compiled=False supported=False
server:            listening on <port assigned by the OS>
RegisterVehicle    -> id=1 callsign=Atlas kind=Truck year=2026 window=day-shift
GetVehicle(1)      -> callsign=Atlas labels=2 bounds=2 telemetry=StringValue
ListVehicles       -> 1 vehicle(s)
OnVehicleRetired   -> callsign=Atlas response=True
Round-trip OK      -> callsign=Atlas kind=Truck manifest=fleet region=eu-west
SMOKE TEST PASSED
```

The `dynamic code` line is what the runtime reports, and `PublishAot` clears that feature switch whether or not a publish ran, so it proves nothing by itself. The proof is the publish: CI's `native-aot` job fails when a managed `NativeAotExample.dll` sits beside the native executable — the shape a publish that quietly fell back to IL leaves behind — then runs the executable and fails unless it exits `0` with `SMOKE TEST PASSED`.

---

## 7. Configuration knobs (attribute)

`EmitProtoFile`, `EmitClient`, `EmitServer`, `EmitDependencyInjection`, `RespectStreamingHints`, `DetectPagination`, `GenerateAuthMetadataHelpers`, `GenerateAuthInterceptors`, `EnableProxyGeneration`, `ProxyBaseUrl`, `ProxyApiKeyHeaderName`, `ProxyCacheTtlSeconds`, `ProxyBypassCacheMetadataKey`, `ProxyClientKeyHeaderName`, `ProxyClientKeyMode`, `ProxyAuditEnabled`.

---

## License

MIT — see `LICENSE`.
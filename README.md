# SharpPortico

**Incremental Source Generator: OpenAPI 3.0/3.1 → gRPC + Protobuf · .NET 11, C# 15**

[![Sponsor](https://img.shields.io/badge/Sponsor-%E2%9D%A4-ff69b4)](https://github.com/sponsors/MPCoreDeveloper)
[![NuGet](https://img.shields.io/nuget/v/SharpPortico.SourceGenerator)](https://www.nuget.org/packages/SharpPortico.SourceGenerator)
[![Changelog](https://img.shields.io/badge/changelog-CHANGELOG.md-blue)](/CHANGELOG.md)

SharpPortico is a compile-time source generator that converts OpenAPI specifications (YAML or JSON) into production-quality gRPC services, protobuf messages, and modern C# client/server code — a **.NET 11 / C# 15** toolchain, zero reflection, NativeAOT-safe, fully AOT compatible. An optional **proxy mode** turns it into a gRPC↔REST gateway for legacy REST APIs.

Runs on **.NET 11**, and this repository's own code is written in **C# 15**. The language version is a number in
`Directory.Build.props` (`SharpPorticoLangVersion`, `SharpPorticoGeneratorLangVersion`) rather than `preview`, so an
SDK update cannot quietly change what compiles.

Three rings, three answers — [§7 of the reference](docs/reference.md#7-compatibility-and-verification) lists where
each claim is checked:

| Ring | Target | Language |
| --- | --- | --- |
| CLI and runtime (`SharpPortico.Cli`, `SharpPortico.Runtime`) | `net11.0` | C# 15 |
| The generator (`SharpPortico.SourceGenerator`, `SharpPortico.Abstractions`) | `netstandard2.0` — what Roslyn loads an analyzer on, so it works in a consumer's compiler whatever that consumer targets | its own named version, C# 15; no `net11.0` APIs |
| The code you get | your project | **C# 15-ready, C# 14-compatible** — the language version a consumer reads it at is the consumer's to pin, and the suite compiles the emission at C# 14 *and* C# 15 |

YAML is read by this repository (`Mapping/YamlJson.cs`, on SharpYaml 3's parser events) instead of by a reader built
against SharpYaml 2.x's serializer surface, and the runtime is built with `IsAotCompatible`, so a reflection path
reports in the pull request that adds it. What that survey took and what it turned down, with the reason beside each,
is in [docs/research/csharp15-dotnet11.md](docs/research/csharp15-dotnet11.md).

![SharpPortico](docs/assets/SharpPortico.jpg)

## Highlights

- 🚀 **`IIncrementalGenerator`** — fast incremental pipeline, safe on 10k-line specs
- 📦 **C# 15 toolchain, C# 14-compatible output** — primary constructors, collection expressions, required members, file-scoped namespaces and the `field` keyword; the suite compiles the emission at C# 14 *and* C# 15, so both ends of a consumer's range are proven rather than assumed
- 🧱 **NativeAOT / reflection-free** — hand-written `IMessage<T>` implementations, no `Activator`; `samples/NativeAotExample` is a 3.1 contract published as a native image and run in CI, so the claim is a binary that runs rather than a flag
- 🌐 **Both server and client, and both hosts** — the generated `ServiceBase` is served by `Grpc.Core` or by ASP.NET Core's `MapGrpcService`, alongside a modern typed client (`GrpcChannel`)
- 🔁 **Proxy mode** — generated `{Service}Proxy : ServiceBase` forwards gRPC → legacy REST (X-Api-Key outbound, response cache with per-call bypass, ULID client keys, audit logging)
- 🔐 **Auth mapped** — Bearer / API-Key / OAuth2 metadata helpers and interceptors
- 🧠 **Smart mapping** — `$ref`, `allOf`, `oneOf`/`anyOf`, arrays → `repeated`, enums, pagination detection, streaming hints (`x-grpc-streaming`), octet-stream → `bytes`
- 🎯 **Presence, not defaults** — a nullable scalar becomes a proto3 `optional` field with `Has…`/`Clear…`, so "never set" and "set to `0`" stay different answers on the wire, in `Equals`, and in the gateway ([presence](docs/presence.md))
- 🧾 **A CLI that answers a gate** — `sharpportico generate spec.yaml --format json` prints one deterministic document (service identity, RPC surface, counts, every diagnostic) and still exits `1` on a refusal, so a pipeline branches on the exit code instead of parsing text
- 🛠️ **Two declaration styles** — `<AdditionalFiles>` and/or `[OpenApiToGrpc]` assembly attributes

## Architecture

```mermaid
flowchart LR
    A[openapi.yaml / .json] -->|AdditionalFiles| G[SharpPorticoGenerator<br/>IIncrementalGenerator]
    A -->|OpenApiToGrpc attribute| G
    G -->|Mapping/YamlJson.cs| Y[SharpYaml 3 parser events<br/>to a JSON tree]
    Y -->|3.1 rewrite on that tree| P[Microsoft.OpenApi reader<br/>+ SchemaMapper]
    P -->|GrpcModel IR| E[Emitters]
    E --> C[Generated C# .g.cs<br/>messages + service + client + DI]
    E --> PR[Generated .proto.cs<br/>proto descriptor]
    E --> PX["Generated {Service}Proxy<br/>gRPC to REST gateway"]
    C --> R[Google.Protobuf]
    C --> S[Grpc.Core / Grpc.Net.Client]
    PX --> H[HttpRestClient + IProxyCache + IKeyProvider]
```

## Mapping rules

| OpenAPI Concept | gRPC / Protobuf Mapping |
| --- | --- |
| paths + HTTP verb | Unary RPC by default; `x-grpc-streaming` or large POST payloads → streaming |
| path / query / header params | Combined into a single `*Request` message |
| request body | Nested message; `application/octet-stream` → `bytes` |
| response | `*Response` message + google.rpc.Status-shaped error wrapper |
| components/schemas | `message` definitions; `$ref`, `allOf`, `oneOf`/`anyOf` resolved |
| OpenAPI **3.1** — `type` arrays, `const`, `prefixItems`, `contentEncoding`, numeric exclusive bounds, `$defs`, `webhooks` | read through a 3.0 rewrite; each construct is mapped, and what it lost is reported (`SP1002`/`SP1003`) rather than passed over |
| arrays | `repeated` fields |
| `nullable: true` (or a 3.1 `["string", "null"]` type array) | `optional` on a singular scalar: proto3 presence, so a value set to the default and a value never sent stay different answers |
| enums | protobuf enums |
| authentication | metadata helpers + interceptors for Bearer / API-Key / OAuth2 |
| pagination | `page/limit/cursor/next_page_token` detected → token-based or server-streaming |

## Quick start

### 1. Declare the spec

**`OpenApiToGrpc` attribute** (assembly level):

```csharp
using SharpPortico;

[assembly: OpenApiToGrpc("openapi/users.yaml", "UserService", "MyApp.Generated")]
```

**or MSBuild `<AdditionalFiles>`:**

```xml
<ItemGroup>
  <AdditionalFiles Include="openapi/**/*.yaml" />
</ItemGroup>
```

### 2. Reference the generator

```xml
<ProjectReference Include="../../src/SharpPortico.SourceGenerator/SharpPortico.SourceGenerator.csproj"
                  ReferenceOutputAssembly="false"
                  OutputItemType="Analyzer" />
```

### 3. Use the generated code

```csharp
using var channel = GrpcChannel.ForAddress("http://localhost:50051");
var client = UserServiceClient.Create(channel);

var user = await client.GetUserAsync(42);
```

## Hosting the generated service

One service base, two hosts.

**ASP.NET Core (grpc-dotnet).** The base carries `[BindServiceMethod(typeof(PetService), "BindService")]` and the
contract carries the `BindService(ServiceBinderBase, PetServiceBase)` overload that grpc-dotnet's binder looks
for, so `MapGrpcService` finds the service:

```csharp
builder.Services.AddGrpc();
builder.Services.AddSingleton<PetServiceImpl>();

var app = builder.Build();
app.MapGrpcService<PetServiceImpl>();
```

**Grpc.Core.** Unchanged: `PetService.BindService(new PetServiceImpl())` returns the `ServerServiceDefinition`
that `Server` takes.

An implementation overrides `ListPetsAsync(request, context)` either way. grpc-dotnet binds a handler by the
RPC's own name, so the base also declares `ListPets(request, context)`, which forwards to `ListPetsAsync`.

> **NativeAOT:** the messages, the contract and the client are reflection-free, but grpc-dotnet's *server* binds
> by reflection — it looks up the binder method and each handler at startup — so an ASP.NET Core gRPC server is
> not an AOT target. That is a property of grpc-dotnet rather than of the generated code.
>
> The `Grpc.Core` host above is the AOT-safe server, which is what `samples/NativeAotExample` publishes: a native
> executable that serves the generated contract and drives the generated client from the same process.

## Proxy mode (gRPC clients → legacy REST)

Point local .NET apps at SharpPortico over gRPC while it forwards to a legacy REST service (X-Api-Key, corporate network). Host the generated `{Service}Proxy : ServiceBase`:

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
var options = new ProxyOptions { BaseUrl = "https://corporate.example", ApiKeyHeaderName = "X-Api-Key" };
server.Services.Add(UserService.BindService(
    new UserServiceProxy(options, new HttpRestClient(httpClient, options.BaseUrl),
        cache: new MemoryProxyCache(memoryCache), keys: keyProvider)));
```

- **Cache**: GET responses are cached (TTL). Clients bypass per call via `x-portico-bypass-cache` metadata.
- **Client keys** (`ProxyClientKeyMode`): `None` · `Forward` (client key → X-Api-Key 1:1) · `Own` (validate ULID-shaped key `x-portico-key`, use configured outbound key).
- **Keys never hardcoded**: `IKeyProvider` (config / Key Vault / delegate).
- **Audit**: `ProxyAuditEnabled = true` (or inject `IProxyAuditLogger`) logs client, RPC, cache-hit, HTTP status.

Live end-to-end demo: `samples/LegacyProxyExample`. OpenAPI 3.1 + NativeAOT demo: `samples/NativeAotExample`.

## Documentation

| Document | Answers |
| --- | --- |
| [`docs/README.md`](docs/README.md) | the index: which page answers which question, and how each claim is proved |
| [`docs/HANDLEIDING.md`](docs/HANDLEIDING.md) · [PDF](docs/SharpPortico-Handleiding-2.1.1.pdf) | de Nederlandse handleiding: installeren, snelstart, mapping, server, client, proxy, CLI, diagnostiek en recepten — met per voorbeeld het bestand in deze repository |
| [`docs/GUIDE.md`](docs/GUIDE.md) · [PDF](docs/SharpPortico-Guide-2.1.1.pdf) | the English guide with the same route: installing, quick start, mapping, server, client, proxy, CLI, diagnostics and recipes — including the file each example comes from |
| [`docs/SharpPortico.md`](docs/SharpPortico.md) | the developer guide — packages, declaration, proxy mode, mapping rules, samples |
| [`docs/reference.md`](docs/reference.md) | every option and default, the generated surface member by member, the runtime contracts, the CLI, compatibility |
| [`docs/proxy-gateway.md`](docs/proxy-gateway.md) | putting gRPC in front of a legacy REST API without touching it: the scenario, the setup, what you can do without changing the service, and the exact limits |
| [`docs/alternatives.md`](docs/alternatives.md) · [Nederlands](docs/alternatives.nl.md) | how SharpPortico compares to the alternatives — openapi2proto, gnostic-grpc, grpc-gateway and transcoding, code-first gRPC, OpenAPI→C# codegen — and where it is unique |
| [`docs/presence.md`](docs/presence.md) | nullable fields → proto3 `optional`: members, wire format, gateway behaviour, upgrading |
| [`docs/diagnostics.md`](docs/diagnostics.md) | every `SP…` id, its severity, what to fix, and how to gate a build on it |
| [`docs/research/csharp15-dotnet11.md`](docs/research/csharp15-dotnet11.md) | what C# 15 and .NET 11 offer this product, what was taken, and what was turned down with the reason beside it |
| `src/*/README.md` | the NuGet package readmes, shipped inside the packages |

## Repo layout

```
SharpPortico/
├── src/
│   ├── SharpPortico.SourceGenerator/   // Incremental generator
│   ├── SharpPortico.Abstractions/      // [OpenApiToGrpc] attribute + options
│   ├── SharpPortico.Runtime/           // AOT-safe runtime helpers (proxy pipeline; packed)
│   └── SharpPortico.Cli/               // dotnet sharpportico generate (tool)
├── samples/
│   ├── GrpcServerExample/              // full gRPC server + client (petstore)
│   ├── MinimalApiExample/              // ASP.NET Minimal API over the gRPC client
│   ├── LegacyProxyExample/             // gRPC→REST proxy: cache hit + bypass demo
│   └── NativeAotExample/               // OpenAPI 3.1 contract published as a native image (PublishAot)
├── tests/
│   └── SharpPortico.Tests/             // xunit snapshot + mapping + perf tests
├── docs/
└── .github/scripts/check-protos.sh     // compiles every sample's emitted descriptor with protoc
```

## CLI

```bash
dotnet tool install -g SharpPortico.Cli --version 2.1.1

# What the mapping makes of the spec: service, namespace, package, RPC surface, counts, diagnostics
sharpportico generate openapi/petstore.yaml

# The same answer as one document, for a CI job that must not parse text
sharpportico generate openapi/petstore.yaml --format json

# And the descriptor a build of it would ship
sharpportico generate openapi/petstore.yaml --out out/
```

The descriptor comes from the emitter the generator itself calls and is LF-normalized exactly as the generated
`{Service}Proto.Text` const holds it, so the file and a build of the same spec cannot disagree — which is what makes it
worth handing to `protoc`, to a client generator or to a reviewer. The C# compiler never reads that descriptor, so CI
compiles every sample's with `protoc` (`.github/scripts/check-protos.sh`): a name `protoc` rejects, or an import left
out of the file, is otherwise a build that stays green.

`--format json` puts one document on stdout and nothing else — `formatVersion`, the spec path as given, the service
identity, the RPC surface, the counts and every diagnostic with its id, severity and message. A refused contract still
produces the document and still exits `1`, so the exit code is the first gate and the document is the second:

```bash
sharpportico generate openapi/petstore.yaml --format json > report.json
jq -e '[.diagnostics[] | select(.severity == "error")] | length == 0' report.json
```

The bytes are deterministic — UTF-8 without a byte-order mark, `\n` line endings, one trailing newline — and identical
between runs and between operating systems, which is what makes the format worth diffing.
`tests/SharpPortico.Tests/openapi/petstore.report.json` pins it and a Linux CI step regenerates and diffs it. The
[developer guide](docs/SharpPortico.md#5-cli) lists every member and shows a refusal.


## JavaPortico

Looking for the Java equivalent? **[JavaPortico](https://github.com/MPCoreDeveloper/JavaPortico)** is the Java sibling of SharpPortico — the same OpenAPI → gRPC + protobuf generator and gRPC↔REST proxy pipeline for the Java/Maven ecosystem (JDK 25 LTS), with a matching mapping model, proxy runtime and configuration knobs.

## Changelog

See [CHANGELOG.md](CHANGELOG.md) for the full release history.

## License

MIT — see [LICENSE](LICENSE). Copyright (c) 2026 MPCoreDeveloper.
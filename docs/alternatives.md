# SharpPortico and the alternatives — where it is unique

*Nederlands: [alternatives.nl.md](alternatives.nl.md)*

> A snapshot of the OpenAPI ↔ gRPC tooling landscape, researched in **2026**. Every claim that names another
> project links to it, so the comparison can be re-checked rather than taken on faith. Download counts and
> statuses below are a point-in-time observation; follow the links for the live numbers.

Short answer: **there are tools that overlap with pieces of SharpPortico, but none that combine what it
combines.** The alternatives either stop at generating a `.proto` file, target REST clients instead of gRPC,
go the reverse direction (`.proto` → REST), or treat C# code — not your OpenAPI document — as the source of
truth.

## What makes SharpPortico SharpPortico

Six properties, each checked against the tooling in the tables below:

1. **The OpenAPI document is the input** — 3.0/3.1, YAML or JSON. The specification you already maintain stays
   the single source of truth.
2. **Compile-time, not a build step** — a Roslyn `IIncrementalGenerator`; the generated code appears in the
   compilation, so there is no `protoc`, no plugin and no step that must run before the compiler.
3. **The full gRPC surface is emitted** — not just a `.proto`: protobuf messages, the service and server base,
   a typed client, auth helpers, dependency injection, and the descriptor.
4. **Zero reflection, NativeAOT-safe** — messages are hand-written `IMessage<T>`; a native image ships in CI.
5. **A gRPC → REST gateway (proxy mode)** — gRPC in front of a legacy REST API, with keys, cache and audit,
   generated from the same OpenAPI document.
6. **A deterministic CLI and diagnostics** — `sharpportico generate` prints one machine-readable document.

## Cross-language: OpenAPI → gRPC / protobuf

| Tool | Input → output | Where it stops |
| --- | --- | --- |
| [openapi2proto](https://github.com/nytimes/openapi2proto) (Go) | OpenAPI/Swagger → `.proto` (+ optional `google.api.http` annotations for grpc-gateway) | Emits a **raw `.proto` only** — no runnable server or client, no AOT; `null` and array edges collapse into wrapper types. |
| [gnostic-grpc](https://github.com/google/gnostic-grpc) (Google) | OpenAPI 3.0 → `.proto` (for gRPC-JSON transcoding) | **Archived read-only on 20 Feb 2026**; prerelease-quality; maps only `paths` and `components`. |
| [OpenAPI Generator `protobuf-schema`](https://openapi-generator.tech/docs/generators/protobuf-schema/) | OpenAPI/OAS3 → gRPC + protobuf schema files | **Beta, schema-only.** No `oneOf`/`anyOf`/`allOf`, no security mapping, no runtime, no NativeAOT, no gateway. |
| **SharpPortico** | **OpenAPI 3.0/3.1 → runnable gRPC + protobuf (compile-time C#)** | — the full AOT-safe surface, plus a proxy gateway. |

## Gateways / transcoding (the proxy neighbourhood)

| Tool | Direction & input | vs. SharpPortico |
| --- | --- | --- |
| [grpc-gateway](https://github.com/grpc-ecosystem/grpc-gateway) | `.proto` + `google.api.http` → REST served over gRPC | Opposite direction; the source of truth is a `.proto`, not OpenAPI. |
| [Envoy gRPC-JSON transcoder](https://www.envoyproxy.io/docs/envoy/latest/configuration/http/http_filters/grpc_json_transcoder_filter) | `.proto` annotations → JSON ↔ gRPC (runtime proxy) | `.proto`-driven runtime translation; not OpenAPI, no code generation. |
| [ASP.NET Core gRPC JSON transcoding](https://learn.microsoft.com/en-us/aspnet/core/grpc/json-transcoding) | `.proto` + annotations → REST + JSON beside gRPC | Adds REST **on top of** a `.proto`-defined gRPC service. |
| **SharpPortico proxy mode** | **OpenAPI → gRPC; the proxy forwards gRPC → legacy REST** | gRPC in front, REST behind, your OpenAPI as the contract. |

## .NET / C#: same compiler-idea, different target (REST)

| Tool | Input → output | vs. SharpPortico |
| --- | --- | --- |
| [OpenApiWeaver](https://github.com/shibayan/openapi-weaver) (shibayan) | OpenAPI 3.x → typed C# REST (HttpClient) clients at compile time | REST clients, not gRPC/protobuf; no server, no AOT messages, no gateway. |
| [geren](https://github.com/Makajda/geren) | OpenAPI `.json` → typed HttpClient clients (Roslyn generator) | REST clients; small/early project. |
| [NSwag](https://github.com/RicoSuter/NSwag) · [Kiota](https://learn.microsoft.com/openapi/kiota/) · [Refit](https://github.com/reactiveui/refit) | OpenAPI → C# REST clients | REST only; generated at build/design time or interface-based. |

## .NET / C#: "code-first" gRPC (the other direction)

| Tool | Source of truth | vs. SharpPortico |
| --- | --- | --- |
| [protobuf-net.Grpc](https://github.com/protobuf-net/protobuf-net.Grpc) (Marc Gravell) | C# DTOs + interfaces + attributes → `.proto` + gRPC | Code-first: your C# is the contract. |
| [ServiceModel.Grpc](https://github.com/max-ieremenko/ServiceModel.Grpc) | C# service contracts → gRPC (+ optional OpenAPI via NSwag) | Code-first; can *produce* OpenAPI, not consume it. |
| [GRpcProtocolGenerator](https://github.com/ad313/GRpcProtocolGenerator) | C# interface → `.proto` + gRPC impls (+ REST controllers) | Code-first; niche project (Chinese-language docs). |

## .NET / C#: the direct "OpenAPI → gRPC" label

| Tool | Reality |
| --- | --- |
| [O24OpenAPI.Grpc.Generator](https://www.nuget.org/packages/O24OpenAPI.Grpc.Generator) (NuGet) | Positions itself as an OpenAPI → gRPC generator, but as of mid-2026 it has ~2,000 total downloads and is unused by any popular repository, with no documented feature set or parity with SharpPortico. |
| **SharpPortico** | `SharpPortico.SourceGenerator` — the maintained, documented, CI-proven option. |

## Where SharpPortico is unique — in one breath

Every alternative realises one or two of SharpPortico's properties. None realises all of them:

- the **OpenAPI document** (not a `.proto`, not C#) as the single source of truth,
- the **entire gRPC surface emitted in the compiler**, with no external toolchain,
- **zero reflection / NativeAOT-safe** by construction,
- a **gRPC → REST gateway** generated from that same document,
- a **deterministic CLI** that answers a CI gate,
- and a **Java sibling (JavaPortico)** carrying the same model.

That is the "unique in its kind" claim — and the gap SharpPortico fills.

## Honest limits (what SharpPortico deliberately does *not* do)

A comparison that listed only wins would be marketing, not documentation:

- It does **not** read a `.proto` or generate OpenAPI — the OpenAPI document is the source, never the output.
- It does **not** generate REST clients (OpenApiWeaver / NSwag / Kiota territory).
- It is **not** a code-first gRPC framework (protobuf-net.Grpc / ServiceModel.Grpc territory).
- It is **not** an API gateway/manager, a service mesh or an API-management product.
- It does **not** serve HTTP itself; hosting is `Grpc.Core` or ASP.NET Core.

## Sources

- openapi2proto — https://github.com/nytimes/openapi2proto
- gnostic-grpc (archived) — https://github.com/google/gnostic-grpc
- OpenAPI Generator `protobuf-schema` — https://openapi-generator.tech/docs/generators/protobuf-schema/
- grpc-gateway — https://github.com/grpc-ecosystem/grpc-gateway
- Envoy gRPC-JSON transcoder — https://www.envoyproxy.io/docs/envoy/latest/configuration/http/http_filters/grpc_json_transcoder_filter
- ASP.NET Core gRPC JSON transcoding — https://learn.microsoft.com/en-us/aspnet/core/grpc/json-transcoding
- OpenApiWeaver — https://github.com/shibayan/openapi-weaver
- geren — https://github.com/Makajda/geren
- NSwag — https://github.com/RicoSuter/NSwag
- Kiota — https://learn.microsoft.com/openapi/kiota/
- Refit — https://github.com/reactiveui/refit
- protobuf-net.Grpc — https://github.com/protobuf-net/protobuf-net.Grpc
- ServiceModel.Grpc — https://github.com/max-ieremenko/ServiceModel.Grpc
- GRpcProtocolGenerator — https://github.com/ad313/GRpcProtocolGenerator
- O24OpenAPI.Grpc.Generator — https://www.nuget.org/packages/O24OpenAPI.Grpc.Generator
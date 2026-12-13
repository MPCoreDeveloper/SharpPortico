# SharpPortico en de alternatieven — waar het uniek in is

*Engels / English: [alternatives.md](alternatives.md)*

> Een momentopname van het OpenAPI ↔ gRPC-toolinglandschap, onderzocht in **2026**. Elke bewering die een ander
> project noemt, linkt ernaar — zodat de vergelijking nageleefd kan worden in plaats van aangenomen. Downloadaantallen
> en status hieronder zijn een momentopname; volg de links voor de actuele cijfers.

Kort antwoord: **er bestaan tools die overlappen met onderdelen van SharpPortico, maar geen die combineert wat
SharpPortico combineert.** De alternatieven stoppen óf bij het genereren van een `.proto`-bestand, richten zich op
REST-clients in plaats van gRPC, gaan de omgekeerde richting op (`.proto` → REST), óf beschouwen C#-code — niet jouw
OpenAPI-document — als de bron van waarheid.

## Wat SharpPortico SharpPortico maakt

Zes eigenschappen, elk afgezet tegen de tools in de tabellen hieronder:

1. **Het OpenAPI-document is de invoer** — 3.0/3.1, YAML of JSON. De specificatie die je al onderhoudt blijft de enige
   bron van waarheid.
2. **Compile-time, geen buildstap** — een Roslyn `IIncrementalGenerator`; de gegenereerde code verschijnt in de
   compilatie, dus géén `protoc`, géén plugin en géén stap die vóór de compiler moet draaien.
3. **De volledige gRPC-surface wordt uitgezonden** — niet alleen een `.proto`: protobuf-berichten, de service en
   server-base, een typed client, auth-helpers, dependency injection en de descriptor.
4. **Zero reflection, NativeAOT-safe** — berichten zijn handgeschreven `IMessage<T>`; een native image draait in CI.
5. **Een gRPC → REST-gateway (proxy mode)** — gRPC vóór een legacy REST-API, met keys, cache en audit, gegenereerd
   uit hetzelfde OpenAPI-document.
6. **Een deterministische CLI en diagnostiek** — `sharpportico generate` print één machinaal leesbaar document.

## Cross-language: OpenAPI → gRPC / protobuf

| Tool | Invoer → uitvoer | Waar het stopt |
| --- | --- | --- |
| [openapi2proto](https://github.com/nytimes/openapi2proto) (Go) | OpenAPI/Swagger → `.proto` (+ optionele `google.api.http`-annotaties voor grpc-gateway) | Levert **alleen een ruw `.proto`** — geen draaibare server of client, geen AOT; `null`- en array-randgevallen klappen ineen tot wrapper-typen. |
| [gnostic-grpc](https://github.com/google/gnostic-grpc) (Google) | OpenAPI 3.0 → `.proto` (voor gRPC-JSON transcoding) | **Gearchiveerd (read-only) op 20 feb 2026**; prereleasekwaliteit; mapt alleen `paths` en `components`. |
| [OpenAPI Generator `protobuf-schema`](https://openapi-generator.tech/docs/generators/protobuf-schema/) | OpenAPI/OAS3 → gRPC- en protobuf-schemabestanden | **Beta, alleen schema.** Geen `oneOf`/`anyOf`/`allOf`, geen security-mapping, geen runtime, geen NativeAOT, geen gateway. |
| **SharpPortico** | **OpenAPI 3.0/3.1 → draaibare gRPC + protobuf (compile-time C#)** | — het volledige AOT-safe oppervlak, plus een proxy-gateway. |

## Gateways / transcoding (de proxy-buurt)

| Tool | Richting & invoer | vs. SharpPortico |
| --- | --- | --- |
| [grpc-gateway](https://github.com/grpc-ecosystem/grpc-gateway) | `.proto` + `google.api.http` → REST over gRPC | Omgekeerde richting; de bron van waarheid is een `.proto`, niet OpenAPI. |
| [Envoy gRPC-JSON transcoder](https://www.envoyproxy.io/docs/envoy/latest/configuration/http/http_filters/grpc_json_transcoder_filter) | `.proto`-annotaties → JSON ↔ gRPC (runtime-proxy) | `.proto`-gestuurde runtime-vertaling; geen OpenAPI, geen codegeneratie. |
| [ASP.NET Core gRPC JSON transcoding](https://learn.microsoft.com/en-us/aspnet/core/grpc/json-transcoding) | `.proto` + annotaties → REST + JSON naast gRPC | Voegt REST toe **bovenop** een `.proto`-gedefinieerde gRPC-service. |
| **SharpPortico proxy mode** | **OpenAPI → gRPC; de proxy stuurt gRPC → legacy REST** | gRPC vóór, REST achter, jouw OpenAPI als contract. |

## .NET / C#: zelfde compiler-idee, ander doel (REST)

| Tool | Invoer → uitvoer | vs. SharpPortico |
| --- | --- | --- |
| [OpenApiWeaver](https://github.com/shibayan/openapi-weaver) (shibayan) | OpenAPI 3.x → getype C# REST (HttpClient)-clients, compile-time | REST-clients, geen gRPC/protobuf; geen server, geen AOT-berichten, geen gateway. |
| [geren](https://github.com/Makajda/geren) | OpenAPI `.json` → typed HttpClient-clients (Roslyn-generator) | REST-clients; klein/vroeg project. |
| [NSwag](https://github.com/RicoSuter/NSwag) · [Kiota](https://learn.microsoft.com/openapi/kiota/) · [Refit](https://github.com/reactiveui/refit) | OpenAPI → C# REST-clients | Alleen REST; gegenereerd tijdens build/design of interface-gebaseerd. |

## .NET / C#: "code-first" gRPC (de andere richting)

| Tool | Bron van waarheid | vs. SharpPortico |
| --- | --- | --- |
| [protobuf-net.Grpc](https://github.com/protobuf-net/protobuf-net.Grpc) (Marc Gravell) | C# DTO's + interfaces + attributen → `.proto` + gRPC | Code-first: jouw C# is het contract. |
| [ServiceModel.Grpc](https://github.com/max-ieremenko/ServiceModel.Grpc) | C#-servicecontracten → gRPC (+ optioneel OpenAPI via NSwag) | Code-first; kan OpenAPI *produceren*, niet consumeren. |
| [GRpcProtocolGenerator](https://github.com/ad313/GRpcProtocolGenerator) | C#-interface → `.proto` + gRPC-implementaties (+ REST-controllers) | Code-first; nicheproject (Chinese documentatie). |

## .NET / C#: het directe "OpenAPI → gRPC"-label

| Tool | Realiteit |
| --- | --- |
| [O24OpenAPI.Grpc.Generator](https://www.nuget.org/packages/O24OpenAPI.Grpc.Generator) (NuGet) | Positioneert zich als OpenAPI → gRPC-generator, maar had medio 2026 ~2.000 downloads totaal en wordt door geen enkel populair repository gebruikt, zonder gedocumenteerde featureset of pariteit met SharpPortico. |
| **SharpPortico** | `SharpPortico.SourceGenerator` — de onderhouden, gedocumenteerde, door CI bewezen optie. |

## Waar SharpPortico uniek in is — in één adem

Elk alternatief realiseert één of twee eigenschappen van SharpPortico. Geen realiseert ze allemaal:

- het **OpenAPI-document** (niet een `.proto`, niet C#) als enige bron van waarheid,
- de **volledige gRPC-surface in de compiler**, zonder externe toolchain,
- **zero reflection / NativeAOT-safe** van nature,
- een **gRPC → REST-gateway** gegenereerd uit datzelfde document,
- een **deterministische CLI** die een CI-poort beantwoordt,
- en een **Java-zusje (JavaPortico)** met hetzelfde model.

Dat is de claim "uniek in zijn soort" — en het gat dat SharpPortico vult.

## Eerlijke grenzen (wat SharpPortico bewust níét doet)

Een vergelijking die alleen successen opsomt is marketing, geen documentatie:

- Het leest géén `.proto` en genereert géén OpenAPI — het OpenAPI-document is de bron, nooit de uitvoer.
- Het genereert géén REST-clients (terrein van OpenApiWeaver / NSwag / Kiota).
- Het is géén code-first gRPC-framework (terrein van protobuf-net.Grpc / ServiceModel.Grpc).
- Het is géén API-gateway/manager, service mesh of API-managementproduct.
- Het serveert zelf géén HTTP; hosting is `Grpc.Core` of ASP.NET Core.

## Bronnen

- openapi2proto — https://github.com/nytimes/openapi2proto
- gnostic-grpc (gearchiveerd) — https://github.com/google/gnostic-grpc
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
# SharpPortico documentation — 2.1.1

The documents below answer different questions. Everything here describes **2.1.1**, the version in
`Directory.Build.props` and on nuget.org.

| Document | Answers |
| --- | --- |
| [README](../README.md) | what SharpPortico is, in one page: the pitch, the architecture, the mapping table, the CLI |
| [Manual](SharpPortico-Manual-2.1.1.pdf) | the complete book: the mapping in depth, the generated surface, the gateway, the CLI, diagnostics, and a worked example; source in [`manual/src`](manual/src), built with `python docs/manual/build-manual.py` |
| [Handleiding (Nederlands)](HANDLEIDING.md) · [PDF](SharpPortico-Handleiding-2.1.1.pdf) | de praktische route in het Nederlands: installeren, snelstart, mapping, server, client, proxy, CLI, diagnostiek en recepten, met per voorbeeld het bestand in deze repository; gebouwd met `python docs/manual/build-manual.py --handleiding` |
| [Guide](GUIDE.md) · [PDF](SharpPortico-Guide-2.1.1.pdf) | the practical route in English: installing, quick start, mapping, server, client, proxy, CLI, diagnostics and recipes, with the file each example comes from; built with `python docs/manual/build-manual.py --guide` |
| [Developer guide](SharpPortico.md) | how to adopt it: packages, declaration, proxy mode, mapping rules, samples, configuration |
| [Proxy gateway](proxy-gateway.md) | putting gRPC in front of a legacy REST API without touching it: the topology, the setup, what you can do without changing the service, and the exact limits |
| [Alternatives](alternatives.md) · [Nederlands](alternatives.nl.md) | how SharpPortico compares to openapi2proto, gnostic-grpc, grpc-gateway and transcoding, code-first gRPC, and OpenAPI→C# codegen — and where it is unique |
| [Reference](reference.md) | what exists: every option and its default, the generated surface member by member, the runtime contracts, the CLI, and how each claim is verified |
| [Presence](presence.md) | what a `nullable: true` property becomes: proto3 `optional`, `Has…`/`Clear…`, round-trip semantics, gateway behaviour, upgrading from 1.4.0 |
| [Diagnostics](diagnostics.md) | what `SP…` means: every id, its severity, what to do about it, and how to gate a build on it |
| [Research: C# 15 and .NET 11](research/csharp15-dotnet11.md) | what the platform offers this product, what was taken, and what was rejected with the reason — the survey behind the language-version, AOT-analyzer and proxy changes |
| [Changelog](../CHANGELOG.md) | what changed, release by release |

## The three claims, and where they are proved

| Claim | Proof |
| --- | --- |
| **Reflection-free and NativeAOT-safe** | `samples/NativeAotExample` is published as a native image in CI, the job refuses a publish that left a managed assembly behind, and it runs to `SMOKE TEST PASSED`. `SharpPortico.Runtime` also builds with `<IsAotCompatible>true</IsAotCompatible>`, so the AOT and trim analyzers report a reflection or dynamic-code path in the pull request that introduces it — not after a sample publishes |
| **The descriptor is real protobuf** | CI compiles every sample's `.proto` with `protoc` (`.github/scripts/check-protos.sh`) |
| **The package works as installed** | CI consumes the packed `.nupkg` from a throwaway project and runs the packed tool on the framework it ships |

## Conventions in these documents

- **Code that appears here is output, not illustration**, wherever the text says so: the `.proto` blocks come from the
  generator, and the generated C# is the shape the emitter writes.
- **An option that does nothing is listed as doing nothing.** The reference has a table for properties that compile and
  are not read by this version, and the diagnostics page lists the ids that no code path raises.
- **Versions are checked, not remembered.** CI compares `SharpPorticoProductVersion` against every install line in these
  documents, so a guide cannot describe a package that is not the one being built.

## Samples

| Sample | Demonstrates |
| --- | --- |
| `samples/GrpcServerExample` | a generated server and client over `Grpc.Core`, end to end |
| `samples/MinimalApiExample` | the generated client behind ASP.NET Core minimal APIs |
| `samples/LegacyProxyExample` | proxy mode: cache hit, forced bypass, an outbound `X-Api-Key`, REST call counting |
| `samples/NativeAotExample` | the OpenAPI **3.1** contract — type arrays, `const`, tuples, `$defs`, webhooks — published as a native image |

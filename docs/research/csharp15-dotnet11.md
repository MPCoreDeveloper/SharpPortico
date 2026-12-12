# C# 15 and .NET 11 in SharpPortico

A survey of what the platform offers this product, what was adopted, and what was turned down — with the reason next
to each decision. Measured on **12 December 2026**, against **.NET 11 GA** and **C# 15**, both of which are the
defaults for a `net11.0` project; the sources are the "What's new in C# 15", "What's new in .NET 11" and "What's new
in .NET libraries for .NET 11" articles on Microsoft Learn.

This document is a record, not a promise: the items under [When to revisit](#when-to-revisit) are the ones a later
release may want, and each is written so the next reader does not have to repeat the survey to find out why it was
not taken.

## The three rings, which decide almost every verdict

| Ring | Projects | What it may use |
| --- | --- | --- |
| **Analyzer** | `SharpPortico.SourceGenerator`, `SharpPortico.Abstractions` | `netstandard2.0`: the language, but **not** .NET 11's BCL. The closure is fixed too — `System.Text.Json` stays on the `10.0.x` line because SharpYaml 3.18.0 asks for it, so **no STJ 11 API** can be used there. |
| **Runtime** | `SharpPortico.Runtime`, `SharpPortico.Cli` | `net11.0`, AOT-safe and reflection-free: everything the platform offers. |
| **Emitted** | generated code | **C# 14**: the consumer's language version is the consumer's choice. |

## C# 15

| Feature | Status | Verdict here |
| --- | --- | --- |
| Named language version (`15.0`) | GA, default for `net11.0` | **Taken.** `SharpPorticoLangVersion` and `SharpPorticoGeneratorLangVersion`, both `15.0`. |
| `field`-backed properties (C# 14, but inside the emission contract) | GA | **Taken** in `MessageEmitter`: a string property no longer declares a backing field. The presence path cannot use it — see below. |
| **Union types** | GA; needs .NET 11's `UnionAttribute`/`IUnion` | **Taken in the CLI**, turned down in the analyzer. `RunOutcome`. |
| Closed hierarchies (`closed`) | GA | **Not taken.** The IR is `sealed record` plus enums; `closed` would earn its keep only if `FieldKind` + `CsType` + `TypeName` became a hierarchy, and that is a redesign with an allocation cost. |
| Collection expression arguments (`[with(…)]`) | GA | **Not taken.** Four call sites would lose one comparer argument; the reads do not get clearer and the current form is already explicit. Reconsider with the next collection-heavy change. |
| Extension indexers | GA | **No fit.** |
| Labeled `break`/`continue` | GA | **No fit** worth the churn. |
| Non-virtual static interface members on older runtimes | GA | **No fit**: both TFMs here are modern. |
| Memory safety (preview) | Preview | **Not taken.** No `unsafe` in the product; enabling it would loosen pointer rules repo-wide for no gain. |

## .NET 11

| Area | What it offers | Verdict here |
| --- | --- | --- |
| Runtime Async | `<Features>runtime-async=on</Features>`, opt-out `<UseRuntimeAsync>false</UseRuntimeAsync>` | **Not taken.** `IRestClient` is synchronous on purpose and the CLI is too; the async consumer is the *generated client*, which the consumer compiles. Documented so a host can opt in. |
| `HttpClient` | `GZipCompressedContent`, `BrotliCompressedContent`, `ShouldEvictConnection` | **Taken (opt-in).** `HttpRestClient(…, compressRequests: true)`. |
| `System.IO` | In-memory stream adapters (`ReadOnlyMemoryStream`, `ReadOnlySequenceStream`, …) | **Partly taken.** The response buffer is sized from `Content-Length`; handing bodies on without a copy would change `RestResponse.Body` and is a major-version decision. |
| `System.Text.Json` | Union serialization, `JsonNamingPolicy.PascalCase`, type-level `[JsonIgnore]`, `GetTypeInfo<T>()` | **Not taken.** The CLI report is hand-written (`JsonReportWriter`) on purpose: deterministic bytes, a field appears or it does not, and no serializer in the path. Blocked in the analyzer by the closure anyway. |
| Caching | `MemoryCache` OpenTelemetry metrics (`TrackStatistics`) | **Documented, no code.** The proxy cache surfaces `dotnet.cache.requests` hit/miss for free when a host opts in. |
| Options | `OptionsBuilder.Validate<TValidator>()` | **Not taken.** The proxy registers its options instance rather than `IOptions<>`; validating eagerly at registration gets the same failure, earlier, without an API change. |
| LINQ / collections | `LeftJoin`/`RightJoin`/`FullJoin`, `EqualityComparer<T>.Create` | **No fit.** No joins in the mapping; the dictionaries are keyed by `string` already. |
| Text, Base64, UTF | `String` overloads for `Rune`, `Base64.EncodeToUtf8`/`DecodeFromUtf8`, `Unicode.Utf16.IsValid` | **No fit.** No Rune scanning, no base64 codec and no UTF validation in the product. |
| Numerics, BitArray, Tensors | `BitArray` span constructors and `PopCount`, vector lanes, `BFloat16` | **No fit.** |
| Process APIs | `Process.RunAndCaptureText*`, `ReadAllLinesAsync`, `SafeProcessHandle` lifecycle | **No fit.** The repository's scripting is POSIX shell in `.github/scripts`. |
| Reflection/metadata | `MetadataLoadContext.GetLoadContext`, `Type.GetNullableUnderlyingType` | **No fit**, and unavailable to the analyzer's TFM anyway. |
| Tooling | `dotnet test --maximum-failed-tests`, `--timeout`; faster MSBuild wildcards | **Taken.** Both CI test steps pass `--maximum-failed-tests 1` and a `--timeout` (before the `--`, because they are `dotnet test`'s run-level options; `--timeout 1s` was checked to abort the session with exit code 3). The samples' wildcard target benefits from the faster matching automatically. |

## Adopted, and what proves each one

1. **The language version is named, not `preview`** (`Directory.Build.props`). The analyzer names its own because
   `netstandard2.0` defaults to C# 7.3 and its syntax moves on a different schedule than the product's.
   `GeneratedCodeCompilationTests` compiles the petstore emission at `LanguageVersion.CSharp14` **and**
   `LanguageVersion.CSharp15`: the ends of the range a consumer may pin.
2. **`field` for the plain string property** (`MessageEmitter.EmitProperty`). The shape was compiled first in a
   throwaway project at `LangVersion=14.0` with `nullable enable` and `TreatWarningsAsErrors` — zero warnings — and
   `GeneratorSnapshotTests` asserts both that the keyword is emitted and that `_field_Name` is not.
   `MessageEmitter.EmitOptionalProperty` keeps its explicit field, and its doc says why: `Clear{Field}()` is a
   separate method, where `field` has no meaning.
3. **A proxy configuration that cannot work fails at registration** (`ProxyServiceCollectionExtensions`): `BaseUrl`
   absolute, three names non-blank, `CacheTtl` not negative. `ProxyRegistrationTests` covers all four.
4. **Two per-call copies are gone**: the response buffer is sized from `Content-Length`, and the ULID shape check
   and the timestamp reader share one Crockford lookup over a `Span<char>` — the spelling the analyzers asked for
   (`S3267` refused a LINQ rewrite; `CA2208` refused a `ParamName` that named a property instead of a parameter).
5. **Request compression is an opt-in on the transport** (`HttpRestClient(…, compressRequests:)`) rather than a
   `ProxyOptions` flag nothing would read, because the generated proxy only calls `IRestClient`. Two tests: the
   bytes on the wire decode to the payload, and a host that did not ask for compression gets none.
6. **The CLI's outcome is a union** (`RunOutcome` + `Mapped`/`Refused`), replacing three hand-rolled
   `IsSuccess && Model is not null` checks. Adding a third case makes the compiler report `CS8509` on all three
   switches, which is what makes the closed set worth having. `ParseResult` stays a bool plus a nullable model: it
   lives in the `netstandard2.0` analyzer, where a union would mean carrying a copy of `UnionAttribute` into every
   consumer's compilation.
7. **The AOT analyzers run on the library** (`<IsAotCompatible>true</IsAotCompatible>` on `SharpPortico.Runtime`), so
   "reflection-free" is checked in the pull request instead of only in the native sample's publish. Verified both
   ways: a planted `JsonSerializer.Serialize(object)` reports `IL2026`/`IL3050`, and the library as it stands builds
   with none; the assembly carries `IsTrimmable` metadata for a consumer's own publish.
8. **The timing test measures the median of twenty paired differences, not a minimum and not a sum.** Probe data on
   the same machine: the fastest of five runs swung between **0.90 and 1.48** of the other path — below 1.0, which is
   impossible for the heavier path — and the sum over ten alternating runs that replaced it was then measured failing
   on the Linux CI host at **+14.2%** while the paired median over eight probes sat between **-4.7 and +2.8 ms**. One
   pair can differ by 25 ms either way (p90 ≈ 20 ms, worst > 50 ms), so only a median is about the paths; the budget
   is unchanged. Rendering the JSON report for the same 400-operation model costs **≈0.6 ms against a ≈110 ms run**,
   which the test also asserts, so the mode cannot become expensive while the end-to-end bound still holds.

## When to revisit

- **`Google.Protobuf` 4.x** once it ships stable: `4.0.0-rc2` is a prerelease major, and a published package would
  force prerelease on every consumer.
- **Retiring `SP1002`**: the 3.1 rewrite exists because the *mapping* speaks 3.0; reading the 3.1 model directly is a
  change to `Mapping/`, and this survey did not touch it.
- **A union in the analyzer** if `netstandard2.0` ever stops being a requirement — today the polyfill cost is worse
  than the two flags it would replace.
- **Allocation instead of time** for the report comparison, if wall-clock on CI turns out to be noisier than it is
  here: `GC.GetAllocatedBytesForCurrentThread` is deterministic in a way a stopwatch is not.
- **`runtime-async`** if the CLI or the gateway ever becomes genuinely async.

## How this was measured

- **Versions**: `dotnet list package --outdated --include-transitive`, plus the nuget.org flat-container API for every
  declared package and for the dependency ranges that decide whether an upgrade is even possible.
- **Language features**: `LanguageVersion.CSharp15` was confirmed present in Roslyn 5.12 by inspecting the compiler
  assembly, then used in a test rather than assumed.
- **AOT analyzers**: a probe file in `SharpPortico.Runtime` with a known-unsafe call, and the presence of
  `IsTrimmable` in the built assembly's metadata.
- **Timing**: a throwaway test that printed the per-run distribution of both CLI paths (removed once the estimator was
  chosen), because a single measurement cannot tell a slow path from a slow minute.




# Changelog

All notable changes to SharpPortico are documented here.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed
- **The findings behind the red SonarCloud quality gate are fixed, and the one that failed the gate was a real
  vulnerability.** `githubactions:S7631` ("forked repository code should not be checked out in privileged workflow
  contexts") flagged `publish-nuget.yml`: a `workflow_run`-triggered workflow that carries `id-token: write` and
  checks out `github.event.workflow_run.head_sha` can be started by a fork's pull request, and the commit it would
  then build is one this repository did not write - with a token that mints a nuget.org key. The publish job now
  requires `head_repository.fork == false` *and* `head_repository.full_name == github.repository`, so a run whose
  head is a fork, or is not this repository, never reaches the checkout; a manual dispatch is unaffected.
- **The other 80 open issues are cleared at the site, the way each rule asks for.** The 58 `S1192`
  string-literal duplications in the tests are constants now: the OpenAPI lines every document is assembled from
  live in `Infrastructure/SpecLines.cs`, and the per-file ones (the CLI's fixture name and options, a service name,
  a cache key, a header) sit beside the tests that use them. The 8 `S1075` hardcoded-URI findings went with them,
  because the address the transport is pointed at is a constant whose name says "address", not "URL". `S8970` is
  fixed rather than suppressed: the attribute stream projects through `SelectMany`, so the null-forgiving operator
  is gone and `AttributeRequest.ToWorkItem()` no longer claims a null it never returns. `S2325`/`S1172` are the
  members of the `IConfiguration` and `ILogger<T>` stubs, which cannot be static and cannot drop a parameter they
  are handed by the interface - suppressed at the stubs, with the rule ids and the reason, rather than project-wide.
  `S9422` asks for `System.Threading.Lock` in the netstandard2.0 analyzer, which does not have it, and is suppressed
  the same way. The manual builder loses an f-string with no replacement fields and a 21-cognitive-complexity
  function (the page lookup is a helper now), and the two cover elements of the nullability document get a solid
  fill, because white text on a wash over a gradient is a contrast that cannot be measured.
  None of these are findings the local analyzer gate can see: `SonarAnalyzer.CSharp` raises them only under the
  SonarCloud quality profile - measured, not assumed: enabling `S1192`, `S1075`, `S2325` and `S1172` in
  `tests/.editorconfig` produced no diagnostic from `dotnet format analyzers`, while the same tree reported them
  through the API. The fixes were therefore driven by the API's issue list, and the suite - 139 tests plus the
  timing comparison - is what proves the substitutions changed no behaviour.

## [2.1.1] - 2026-12-12

### Fixed
- **The analyzer gate reads every severity, not just the ones a build prints, and the two findings it was missing are
  fixed.** `dotnet build` reports a warning and reports *nothing* for a diagnostic at info severity - measured, not
  assumed: 536 lines of `-v n` build output contained zero `: info ` lines. The gate therefore grepped
  `: warning S` and could only ever be as green as the compiler's own log, which is not the same thing as the tree
  a reader and an editor see. `dotnet format analyzers --severity info` listed two diagnostics no build had ever
  printed - an `IDE1006` naming rule on a private method named `camel` in `ProxyEmitter`, and `SYSLIB1045` on a
  `Regex.Matches` call in the tests. Both are fixed at the site (`Camel`, and `[GeneratedRegex]` with the class made
  `partial`), and the step now asks the analyzers with no severity floor and fails on anything it lists, so "no
  analyzer diagnostic at any severity" means the same thing in CI as in an editor.
  The step is `pwsh` rather than `bash` because the report is JSON: `jq` is not on a developer's Windows machine, so
  a `jq`-based gate could not be run outside CI - and a gate that cannot be run locally is one nobody debugs before
  pushing. It fails closed: a missing report or an unreadable shape fails the step instead of reading as clean. Both
  directions were checked by running the step extracted from the workflow itself - a planted `Regex.IsMatch` failed
  it with `SYSLIB1045` named (exit 1) while the tree as it stands passes (exit 0).
  It asks one project at a time, and the four samples are not among them: their `Program.cs` is written against the
  types the generator emits, and the design-time build `dotnet format` performs does not run a source generator, so
  a solution-wide run reported `CS0246` for every generated type - the first CI run on the change failed exactly
  there, while the same run locally passed off stale `obj` output. A workspace that cannot compile is not a report
  about our code. The samples are still compiled by the build step, so a warning-level finding in one of them still
  fails the gate through the log; a sample-only finding at info severity is the one thing this gate does not see,
  and it is named here rather than left to be discovered.
- **A `BaseUrl` that is a bare path is refused again, on every platform.** The eager proxy validation added below
  asked `Uri.TryCreate(…, UriKind.Absolute)` and stopped there, which is not the same question on both platforms:
  on Unix `/pets` *is* an absolute URI - it parses as `file:///pets` - so the check accepted a value no HTTP client
  can dial, and only on Linux. The local suite was green; the first CI run on Linux was not, because
  `ProxyRegistrationTests` asserts the refusal. The rule now names the scheme (http or https), and the test data
  carries a bare path and a non-HTTP scheme so the platform difference is a test and not a story.
- **The workflow that publishes to nuget.org waits for CI.** It used to start on the same push CI started on, so
  the two raced - and 2.1.0 reached the feed from a commit whose suite had failed, which is how the defect above
  shipped. It now runs on CI's completion, checks `conclusion == 'success'`, and checks out the commit CI verified;
  a manual `workflow_dispatch` still publishes on demand. "Is this version new to the feed?" continues to decide
  whether anything is pushed, so a push that does not move the version is still a green no-op.

### Added
- **The manual closes with a chapter of recipes, and every recipe is code that exists here.** `docs/manual/src/30-recipes.md`
  answers the six things that came up most while this release was built: compressing what the proxy sends, failing a
  bad proxy configuration at startup, compiling the emission at both ends of the C# range, proving a library is
  AOT-safe with the SDK analyzers, gating a build on the CLI's report, and reading a 3.1 document that uses `$defs`.
  Each block names the file it lives in - `samples/LegacyProxyExample`, `ProxyRegistrationTests`,
  `GeneratedCodeCompilationTests`, `SharpPortico.Runtime.csproj`, the CLI's golden report, `OpenApi31MappingTests` -
  so a recipe can be read next to the code rather than instead of it. The proxy sample was extended to make the
  first recipe true end to end: it now sends the create gzip-compressed, reads it back through ASP.NET Core's
  request decompression, and prints the encoding the legacy service received (`Content-Encoding 'gzip'`), which is
  also the trap worth knowing - the decompression middleware strips that header, so the sample captures it before.
- **The gateway runtime is tested, so its coverage is a number rather than an assumption.** `SharpPortico.Runtime`
  reported **0% of lines**: the suite compiled against the proxy types but never ran one, so the response cache,
  the client-key check, the outbound key lookup, the audit line, the HTTP status mapping and the transport that
  assembles every request were code that only had to compile. 42 tests now cover them - `MemoryProxyCache` and
  `NullProxyCache`, `UlidClientKeyValidator` (shape, allowed list, custom hook, issued-at), the three key
  providers, `DefaultAuditLogger` including the branch where Information is filtered out, `GrpcStatusMapper`,
  `ProxyRestException`, the bypass flag, and `HttpRestClient`'s path substitution, query string, escaping,
  headers, body and response. The package goes from **0% to 75.8%** and the suite's total from 75.7% to
  **81.2%**, so the coverage floor in `coverlet.mtp.appsettings.json` moves from `74` to `80` - the gain is
  pinned, not just celebrated.
- **The proxy can gzip its outbound bodies, with one argument at the transport.** `HttpRestClient` takes an optional
  `compressRequests`; with it a request body travels through .NET 11's `GZipCompressedContent`, which compresses
  while the request serializes and sets `Content-Encoding: gzip` itself. It is off by default, and the flag lives on
  the transport rather than on `ProxyOptions`, because whether the legacy service reads compressed bodies is a
  property of that service - and the transport is what the host constructs, while the generated proxy only ever
  calls `IRestClient`. An option nothing in the library reads would be exactly the config that drifts unnoticed.
  Two tests hold it: one compares the decompressed bytes with the payload it sent, the other pins that a host that
  did not ask for compression gets none.
- **The C# 15 / .NET 11 survey is a document now** (`docs/research/csharp15-dotnet11.md`), because the decisions it
  produced are spread over a props file, an emitter, a transport and a test. It records what the platform offers,
  what was taken, and what was rejected with the reason beside each item - which is the place to look before
  re-opening one of them: the memory-safety preview, a union inside the analyzer, `runtime-async`, collection
  expression arguments, or the STJ 11 APIs the analyzer's closure cannot have.

### Changed
- **The version is `2.1.1`.** A minor release over `2.0.0`: the generated code, the runtime API and every mapping
  rule are unchanged, so upgrading is a version number. What moves is underneath - YAML is read by this repository
  now (SharpYaml `3.18.0`), the toolchain names C# 15 instead of `preview`, and the AOT/trim analyzers run on
  `SharpPortico.Runtime` in every build - and one behaviour is worth reading before upgrading: a proxy configuration
  that cannot work is now refused at registration instead of failing on the first call. Every install line, the
  developer guide's current-version line, the three package readmes, the reference, the diagnostics page, the
  presence page and every chapter of the manual carry the number, and CI greps the ones it can against
  `Directory.Build.props`. The manual is rebuilt for this version (`docs/SharpPortico-Manual-2.1.1.pdf`);
  `build-manual.py` reads `SharpPorticoProductVersion` from that file, so the cover, the contents and the file name
  cannot disagree with what was packed.
- **The build is down from 113 warnings to five, and all five are the product talking on purpose.** The warning
  count was never a gate here, which is why 113 of them had accumulated: 81 were `CA1707` on test method names,
  and the remaining 32 were findings nobody had read. Each was either fixed or declared:
  - **13 nullable-flow findings in the generator** (`CS8602`/`CS8603`/`CS8604`/`CS8620`) are gone. Most were the
    `string.IsNullOrWhiteSpace` guard, whose `[NotNullWhen]` annotation does not exist on `netstandard2.0`, so the
    compiler cannot see what the guard proved; those now use `x is { } y && !IsNullOrWhiteSpace(y)` or
    `x is null || …`, which narrow without a `!`. `ResolveBaseUrl` returns `string` (it never returned null - the
    `?? string.Empty` was the proof), and the generator pipeline's `Where(w => w is not null)` now says so with
    `w!`, which is what makes `MergeWorkItems` receive `ImmutableArray<OpenApiWorkItem>` instead of an array with
    a nullability annotation every consumer would have to defend against.
  - **`ProxyEmitter` reads a message field's type name through one helper.** `FieldModel.TypeName` is nullable
    because scalar fields have none, so six call sites interpolated a `string?` into emitted source: a null there
    would have produced `new ()` and `ParseElement` with no argument - a consumer's file that does not compile.
    `MessageType(FieldModel)` throws with the field's name instead, so a broken mapping invariant is reported
    rather than emitted.
  - **`CA1720` on `FieldKind` and `ASP0000` in the proxy sample are suppressed where they are raised**, each with
    the rule id and the reason beside it, the shape the two existing suppressions in the tree already use. The
    `FieldKind` members are named after the protobuf scalar types they map to; the sample builds its own
    `ServiceProvider` because it hosts the generated service with `Grpc.Core` and has no ASP.NET Core `Configure`
    to inject into.
  - **Four test-project findings were fixed rather than silenced**: `CA1068` (the driver takes
    `CancellationToken` last, which is where a caller passes it), `CA1861` (a constant array became a
    `static readonly` field, in two places), `CA1865` (`EndsWith('\n')`), `CA1877` (one `Path.Combine` for the
    repository path).
  - **`CA1707` is declared for the tests in `tests/.editorconfig`**, with the reason: a test name here is a
    sentence (`A_Warning_Still_Reaches_Standard_Error_And_Never_The_Summary`), which is the one place a long
    identifier earns its length. Everywhere else the rule still applies.
  - **The five that remain are `SP1002` and four `SP1003`s about `samples/NativeAotExample`'s 3.1 document** -
    the generator reporting which constructs it rewrote and how it mapped each. Silencing those in the sample that
    exists to demonstrate 3.1 would hide the diagnostics this product is proudest of.
- **Every dependency is on the newest release its constraints allow.** `Google.Protobuf` `3.36.2` → `3.37.0`;
  the `Microsoft.Extensions.*` set and `System.Text.Json` `11.0.0` → `11.0.1`; `System.CommandLine` `3.0.0` →
  `3.0.1`. `Microsoft.CodeAnalysis.CSharp` / `Microsoft.CodeAnalysis.Analyzers` `5.12.0`, `Grpc.Core.Api` /
  `Grpc.Net.Client` `2.85.0`, `SonarAnalyzer.CSharp` `10.38.0.16364` and `Grpc.Core` `2.46.6` were already the
  newest release of their line, and `Grpc.Core` is that package's last one. `Grpc.AspNetCore` `2.85.0` is no
  longer pinned: no project in the tree referenced it, so it was a version with no consumer - the kind of config
  that drifts unnoticed, because nothing fails when it is wrong.
  `SharpYaml` `2.1.5` → `3.18.0`: `2.1.5` was the last release of the `2.x` line and `3.x` is a redesign, so the
  move needed a YAML reader of our own - it is described with the OpenAPI reader below, because it is a change of
  reader rather than a version bump. `Google.Protobuf` `4.0.0-rc2` exists and is deliberately not taken; the pin
  now says so, so the next reader does not have to rediscover it.
  The throwaway consumer that
  `consume-package.sh` builds pins the same `Google.Protobuf` the packages ship, so the check cannot pass
  against a version a consumer would not use.
- **The language version is a named number now, not `preview`, and the emission is compiled at both ends of the
  range a consumer may pin.** `LangVersion` was `preview` for the whole tree, which means "whatever the installed
  SDK enables today" - a moving target in a build that otherwise claims determinism, and one that would quietly
  change what compiles after a .NET SDK update. It is `15.0` for the product (`SharpPorticoLangVersion`, the
  version the .NET 11 SDK defaults to) and `15.0` for the analyzer (`SharpPorticoGeneratorLangVersion`), named
  separately because the two move on different schedules: the product's C# version travels with the runtime it
  ships on, while the analyzer's syntax is compiled once here and only loaded by whatever compiler host runs it.
  The analyzer has to name one at all because `netstandard2.0`'s default language version is C# 7.3.
  `GeneratedCodeCompilationTests` now compiles the petstore emission at `LanguageVersion.CSharp14` and
  `LanguageVersion.CSharp15`: the floor the emitted code is written in, and the version a `net11.0` consumer gets
  by default - so a construct only the newer compiler accepts cannot break the older half unnoticed, and one the
  newer compiler rejects is caught while it is still ours.
- **A generated string property uses C# 14's `field` keyword instead of declaring a backing field.**
  `MessageEmitter` emitted `private string? _field_Name;` plus a property whose getter returned
  `_field_Name ?? string.Empty`; the same shape is now `get => field ?? string.Empty; set => field = value;`, which
  is one line shorter per string field in every generated message and leaves the type with one fewer member. Only
  the plain string property can do this: a proto3 `optional` field's `Clear{Field}()` is a
  separate method, where `field` has no meaning, so that path keeps its explicit backing field. The behaviour is
  unchanged - the backing field starts out unset and the read still answers the protobuf default - and it is
  checked the way the contract is checked: the emission is compiled at C# 14 and C# 15, under `nullable enable`,
  and a probe compiled the exact shape with warnings as errors before a line of the emitter was touched.
- **The CLI's outcome is a C# 15 union, so "mapped" and "refused" cannot be read inconsistently.** `Program` used to
  ask `result.IsSuccess && result.Model is not null` in three places - the text path, the JSON report and the exit
  code - which is two flags that can disagree, checked by hand wherever they were needed. The command now converts
  the generator's `ParseResult` once (`RunOutcome.ToOutcome`) into `Mapped(model, diagnostics)` or
  `Refused(diagnostics)` and switches over that. The proof that it is not decoration: adding a third case makes the
  compiler report `CS8509` on every switch that does not handle it - three of them, in `RunOutcomeExtensions` and
  both places in `Program` - where a missed check used to be a silently wrong exit code. The diagnostics sit on both
  cases, because a document that mapped can still have reported `SP1002`/`SP1003` warnings. `ParseResult` itself
  stays a bool plus a nullable model: it lives in the analyzer, which targets `netstandard2.0`, and a union there
  would need a hand-written copy of .NET 11's `UnionAttribute` carried into every consumer's compilation - a worse
  problem than the one it solves. The conversion is the boundary, and the CLI is the side that can afford the type.
- **The AOT and trim analyzers run on `SharpPortico.Runtime` itself, not only in the native sample's publish.**
  `<IsAotCompatible>true</IsAotCompatible>` makes a reflection call, a dynamic-code path or a trim-unsafe dependency
  introduced into the library a warning in the pull request that introduced it - until now the only check was
  `samples/NativeAotExample`'s publish in CI, which sees the library after a merge and only on the jobs that publish.
  Both directions were checked rather than assumed: a planted `JsonSerializer.Serialize(object)` reports `IL2026` and
  `IL3050`, the library as it stands reports neither, and the built assembly carries `IsTrimmable` metadata, which is
  what a consumer's own publish reads. "Reflection-free" is now a build-checked property of the layer that ships it.
- **The test suite runs on xUnit.net v3.** `xunit` `2.9.3` is the last release of the v2 line and NuGet now
  marks it `Legacy`; the replacement is `xunit.v3` `4.0.4`. A v3 project is a stand-alone executable
  (`OutputType` is `Exe`), so the three VSTest-era packages went with it and are pinned nowhere else:
  `Microsoft.NET.Test.Sdk` (the VSTest host), `xunit.runner.visualstudio` (the VSTest adapter) and
  `coverlet.collector` (a VSTest data collector — no step here ever asked it for a report, so removing it
  removes an unused dependency rather than a capability). `global.json` names
  `Microsoft.Testing.Platform` as the `dotnet test` runner, which the .NET 10 SDK and later require: without it
  the SDK refuses an MTP project through VSTest rather than silently running it the old way. The suite is
  unchanged otherwise — all 83 tests pass on `net11.0`, the framework the product ships on, which is the claim
  the test project's own comment makes. `xUnit1051` (pass `TestContext.Current.CancellationToken` to every call
  that accepts one) is suppressed for the test project with its reason beside the `NoWarn`, because the
  generator is driven in process and synchronously and none of those call sites would carry a token that
  cancels anything.
- **Coverage is measured, and a floor is enforced.** `coverlet.collector` was gone with VSTest and no step had
  ever asked it for a report, so the suite ran with no idea what it touched. `coverlet.MTP` `10.1.1` is the
  Microsoft.Testing.Platform extension (`--coverlet`), and `tests/SharpPortico.Tests/coverlet.mtp.appsettings.json`
  is the configuration that travels with the assembly: cobertura, deterministic, `[SharpPortico.Tests]*` excluded.
  The measured baseline is **75.7% of lines** - `SharpPortico.Cli` 90.6%, `SharpPortico.SourceGenerator` 82.8%,
  and `SharpPortico.Runtime` and `SharpPortico.Abstractions` at 0%, because the suite compiles against the gateway
  runtime but never executes it. `Threshold` is `74` with `ThresholdStat: Total`, so a change that drops line
  coverage below that floor fails the run with MTP exit code 14 instead of passing quietly. Both directions were
  checked, not assumed: with the threshold set to `99` the run fails, at `74` it passes.
- **CI checks the dependency graph for advisories, caches NuGet, and runs current actions.**
  `actions/checkout` `v4` → `v7` and `actions/setup-dotnet` `v4` → `v6` in both workflows, with `cache: true`
  keyed on `Directory.Packages.props` and the project files (the central package file is the lock file here), and
  a new step that fails when `dotnet list package --vulnerable --include-transitive` reports an advisory - so a
  CVE in a transitive dependency is a red build rather than a consumer's audit finding. The check matches on
  `has the following vulnerable packages`, because the clean output contains the word "vulnerable" too.
- **A CI test run cannot hang for six hours, and it stops at the first failure.** Both test steps pass
  `--maximum-failed-tests 1` and a `--timeout` (15m for the suite, 5m for the timing comparison). They are
  `dotnet test`'s run-level options in .NET 11, so they sit *before* the `--` that hands the rest to the test
  application - passing them after it makes the test host reject them as an unknown execution mode, which is how the
  placement was established rather than guessed. Both were proven rather than trusted: `--timeout 1s` against a test
  that takes longer aborts the session with exit code 3 ("The test session was aborted"), and the real values leave
  both steps green.
- **The OpenAPI reader is `Microsoft.OpenApi` 3.11.1, and the analyzer package ships what it needs.**
  `1.6.31` → `3.11.1`; `Microsoft.OpenApi.Readers` is gone (the readers were folded into the package in 2.x).
  What did change is the model: `OpenApiSchema.Type` is a `JsonSchemaType`
  flag set that folds nullability into a flag, a `$ref` is an `OpenApiSchemaReference` whose target the reader
  resolves, enum and example values are `JsonNode`, an extension is a `JsonNodeExtension`, and
  `OpenApiPathItem.Operations` is keyed by `System.Net.Http.HttpMethod` rather than `OperationType`.
  - **One adapter absorbs that, so the mapping rules did not move.** `Mapping/SchemaView.cs` projects the reader's
    schema onto the 3.0 shape the mapper reads - a type name, a nullable flag, enumeration values, a reference
    name - and `SchemaMapper` no longer references `Microsoft.OpenApi` at all: a parameter is a name and a view,
    and a component schema set is a dictionary of views. The suite is the proof rather than the claim: all 125
    tests, including the descriptor and generated-code comparisons, pass unchanged.
  - **YAML is read by this repository now, because that is what `SharpYaml` `3.18.0` requires.**
    `Microsoft.OpenApi.YamlReader` `3.11.1` is built against SharpYaml `2.x`'s serializer surface
    (`YamlStream`, `YamlMappingNode`, `YamlScalarNode`), which `3.x` replaced, so a build carrying SharpYaml
    `3.18.0` cannot load it - and it is no longer referenced. What it did is not lost: it parsed YAML into
    `JsonNode` with SharpYaml's parser events and handed that to the JSON reader, and `Mapping/YamlJson.cs` is
    that same conversion on the API both versions share - the same scalar rules (an unquoted scalar that parses
    as a number is a number, one that parses as a boolean is a boolean, `~`/`null`/`Null`/`NULL` is null, and
    everything quoted, literal or folded is text), the same anchor and alias expansion, the same refusal of a
    duplicate key, and a depth and node budget so an alias bomb is a diagnostic instead of an out-of-memory.
    `OpenApi31Downgrade` walks that tree instead of the YAML node model, so it kept every rule it had - including
    `type: [string, ~]`, where the `~` is JSON null once the tree is built and is still what makes the field
    `optional` - and the 3.1 detection is now structural (`openapi` read from the tree, so a `3.1` in an example
    cannot trigger it) rather than a regular expression over the text.
  - **The analyzer package carries the whole closure**, because Roslyn loads an analyzer's dependencies from the
    folder it found the analyzer in and a `netstandard2.0` build does not copy package assemblies by default:
    `Microsoft.OpenApi.dll`, `SharpYaml.dll`, `System.Text.Json.dll`, `System.Collections.Immutable.dll`,
    `System.IO.Pipelines.dll` and the rest of their closure. `AnalyzerDependencyResolver` names the same twelve
    assemblies, so a compiler running on .NET Framework resolves them from the analyzer folder instead of failing
    with a `FileNotFound`. `System.Text.Json` is the one version there that is not the newest: SharpYaml asks for
    `10.0.15` and the analyzer ships `10.0.16`, the first release of that line without the advisories `10.0.15`
    carries - the `--vulnerable` gate in CI would have failed the build on `10.0.15`.
  - **The samples register the generator's folder through a target, not an item.** A wildcard in an `ItemGroup` is
    expanded when the project is *evaluated* - before the referenced generator has been built - so it found an
    empty folder and the generator silently produced nothing. The target runs before `CoreCompile`, after
    `ResolveProjectReferences`, which is the first moment the files exist.
  - **`SP1002` no longer claims the parser cannot read 3.1**, because it can. The 3.1 rewrite still runs, so
    `SP1002`/`SP1003` keep their meaning and their tests; retiring it is the next step, now that the fidelity
    reporting can read the 3.1 model directly instead of rewriting text.
- **The performance comparison measures the median of twenty paired runs, and the report's own cost beside it.** The
  sum over ten alternating runs that shipped in 2.1.0 was measured failing on the Linux CI host - 850 ms of JSON
  against 744 ms of text, **+14.2%** - while the paired median on the same machines sat between **-4.7 and +2.8 ms**
  across eight probes. A sum is decided by its outliers: the p90 of one pair is around 20 ms and the worst pair
  passed 50 ms, so a handful of pauses in one column decide a budget of ~9 ms. The median of twenty paired
  differences discards them, which is why the failing number and the passing number are both true and only one of
  them is about the paths. The claim and its 10% are unchanged: JSON-minus-text, compared with a tenth of the text
  path, so the JSON mode may be cheaper and still pass.
  A second assertion pins what the whole comparison is about. Rendering the JSON document for the 400-operation
  model costs **about 0.6 ms against a run of about 110 ms** - measured over 200 renderings, which puts it far above
  the timer's resolution - so the machine-readable mode is under 1% of the work a CI run does. That assertion fails
  if the renderer ever grows to a twentieth of a run, which the end-to-end bound would still tolerate.
  The text summary became `TextSummaryWriter` for this, a sibling of `JsonReportWriter` rather than a block of
  statements inside `Program`: two units that take a model and return a document, with the golden CLI tests pinning
  that the bytes did not move. The two timing tests also sit in a collection that runs on its own
  (`[CollectionDefinition(DisableParallelization = true)]`), and the comparison carries `Category=Timing`, which CI
  uses to run it in a second step without `--coverlet`: a timing test measured beside 137 others measures the suite,
  and instrumentation inflates the JSON path's per-object cost rather than the text summary's - it has been seen at
  twice its isolated time while the text path barely moved. Everything else, the large-spec generator budget
  included, is still measured with coverage on.
- **"The Sonar analyzer is clean" is a gate now, not something a reader is asked to trust.**
  `SonarAnalyzer.CSharp` has been part of the build since `1.5.0`, which is what makes a SonarCloud finding a
  local warning - but a warning does not fail a run, so the next finding would have been a line nobody acted on.
  CI now greps the build log for `: warning S<id>` and fails naming the rule. Both directions were checked
  rather than assumed: an empty class planted in `SharpPortico.Runtime` fails the step with `S2094`, and the
  tree as it stands reports none. The audit was done on the compiler's SARIF output (`-p:ErrorLog`) rather than
  on the visible warnings, because SARIF also carries rules a build never prints: the two Sonar findings that
  remain are `S1075` and `S2094`, each suppressed at its own site with the rule id and the reason beside it (the
  `IsExternalInit` polyfill type is empty on purpose, and the minimal-API sample's own address *is* the demo),
  and no Sonar rule is reported at Information level at all. That is also the limitation worth stating:
  `dotnet build` surfaces warnings, so a rule whose default severity is a suggestion would be invisible to this
  gate - which is why the suppression convention (rule id and reason at the site, never a project-wide
  exclusion) is the half of the contract a grep cannot enforce.
- **Publishing asks nuget.org whether the version is new, instead of letting `--skip-duplicate` pretend.** The
  workflow triggers on a push to `main` that touches `src/**` or either props file, so a change that touches a
  package input without moving `SharpPorticoProductVersion` used to publish nothing, exit 0, and read like a
  release. A step now asks the feed for the version first: if it is already there the run says which number to
  bump and skips the login and the push, and the summary says `Pushed: no`; if it is new, the publish below runs.
  Both branches were checked against the live feed, not just written: `1.5.0` reports "already on the feed" and
  `2.0.0` reports "new".
- **A proxy configuration that cannot work is refused at startup, naming the setting, and two per-call copies are
  gone.** `AddSharpPorticoProxyCore` now checks what the pipeline would otherwise use hours later: `BaseUrl` must
  be an absolute **http or https** URI, the three header and metadata names must not be blank, and `CacheTtl` cannot
  be negative. The scheme is in that rule because of what a bare path is on Unix - `/pets` parses as
  `file:///pets`, so "absolute" alone accepted it on Linux and rejected it on Windows, which is exactly what the
  first CI run on Linux reported; the test data now carries a path and a non-HTTP scheme for that reason. Each of
  these used to become a `UriFormatException`, `FormatException` or `ArgumentOutOfRangeException` on the *first
  call*. In the same pass `HttpRestClient` sizes its response buffer from the declared `Content-Length` instead of
  letting `MemoryStream` double it, and `UlidClientKeyValidator` decodes a key through one Crockford lookup that the
  shape check and the timestamp reader now share - they used to normalize and scan separately, with the alphabet's
  four gaps owned twice. The analyzers shaped both: `S3267` refused the LINQ rewrite of the key loop (a `Span` loop
  is what the JIT can index without an enumerator) and `CA2208` refused a `ParamName` that named a property instead
  of a parameter, so the messages name the property and the exception names the argument.

### Fixed
- **A proxied call's audit line reported the client key as issued in the wrong month.** `UlidClientKeyValidator`
  derives the issuance instant from a ULID's first ten characters - the 48-bit millisecond timestamp the format
  starts with - and it did so with two errors that produced a plausible-looking date instead of an obviously
  broken one. The decoded value was shifted right by eight bits, dividing the instant by 256 (which on its own
  lands in March 1970), and a letter's base32 digit was computed as its distance from `A` rather than its
  position in Crockford's alphabet, which omits `I`, `L`, `O` and `U` - so every letter after `I` was one to four
  too high. A key issued on 2016-07-30 was reported as `ulid:2016-08-26T09:43:37Z`. The alphabet is now one
  constant that the shape check and the decoder both read, so the two cannot disagree, and
  `The_Issued_Timestamp_Is_Derived_From_The_Ulid_Prefix` pins the instant rather than the string's shape. It is
  an audit line, so nothing about a call's behaviour changes - which is exactly why it survived: the format
  looked right.

## [2.1.0] - 2026-12-12

**Superseded by 2.1.1, which fixes the `BaseUrl` validation.** This version reached nuget.org from a commit that
failed CI, because the publish workflow ran alongside it rather than after it. Its notes are the 2.1.1 notes below,
minus the two fixes; if you are on 2.1.0, move to 2.1.1 and nothing else changes.

## [2.0.0] - 2026-12-03

### Changed
- **The version is `2.0.0`.** Dropping a supported runtime is a breaking change, so the major number moves. Every
  install line, the developer guide's current-version line, the two package readmes, the reference, the
  diagnostics page and every chapter of the manual carry it, and CI checks the lines it can grep against
  `Directory.Build.props`. The manual is rebuilt for this version (`docs/SharpPortico-Manual-2.0.0.pdf`), and
  `build-manual.py` now reads `SharpPorticoProductVersion` from that file instead of repeating the number, so the
  book cannot name a version the packages do not have.
- **The product targets .NET 11 only.** `SharpPorticoNetTargetFrameworks` is `net11.0`, so `SharpPortico.Runtime`
  and `SharpPortico.Cli` carry one framework instead of two, the suite runs once instead of twice, and the tool
  package ships `tools/net11.0` alone. A consumer still on `net10.0` stays on `1.5.0`: this is a **breaking**
  change, which is why the release that carries it is a major one. The generator and `SharpPortico.Abstractions`
  stay on `netstandard2.0`, because that is the TFM Roslyn loads an analyzer on — so the package keeps loading
  inside any consumer's compiler. Generated code is still C# 14, and
  `GeneratedCodeCompilationTests` still compiles the emission at that language version (the test is renamed: the
  reason is a consumer who pins `LangVersion`, not a `net10.0` consumer that no longer exists).
- **Every dependency is on the newest release its constraints allow.** `Microsoft.CodeAnalysis.CSharp` and
  `Microsoft.CodeAnalysis.Analyzers` `5.9.0` → `5.12.0`; `Grpc.Core.Api`, `Grpc.Net.Client` and
  `Grpc.AspNetCore` `2.84.0` → `2.85.0`; the `Microsoft.Extensions.*` set and `System.Text.Json` `10.0.12` →
  `11.0.0`; `System.CommandLine` `2.0.12` → `3.0.0`; `SonarAnalyzer.CSharp` `10.35.0.4138` → `10.38.0.16364`;
  `Microsoft.NET.Test.Sdk` `18.10.1` → `18.12.0`; `xunit.runner.visualstudio` `4.0.0` → `4.0.1`;
  `coverlet.collector` `10.1.0` → `10.1.1`. `Google.Protobuf` `3.36.2`, `Grpc.Core` `2.46.6` and `xunit`
  `2.9.3` were already the newest release of their line. `Microsoft.OpenApi` `1.6.31` and `SharpYaml` `2.1.5`
  stay where they are: they are loaded by Roslyn inside the consumer's compiler process, so "newest" there means
  "what that host can load", and the reason beside each version in `Directory.Packages.props` says what the move
  would cost (`3.11.1` and `3.18.0` are the newest releases).
- **A package the .NET 11 framework already provides is no longer declared as a dependency.** The SDK prunes such
  a `PackageReference` and says so (`NU1510`), which is the build pointing out that a library targeting `net11.0`
  cannot need a separate copy of an assembly its consumer has by definition. `SharpPortico.Runtime` stopped
  declaring `Caching.Abstractions`, `Configuration.Abstractions`, `DependencyInjection.Abstractions`,
  `Logging.Abstractions` and `System.Text.Json`, and two samples stopped declaring `DependencyInjection` and
  `Caching.Memory`; the code that uses those types is unchanged. `SharpPortico.Runtime` now declares four package
  references instead of nine (`Google.Protobuf`, `Grpc.Core.Api`, `Caching.Memory`, `Http` — the last two stay
  because they are not in `Microsoft.NETCore.App`), and the seven `NU1510` warnings that proved the point are gone
  from the build.
- **The gates and the documents name one runtime.** Both workflows set up `11.0.x` alone, the JSON-report and
  `protoc` steps read `bin/Release/net11.0`, the native-AOT job publishes `-f net11.0`,
  `check-tool-package.sh` installs `tools/net11.0` by name instead of iterating over two folders,
  `consume-package.sh` builds its throwaway consumer on `net11.0` against the versions the packages ship, and
  the manual, the reference and the developer guide say .NET 11 where they said "both". The documented CLI
  commands drop `--framework`, which is only needed when there is more than one framework to run.
- **The constitution is amended to `2.0.0`** (2026-12-03): the platform constraint names `net11.0` as the runtime
  the product ships on and keeps the `netstandard2.0` rule and the C# 14 rule, so the two claims the release
  depends on still have a gate behind them.

## [1.5.0] - 2026-10-17

### Added
- **A nullable property keeps its meaning: it becomes proto3 `optional`, with presence.** The mapping used to drop
  `nullable: true`, because a singular proto3 scalar has no presence of its own: a nullable `retries` arrived as a `0`
  that a consumer could not tell from a value nobody had sent, and a nullable `nickname` arrived as an empty string. It
  now emits the `optional` label (`optional int32 retries = 3;`) and gives the message the members protoc gives an
  optional field: a private flag, `bool HasX`, `void ClearX()`, and a property whose setter raises the flag. Strings and
  `bytes` keep a nullable backing field so "never set" and "set to empty" differ in memory as well. Every generated
  member answers on that one question: an absent field contributes nothing to `CalculateSize`, writes no tag, copies
  nothing in `MergeFrom`/`Clone`, and is not equal to the same value set explicitly; `GetHashCode` includes presence.
  Message and `Timestamp` fields are untouched — a message field already has presence — and a non-nullable property is
  still a plain proto3 field. On the wire nothing moves: field numbers and types are unchanged, an older reader keeps
  the values and only loses the distinction, and the descriptor is accepted by `protoc` 3.15 and later. The behaviour,
  the generated code and the upgrade notes are in [`docs/presence.md`](docs/presence.md).
- **`SP2008` — a presence member the schema already declares is refused.** A nullable `more` needs `HasMore` and
  `ClearMore`; a contract that also declares `hasMore` would emit `HasMore` twice and not compile. Generation is refused
  with the two names and the schema, instead of emitting a file that fails in the consumer's compile.
- **`docs/reference.md` and `docs/diagnostics.md`.** A reference for this version — packages, the three ways to declare a
  spec, every option with its default, the generated surface member by member, the runtime contracts, the CLI and how
  each claim is verified — and a page per diagnostic id with its severity, trigger, exact message and remedy.
  [`docs/README.md`](docs/README.md) indexes the set.

### Changed
- **`SP2000` is raised: a nullable array or element is reported, not passed over.** `SP2000` was declared and never
  reported, so the one construct that cannot be mapped faithfully was the one nothing said anything about. A nullable
  array, or an array whose elements are nullable, still maps to `repeated`, and now says what it cannot carry — the
  array's own null and each element's null. It is a warning, gated by `EmitDiagnosticsForUnmappableConstructs` like
  every loss report, because the contract still maps and still compiles.
- **The gateway asks the field whether it was set.** A nullable request parameter is forwarded when `HasX` is true, so an
  explicit `0` or empty string is sent instead of being dropped; a JSON `null` in a response leaves the field absent
  instead of reading back as `0`; and a field nobody set is written as `null` rather than as the default value the caller
  never sent. `bytes` are base64 on both paths, including each element of a repeated field, which used to read a base64
  string as plain text.
- **`[GeneratedCode]` names the version that produced the file.** It read `"1.0.0"` in every release, naming a version
  that never emitted the code; it now carries the generator's own version (`1.5.0`), taken from the assembly's
  `AssemblyVersion` so the output stays byte-identical between builds of one version.
- **The Sonar analyzer is part of the build.** `SonarAnalyzer.CSharp` is referenced as a development-only analyzer
  (`PrivateAssets="all"`), so the rules the SonarCloud gate applies are warnings in a local `dotnet build` instead of a
  finding after a push. The findings it raised in the tree were cleared: three `foreach` lookups in the 3.1 rewrite
  became one documented `FirstOrDefault` helper, a dictionary loop in the parser became an enumeration of its values, and
  the two intentional suppressions (a compiler polyfill type, a sample's own address) use `#pragma warning disable` with
  the rule id and the reason rather than `// NOSONAR`, which the Roslyn analyzer cannot see.
- **A 3.1 document whose declared version exceeds the rewrite's match budget is refused by the reader, not by an
  exception out of the generator.** The two patterns that recognise the declaration are anchored and linear, so no real
  document comes near the two-second timeout they now carry; the timeout exists because a regular expression without one
  is a denial-of-service surface, and this one runs inside a consumer's build. A timeout falls through to the path a 3.1
  document already took before the tree rewrite: the reader reports that it cannot read the version.
- **The version is `1.5.0`.** A new capability in a published product is a minor release; every install line, the
  developer guide's current-version line and the two package readmes carry it, and CI checks each against
  `Directory.Build.props`.

### Fixed
- **Two doc comments that described behaviour the code does not have.** `SharpPorticoOptions` advertised
  `[OpenApiToGrpc(…, Options = new SharpPorticoOptions { … })]`, which is not legal — an attribute argument must be a
  compile-time constant — and `OpenApiToGrpcAttribute` said an omitted namespace defaults to `SharpPortico.Generated`
  when it defaults to the service's own name. Both now say what happens.
- **`<AdditionalFiles>` in a doc comment.** The tag was written unescaped inside `<c>`, so the compiler rejected the
  three lines that followed it (`CS1570`) and the type's documentation was truncated.

## [1.4.0] - 2026-10-17

### Added
- **`sharpportico generate --format json` answers a CI job in one document.** The command already computed
  everything a gate needs — the mapped model and the generator's own diagnostics — and printed it as aligned text
  for a person. `--format json` projects that same result into a single object on stdout: `formatVersion`, the spec
  path as it was typed, the service identity, the RPC surface, the message and enum counts, and every diagnostic
  with its id, severity and message. A refused contract still produces the document — the refusal arrives as a
  diagnostic with `severity: "error"` — and the exit code stays 1, so a gate decides from the document alone
  instead of parsing text, and no diagnostic is lost on the way. The document is UTF-8 without a byte-order mark,
  uses `\n` line endings and exactly one trailing newline, and is byte-identical between runs and between operating
  systems: `tests/SharpPortico.Tests/openapi/petstore.report.json` pins it and a Linux CI step regenerates and
  diffs it. `--format text` is the default and its output is unchanged, byte for byte, pinned by
  `tests/SharpPortico.Tests/openapi/petstore.report.txt`; exit codes and option meanings are unchanged, and in JSON
  mode standard output holds the document and nothing else.

### Changed
- **The version is `1.4.0` — stable, and the first stable release since `1.1.1`.** A new capability in a
  published tool is a minor release, and the number also keeps the release honest: `publish-nuget.yml` runs on a push
  to `main` that touches `src/**`, so leaving the version at `1.3.0-preview.2` would have re-pushed three packages
  NuGet already has, `--skip-duplicate` would have turned every push into a no-op, and the feature would never have
  reached the feed.
- **The prerelease suffix is gone, because it was costing more than it bought.** `dotnet tool install` and `dotnet
  add package` resolve the newest *stable* version unless they are told otherwise, and the newest stable was `1.1.1` —
  a build from before the OpenAPI 3.1 mapping, the free-form `Struct` fix and this document. Every reader who did not
  pin a version got the old product, which is exactly why every install line in this repository pins one. `1.4.0`
  folds the whole `1.2`/`1.3` preview line into the release a bare install now finds; if you are coming from `1.1.1`,
  the entries below describe what changed in between. The generator and the runtime are unchanged, but all three
  packages ship one version. The three `dotnet tool install` lines (`README.md`, `docs/SharpPortico.md`, the CLI's own
  package readme), the developer guide's current-version line and the two package readmes carry the new number, the
  README badge now reads the stable feed, and CI checks each of them against `Directory.Build.props`.
- **The packed tool is installed and run before it is published.** `dotnet pack` proved that a `.nupkg` exists, not
  that NuGet can install it or that the installed copy answers `--format json`; the CLI tests run the project, not the
  package. `.github/scripts/check-tool-package.sh` installs the packed tool into a temporary tool path and asks it the
  questions this release claims - the text summary, the document and a refusal that produces a document and exit code
  1 - and both CI and the publish workflow run it, so a package that installs but does not work fails before the feed.
  It then installs each framework the package carries, `tools/net10.0` and `tools/net11.0`, by name and runs it: an
  install resolves one of the two folders and the other would never execute, so "ships on .NET 10 and .NET 11" is now
  a claim this repository checks from the package instead of a claim about the project files.
- **Publishing uses trusted publishing, so there is no key left to expire.** The publish job asks GitHub for an OIDC
  token and exchanges it with nuget.org for a temporary API key, valid for an hour and matched against a trust policy
  for `MPCoreDeveloper/SharpPortico` and `.github/workflows/publish-nuget.yml`; the long-lived `NUGET_API_KEY` secret
  is gone. A 403 now means the policy did not match, and the step says which fields to compare instead of printing a
  raw response - the previous key expired unnoticed, and `1.3.0-preview.2` never reached the feed because of it. The
  first run after the switch still failed, but at the login instead of the push: `NUGET_USERNAME` held the
  organization the policy is *owned* by, and nuget.org answers that with `401 ... No matching trust policy owned by
  user`, because an organization cannot log in and the token exchange is matched against the account that *created*
  the policy. Naming the personal account published all three packages, and a 401 now gets its own annotation for the
  same reason a 403 does. `1.4.0` on the feed is what a bare `dotnet tool install SharpPortico.Cli` resolves and
  runs - checked against nuget.org, not against the build.

## [1.3.0-preview.2] - 2026-10-06

### Fixed
- **A response the contract declares free-form is a `Struct`, not a placeholder message.** `1.2.0-preview.1` mapped
  `type: object` with `additionalProperties` - and a bare `{}` - to `google.protobuf.Struct` where the schema was a
  *property*, and left the same question unanswered where it was a *response*, an array's element or a request body:
  those positions built a message instead, and a message with no members is emitted as `bool has_value = 1`. So an
  operation whose answer is a document the contract does not describe - a `GET` serving its own OpenAPI document,
  declared free-form because describing an OpenAPI document inside itself is a self-reference - handed a consumer a
  wrapper that carries a boolean and nothing else. The question is now asked in one place
  (`SchemaMapper.MapArbitraryJson`) and answered the same way in each position: an arbitrary JSON value is
  `google.protobuf.Value`, a free-form object is `google.protobuf.Struct`, and the descriptor imports
  `google/protobuf/struct.proto` for a response exactly as it already did for a property. The tests assert the rule in
  each position it binds, not only the one that was noticed first, and the C# and the descriptor are both checked -
  the previous fix in this series was correct in one and not the other.
- **The client's convenience overload names a C# type, not the proto type.** The `{Operation}{Field}Async` overload
  that hands a response's single field back resolved that field's type a second time, and read its *proto* name for a
  message or an enum: the same string as the C# type for every message this generator declares itself - which is why
  it went unnoticed - and a type that does not exist for the ones it does not. Consuming the free-form response above
  failed the consumer's build with `CS0246: The type or namespace name 'google' could not be found` inside the
  generated file, from `Task<google.protobuf.Struct> GetOpenApiDataAsync(...)`. The overload now reads the same
  resolution the property, the comparator, the codec and the merge paths read.

### Changed
- **The version is `1.3.0-preview.2`, and every document that names it names this one.** The three `dotnet tool
  install` lines (`README.md`, `docs/SharpPortico.md`, and the CLI's own package readme), the developer guide's
  current-version line and the two package readmes, which CI checks against `Directory.Build.props`.

## [1.3.0-preview.1] - 2026-09-30

### Changed
- **Every dependency is on its newest release except the three that cannot be, and those say why.**
  `Google.Protobuf` 3.36.2, `Grpc.Core.Api` / `Grpc.Net.Client` / `Grpc.AspNetCore` 2.84.0, the
  `Microsoft.Extensions.*` line from 8.0.x to 10.0.12, `System.Text.Json` 10.0.12, `System.CommandLine` 2.0.12,
  `Microsoft.NET.Test.Sdk` 18.10.1, `xunit` 2.9.3, `xunit.runner.visualstudio` 4.0.0 and `coverlet.collector`
  10.1.0 are the newest releases the projects can consume; two of the `NU1510` warnings the build carried are gone
  as a result, because a reference the shared framework already provides is one an up-to-date version no longer
  claims to supply. Three are held on purpose, with the reason stated in `Directory.Packages.props` beside the
  version: `Microsoft.OpenApi` 1.6.31 (the last 1.6 release - 2.x/3.x replace the object model the whole mapping
  layer is written against, so that move belongs to `Mapping/`, not to a version bump), `SharpYaml` 2.1.5 (the
  last 2.x release - 3.x's `netstandard2.0` asset depends on `System.Text.Json`, `System.Buffers` and
  `System.Collections.Immutable`, none of which the analyzer package ships, so a compiler running on .NET
  Framework could not load it on the 3.1 path) and `Grpc.Core` 2.46.6, which is that package's final release. The
  new set was verified by a full build, the 56 tests on `net10.0` and `net11.0`, the `protoc` step over every
  sample's descriptor, and a `win-x64` NativeAOT publish whose native image runs the smoke test.
- **The version is `1.3.0-preview.1`, and every document that names it names this one.** The three
  `dotnet tool install` lines (`README.md`, `docs/SharpPortico.md`, and the CLI's own package readme) now pin the
  version, because a bare `dotnet tool install -g SharpPortico.Cli` resolves the last *stable* release - 1.1.1 -
  and would hand a reader a tool without the 3.1 mapping these pages describe. CI's version step checks those
  three lines against `Directory.Build.props` along with the developer guide and the two package readmes, so an
  install line cannot drift either.

### Fixed
- **The generated C# for a free-form object did not compile.** `1.2.0-preview.1` mapped `type: object` with
  `additionalProperties` to `google.protobuf.Struct` in the descriptor and in the property's declared type, but three
  places behind them still named the *protobuf* type where C# was expected: the merge path emitted
  `new google.protobuf.Struct()`, and the repeated path emitted `FieldCodec<google.protobuf.Struct>` beside
  `FieldCodec.ForMessage(…, google.protobuf.Struct.Parser)`. A consumer compiling such a contract got
  `CS0246: The type or namespace name 'google' could not be found` from inside a generated file. The element type is
  now resolved in one place, which also fixes the repeated property, which had been wrapped twice
  (`RepeatedField<RepeatedField<Struct>>`) - a declaration that contains the string the old test asserted on, and is
  not what a consumer can use.
- **The descriptor imports the file that declares a well-known type.** A `.proto` that names
  `google.protobuf.Struct` without `import "google/protobuf/struct.proto";` does not compile, which is what the
  `1.2.0-preview.1` entry recorded as a known limitation. The imports are now derived from the model: only the ones
  the contract's own messages use, alphabetically ordered, ahead of the first definition - so a contract that names no
  well-known type still carries none.
- **Generated proxy code no longer emits unreachable code.** The JSON serializer's separator was folded at generation
  time into `if (!true) sb.Append(',');`, so every consumer of proxy mode built against a `CS0162` warning and could
  not build at all under `TreatWarningsAsErrors`. The first field now simply has no separator, which is what the
  generated text already said it meant.
- **An apiKey credential travels under a lowercase metadata key.** gRPC metadata keys are lowercase, and the generated
  helper emitted the contract's own spelling (`X-API-Key`) while the scheme's own name was already lowercased in the
  fallback case. Metadata keys are case-insensitive on the wire, so this corrects what the generated code claims rather
  than changing what a server receives.
- **The version a reader is told to expect is the version that is built.** The README badge said `1.1.1` while the
  packages were `1.2.0-preview.1`, and the developer guide said `0.2.0` and ".NET 10" while the product ships on
  net10.0 and net11.0. The badge now comes from NuGet itself, so it cannot drift, and CI fails when the documented
  version and `Directory.Build.props` disagree.

### Added
- **`GenerateAuthInterceptors` generates an interceptor.** The option defaulted to `true` and nothing read it: only the
  auth metadata helpers were emitted, and a helper only works at a call site that remembers to pass its result - the
  credential goes missing on the one call that forgot it. A contract that declares a security scheme now also gets
  `{Service}AuthInterceptor`, a `Grpc.Core.Interceptors.Interceptor` that attaches the credential to every shape of
  call (unary, server streaming, client streaming, duplex and blocking unary), copies the caller's own metadata rather
  than replacing it, and sends the call unauthenticated when the credential factory returns nothing. The credential
  comes from a `Func<string?>` invoked per call, so a rotated token is picked up without rebuilding the interceptor,
  and two schemes that share a header produce one entry rather than two.
- **The proxy sample is built, and its generated code is inspected.** `samples/LegacyProxyExample` was in the
  repository but in no solution and in no CI job, so the one sample that exercises proxy mode - and the only sample
  whose contract declares a security scheme - had never been compiled. CI now builds it, emits the generated sources
  to disk, and fails on a compiler warning inside them and on a folded `!true` / `!false`, which is the shape the
  `CS0162` bug above had.
- **A NativeAOT sample publishes a 3.1 contract as a native image and runs it.** `samples/NativeAotExample` (in the
  solution and in CI) generates from an OpenAPI 3.1 document that uses the constructs the 3.0 reader cannot read - a
  `type` array, a `const`, `prefixItems`, `contentEncoding: base64`, a numeric `exclusiveMinimum`, a `$defs`
  reference, a `webhook` and a `jsonSchemaDialect` - publishes it with `PublishAot`, and then drives the generated
  `Grpc.Core` server and the generated client from one process: register, read back, list, retire, and a round trip
  through the 3.1-only properties, each asserted. It exits non-zero on the first failure, so the sample is a test.
  CI's `native-aot` job publishes `win-x64`, fails when a managed `NativeAotExample.dll` sits beside the native
  executable - the shape a publish that quietly fell back to IL leaves behind - and then runs the executable and
  requires exit `0` with `SMOKE TEST PASSED` in the output.
- **Every sample's descriptor is compiled by `protoc` in CI.** The descriptor is emitted as a string const that no
  compiler reads, so a `.proto` that names an undeclared type or omits an import builds green - which is exactly how
  the missing `google/protobuf/struct.proto` import above reached a consumer. `.github/scripts/check-protos.sh` runs
  the CLI over each sample's spec, writes the descriptor to its own temp directory, and compiles it with
  `protoc --descriptor_set_out`, failing on the first error; a missing CLI or include directory fails the step rather
  than skipping it. The check was planted with both defects (an unknown type, a missing import) and rejects each. A
  new `.gitattributes` pins `*.sh` to LF, because a shell script that reaches a runner with CRLF endings dies on
  `set -euo pipefail` before it checks anything.

## [1.2.0-preview.1] - 2026-09-19

### Added
- **A free-form object (`type: object` with `additionalProperties`, or any object that declares no properties) maps to
  `google.protobuf.Struct`.** This was the one gap that forced a contract to carry JSON as a string: a recorded payload
  said "any JSON object" and got back a placeholder message whose only member was `_HasValue`, which is not what the
  contract said and not something a consumer can use. It holds for an array element too (`repeated …Struct`), in the
  generated C# and in the descriptor. `Struct` is protobuf's own answer for "any JSON object", so a consumer receives a
  real value with a type it already has.

### Known limitations
- **No import is emitted for a well-known type.** A `.proto` that names `google.protobuf.Struct` (or `Timestamp`) without
  `import "google/protobuf/struct.proto";` does not compile. The gap predates this mapping - the descriptor emitter
  writes `syntax`, `package`, `option`, then declarations, and nothing anywhere emits an import - so it is recorded here
  rather than papered over by a test that would pass while the file is wrong. The generated C# is unaffected.
- **A free-form object is not mapped to a typed `map<…>`.** `additionalProperties: { type: string }` is a statement about
  a value type, and `Struct` is looser than that. `Struct` is chosen deliberately as the honest general answer until a
  contract needs the stricter mapping.

## [1.1.4-preview.1] - 2026-09-19

### Fixed
- **A colliding inline enumeration is named after its members instead of being refused.** `1.1.3-preview.1` refused the
  case with `SP2007`, which was the wrong call: a contract that already declares a one-member `state` (the answer to a
  purge) beside the artifact lifecycle's (`pending`, `committed`, `purged`) is a legitimate contract, and refusing it
  breaks working deployments to fix a bug that was latent in them. The first enumeration keeps the name its property
  implies; a second one with different members is registered as `{Name}{Members}`, which is deterministic, collision
  free while the members differ, and says what the type is. `SP2007` remains for the case where even that name is
  taken by a third member set, which is a contract that cannot be resolved mechanically.

## [1.1.3-preview.1] - 2026-09-19

### Fixed
- **An enumeration's identity is its name *and* its members.** An inline enumeration is named after the property that
  declares it, and the mapper kept one model per name — so a second `state` with different members silently inherited
  the first one's members. Found by consuming the package: an artifact lifecycle (`pending`, `committed`, `purged`) and
  a session lifecycle (`open`, `closed`, `expired`) both declare `state`, and the session's members landed nowhere.
  Nothing failed until a consumer referenced them, and then it failed inside generated source. Identical member sets
  stay one shared type, which is what a contract means when the same vocabulary appears in several schemas; different
  member sets under one name are refused with `SP2007`, which names both member sets and says what to do instead.

## [1.1.2-preview.1] - 2026-09-19

### Fixed
- **A document that fails to parse is refused with the reader's own complaint.** `SP1000` answered "missing
  info/title section" whenever the parsed document came back without an info section, and dropped the OpenAPI
  reader's own message on the floor. A document only reaches that state *because* the reader refused part of it,
  so the refusal now reports the first reader error and falls back to the old text only when the reader said
  nothing at all. The cost of the old behaviour is measured: a caller spent a long hunt through an eight-thousand
  line specification, reading the one section that was fine.

### Known limitations
- **A free-form object (`type: object` with `additionalProperties`) is still not mapped.** Such a property is
  dropped from the generated message without a diagnostic, so the consumer sees a compiler error in generated
  code rather than a refusal here. The protobuf answer is `google.protobuf.Struct`; until that lands, declare the
  field as `type: string` carrying JSON text — which is what the contract that found this does.

## [1.1.1] - 2026-09-13

### Fixed
- **The package now declares the dependency its own output needs.** The generated code registers the service
  with `IServiceCollection` by default, so a consumer needs
  `Microsoft.Extensions.DependencyInjection.Abstractions` in its compilation — and nothing declared it, because
  the generator itself does not use it. A consumer therefore compiled only when one of its other packages
  happened to bring it in transitively, which is exactly what made this survive: a probe that resolves floating
  package versions passes, and a consumer pinned to the versions this repository pins fails with `CS0234`.

### Added
- **CI consumes the packed package the way a stranger does, and the publish workflow refuses to push an
  artefact that fails that check.** This is the test that was missing rather than a bug in what was tested:
  the tests and samples here reference the generator as a *project*, with `OutputItemType="Analyzer"`, and
  NuGet's `analyzers/`-versus-`lib/` rule — the rule that decides whether a packaged generator runs at all —
  only exists on the package path. That is how `1.0.0` shipped a generator that never ran while every test in
  the repository was green. Both defects were found by consuming the package, and it is now a gate.


## [1.1.0] - 2026-09-13

The first release that works when it is referenced. `1.0.0` was published before the generator was placed
where the compiler looks for analyzers, so a `PackageReference` on it generated nothing; the fix went out as
`0.4.0-RC.1`, and a prerelease sorts *below* `1.0.0`, so no stable version contained it. This release is
that work as a stable one, on both supported runtimes, from `main`.

### Added
- **.NET 10 and .NET 11 from one package.** The generator is `netstandard2.0` — the TFM Roslyn loads
  analyzers on, so it runs in the compiler whatever the consumer targets — and it now ships with the
  helpers (`SharpPortico.Runtime`, one `lib/` folder per runtime) and the tool (`SharpPortico.Cli`, one
  `tools/` folder per runtime). The test suite runs on both frameworks, and both samples are built on both.
- **The generated contract is compiled in the test suite**, not only inspected. A text assertion cannot
  catch a contract that does not compile, which is a generator's most damaging failure: the consumer
  discovers it inside a generated file. The emitted sources are compiled against the framework and the
  packages they name — at the latest language version and at C# 14, which is what a .NET 10 consumer has.
- **ASP.NET Core hosting.** The generated server base carries
  `[BindServiceMethod(typeof({Service}), "BindService")]` and the contract a
  `BindService(ServiceBinderBase, {Service}Base)` overload, which is the shape grpc-dotnet's
  `BinderServiceModelProvider` looks for, so `MapGrpcService<T>` serves a SharpPortico contract next to
  another service. The `Grpc.Core` binder shape is unchanged.
- **`SharpPorticoServiceName` and `SharpPorticoNamespace` as MSBuild properties**, next to the per-file
  `SharpporticoServiceName` / `SharpporticoNamespace` metadata.
- **`SP2005` and `SP2006`** refuse a contract that cannot compile; **`SP1002`** reports an OpenAPI 3.1
  document being parsed as 3.0.

### Fixed
- **The generator is shipped where the compiler looks for it.** A `lib/` asset is never handed to the
  compiler as an analyzer, so the package generated nothing at all for a plain `PackageReference`; the
  generator now also ships in `analyzers/dotnet/cs`.
- **The configuration values reach the generator.** MSBuild surfaces a property or metadata to a generator
  only when it is declared compiler-visible, so the package now ships
  `build/SharpPortico.SourceGenerator.props`, which declares all four.
- **An unset configuration value no longer shadows a set one.** A declared metadata name is emitted on
  every item — empty when the item does not set it — so the per-file lookup succeeded with `""` and the
  project-wide properties were never read. Whitespace now counts as missing on both routes.
- **A message with two enum properties did not compile.** The deserialiser declares a local per enum field,
  and each `case` body was emitted without its own scope, so two enums in one message emitted the same
  local twice into one `switch` scope — `CS0128` in generated source, for a specification that maps
  cleanly and reports no diagnostics. Each case body now has its own scope, which is also what protoc
  emits.
- `Microsoft.Extensions.Caching.Memory` 8.0.0 → 8.0.1 (CVE-2024-43483).


## [0.4.0-RC.4] - 2026-09-13

### Fixed
- **A message with two enum properties did not compile.** The protobuf deserialiser declares a local per
  enum field, and each `case` body was emitted without its own scope, so two enums in one message emitted
  `var v` twice into the same `switch` scope — CS0128 (and CS0165 downstream) in generated source, for a
  specification that maps cleanly and reports no diagnostics. Each case body now has its own scope, which
  is also what protoc emits. A contract with several enum-typed properties is ordinary, so the failure
  looked like a typo in the consumer's code rather than a generator defect.

### Added
- **The generated contract is compiled in the test suite, not only inspected.** A text assertion cannot
  catch a contract that does not compile, which is a generator's most damaging failure: the consumer
  discovers it inside a generated file. `GeneratedCodeCompiler` compiles the emitted sources against the
  framework and the packages the output names, and `GeneratedCodeCompilationTests` runs it over the
  petstore contract and over a specification with two enum properties — the case above. The existing
  `Petstore_Generated_Code_Compiles_With_Real_References` now compiles instead of asserting the absence
  of diagnostics, which is what it always claimed to do.


## [0.4.0-RC.3] - 2026-09-13

### Fixed
- **An unset configuration value no longer shadows a set one.** Declaring a metadata name compiler-visible makes
  the compiler emit an entry for it on every item — with an *empty* value when the item does not set it — so the
  per-file lookup succeeded with `""` and the project-wide `SharpPorticoServiceName` / `SharpPorticoNamespace` were
  never read. A service was then named after an empty string: the generated file was `.g.cs`, its namespace the
  service's own name, and nothing the project configured had any effect. Whitespace now counts as missing on both
  routes.


## [0.4.0-RC.2] - 2026-09-13

### Added
- **`SharpPorticoServiceName` and `SharpPorticoNamespace` as project-wide MSBuild properties**, next to the
  per-file `SharpporticoServiceName` / `SharpporticoNamespace` metadata.

### Fixed
- **The service name and namespace can actually be configured now.** MSBuild hands a property or an item
  metadata to the compiler — and therefore to a source generator — only when it is declared compiler-visible,
  so neither the properties nor the per-file metadata ever reached the generator: a service was named after its
  specification's file name whatever the project said. The package now ships
  `build/SharpPortico.SourceGenerator.props`, which declares all four. 0.4.0-RC.1 added the property route on
  the generator side but shipped without the declaration, so nothing read it — the property would have
  appeared to work and done nothing.


## [0.4.0-RC.1] - 2026-09-13

### Added
- **ASP.NET Core hosting.** The generated server base carries
  `[BindServiceMethod(typeof({Service}), "BindService")]` and the contract a
  `BindService(ServiceBinderBase, {Service}Base)` overload, which is the shape grpc-dotnet's
  `BinderServiceModelProvider` looks for, so `MapGrpcService<T>` can serve a SharpPortico contract next to the
  existing `Grpc.Core` route. For a unary RPC the base also declares the RPC-named
  `{Rpc}({Request}, ServerCallContext)` that grpc-dotnet binds by; it forwards to the `{Rpc}Async` an
  implementation still overrides.
- **`SharpPorticoServiceName` and `SharpPorticoNamespace` MSBuild properties** — a spec declared with
  `<AdditionalFiles>` can now be named without per-file metadata, which not every SDK surfaces to analyzers.
- Diagnostics **SP1002** (an OpenAPI 3.1 document parsed as 3.0), **SP2005** (a message name produced twice) and
  **SP2006** (a property named like its schema).

### Fixed
- **The NuGet package now actually runs the generator.** A package's `lib/` assets are never handed to the
  compiler as analyzers — not even with `OutputItemType="Analyzer"` — so a plain
  `<PackageReference Include="SharpPortico.SourceGenerator" />` generated nothing at all. The generator now ships
  under `analyzers/dotnet/cs` as well as `lib/netstandard2.0`; a project uses one route or the other, never both.
- **An OpenAPI 3.1 document is parsed instead of refused.** `Microsoft.OpenApi` 1.6.x rejects `openapi: 3.1.0`
  outright ("OpenAPI specification version '3.1.0' is not supported") although the mapping covers 3.0 and 3.1
  alike. The declared version is rewritten to 3.0 before parsing, with SP1002 saying exactly what that means:
  everything the two versions share maps, 3.1-only keywords (`prefixItems`, a `type` array, `webhooks`, `$defs`)
  do not yet.
- **A contract that cannot compile is refused with a reason** (SP2005, SP2006) instead of being emitted and left
  for the consumer to diagnose from generated source.
- The large-spec fixture declared a path parameter its path did not contain; now that the driver surfaces real
  diagnostics, its `Assert.Empty(result.Diagnostics)` caught it.

### Security
- **`Microsoft.Extensions.Caching.Memory` 8.0.0 → 8.0.1**, clearing the high-severity advisory
  [CVE-2024-43483](https://github.com/advisories/GHSA-qj66-m88j-hmgj) that reached consumers through
  `SharpPortico.Runtime`.

### Changed
- The test driver reports the diagnostics the pipeline actually produced (its `RunResult.Diagnostics` used to be
  empty whatever happened) and adds a non-throwing `TryRun` for specifications that have to be refused.
- Samples declare `IsPackable=false`, so `dotnet pack` at the repository root no longer fails on a sample that
  has no README to pack.


## [0.2.0] - 2026-09-09

### Fixed
- **Code quality** — resolved all 89 open SonarCloud issues (including the 3 issues flagged on the PR review):
  - **S3776 ×9** — cognitive-complexity refactors across `MessageEmitter`, `ServiceEmitter`, `ProtoEmitter`, `ProxyEmitter`, `OpenApiParser`, `SchemaMapper` and `SharpPorticoGenerator`. Generated code output stays **byte-for-byte identical** (SHA-256 verified on all samples, incl. proxy mode).
  - **S2365 ×2** — `SchemaMapper.AllMessages` / `AllEnums` collection-copying properties converted to `GetAllMessages()` / `GetAllEnums()` methods.
  - **S1854 ×9** — removed dead `++paramIndex` / `++respIndex` assignments in the OpenAPI parser.
  - **S8970 ×20 / S8969 ×2 / S1125 ×2** — removed redundant null-forgiving operators and unnecessary boolean literals.
  - **S1172 ×6 / S107 / S1481 ×2 / S1905 ×3** — removed unused method parameters (incl. the 3 flagged on the PR), slimmer helper signatures (≤ 7 params), removed unused locals and redundant casts.
  - **S2325 ×8 / S3267 ×7 / S1192 ×7 / S6610 ×4 / S1066 ×2 / S2681 / S2589 / S127 / S125** — static members, LINQ loop simplifications, named constants, single-char comparisons, merged nested `if`s, inline `if` braces, duplicated condition, loop-counter hygiene and dead comments.

### Changed
- CLI `--out` argument parsing no longer mutates its loop counter.
- Named constants introduced for repeated literals (streaming keyword, `Google.Protobuf.ByteString`, `GeneratedCode` attribute, proxy `request.` prefix, `X-Api-Key` header, schema type names).

## [0.1.0] - 2026-08-23

### Added
- Initial release: OpenAPI 3.0/3.1 → gRPC + protobuf + C# 14 incremental source generator (net10, C# 14, NativeAOT-safe).
- Hand-written `IMessage<T>` protobuf messages (reflection-free), gRPC contract, server base, typed C# 14 client and DI extensions.
- gRPC → REST **proxy mode** — response cache with per-call bypass, ULID client-key validation, `IKeyProvider` (config / Key Vault / delegate / composite) and audit logging.
- `dotnet sharpportico` CLI preview/validation tool.
- Developer guide (`docs/SharpPortico.md`), samples (gRPC server, Minimal API, legacy proxy) and xunit test suite (snapshot, mapping, performance).

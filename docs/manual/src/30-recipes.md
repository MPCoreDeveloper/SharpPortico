# Recipes

Short, complete answers to the things people ask for after the five-minute path. Every block here is code that
exists in this repository and is exercised by a build, a test or a sample — the path is given with each recipe so you
can read the surrounding code rather than trust a snippet.

## 1. Compress what the proxy sends

The generated proxy calls `IRestClient` and never constructs one, so compression is a property of the transport the
host builds — and of the service it talks to. Turn it on at the transport:

```csharp
using var httpClient = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };

// compressRequests is the one switch that changes the bytes on the wire. Everything else about the proxy is
// the same code either way.
var rest = new HttpRestClient(httpClient, options.BaseUrl, compressRequests: true);
```

The legacy service then has to read gzip. On ASP.NET Core that is one line, and it is the *only* change on that
side:

```csharp
builder.Services.AddRequestDecompression();
…
app.UseRequestDecompression();
```

Two things are easy to get wrong, and both cost an afternoon:

- **`compressRequests` is not on `ProxyOptions`.** `ProxyOptions` is read by the generated proxy; the transport is
  built by the host. A switch on the options object that nothing reads would be the kind of configuration that
  silently does nothing.
- **The decompression middleware strips `Content-Encoding`.** A handler that asks the request for its encoding after
  `UseRequestDecompression()` always gets an empty string, which reads like "no compression happened". Capture the
  header in a middleware *before* the decompressor if you want to see it — which is what the sample does.

*In the repository:* `samples/LegacyProxyExample/Program.cs` (the whole round trip, printing the encoding it
received), and `tests/SharpPortico.Tests/HttpRestClientTests.cs` (the bytes on the wire, decompressed and compared
with the payload).

## 2. Fail a bad proxy configuration at startup

`AddSharpPorticoProxyCore` refuses a configuration that cannot work at registration, naming the property, instead of
letting the first proxied call report it from inside a request handler:

```csharp
var services = new ServiceCollection();

// Throws ArgumentException("… BaseUrl must be an absolute http or https URI, but is ''.") here, at startup.
services.AddSharpPorticoProxyCore(new ProxyOptions { BaseUrl = options.BaseUrl });
```

What it checks: `BaseUrl` is an absolute **http or https** URI, `ApiKeyHeaderName` / `ClientKeyHeaderName` /
`BypassCacheMetadataKey` are not blank, and `CacheTtl` is not negative. Each of those used to become a
`UriFormatException`, `FormatException` or `ArgumentOutOfRangeException` on the *first call* — with a stack trace that
named a request handler and not the setting.

The scheme is part of that rule because of Unix: a bare path such as `/pets` *is* an absolute URI there (it parses as
`file:///pets`), so a check for "absolute" alone accepted it on Linux and rejected it on Windows. CI found that on the
first run that reached Linux, which is why the test data now carries a path and a non-HTTP scheme rather than a
handful of empty strings.

*In the repository:* `tests/SharpPortico.Tests/ProxyRegistrationTests.cs` — one test per value, each asserting the
property name is in the message.

## 3. Compile the emission at the C# version your consumers pin

Generated code is a deliverable, and the language version it is read at is the consumer's choice. The repository
holds its own emission to both ends of that range:

```csharp
[Theory]
[InlineData(LanguageVersion.CSharp14)]   // the floor: what the emitted code is written in
[InlineData(LanguageVersion.CSharp15)]   // what a net11.0 project gets by default
public void The_Contract_Compiles_At_Every_Language_Version_A_Consumer_May_Pin(LanguageVersion languageVersion)
{
    var result = GeneratorTestDriver.Run(File.ReadAllText(PetstorePath), serviceName: "PetService");
    Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values, languageVersion));
}
```

If you generate code of your own, the same two-line theory is the cheapest guard there is: it catches a construct
that only the newer compiler accepts (which breaks half your consumers) and a construct the newer compiler rejects
(which nobody noticed because only the older one was tested).

*In the repository:* `tests/SharpPortico.Tests/GeneratedCodeCompilationTests.cs`.

## 4. Prove your runtime is AOT-safe before you publish

The native sample is the end-to-end proof, but it only runs in CI after a merge. The analyzers that produce the
`IL2026` and `IL3050` warnings ship in the SDK, so a library can turn them on for its own build:

```xml
<PropertyGroup>
  <!-- The AOT and trim analyzers now run on every build of this library, not only when an app publishes. -->
  <IsAotCompatible>true</IsAotCompatible>
</PropertyGroup>
```

A reflection call or a dynamic-code path then reports where it is written, in the pull request that introduces it:

```text
warning IL2026: Using member 'System.Text.Json.JsonSerializer.Serialize<TValue>(TValue, JsonSerializerOptions)'
which has 'RequiresUnreferencedCodeAttribute' can break functionality when trimming application code.
warning IL3050: … which has 'RequiresDynamicCodeAttribute' can break functionality when AOT compiling.
```

The same property marks the assembly as trimmable for the publishes that consume it. A clean build is the claim;
a planted reflection call is how you check that the claim is being enforced rather than merely stated.

*In the repository:* `src/SharpPortico.Runtime/SharpPortico.Runtime.csproj` (the property and its reason) and
`samples/NativeAotExample` (the publish that also runs the result).

## 5. Gate a build on the CLI's report

`sharpportico generate` writes the descriptor a build would embed and exits non-zero when the contract does not
map — so it is a check, not only a preview. The machine-readable form is one document on standard output and
nothing else, which is what a gate reads:

```bash
# Fails the job when the contract is refused, and leaves a report a later step can read.
dotnet sharpportico generate openapi/petstore.yaml --format json > petstore.report.json
```

The exit codes are the contract: `0` mapped, `1` refused, `2` a usage error (an unknown argument, a missing file, a
value that is not a format). Diagnostics go to standard error in the text mode and into the document in the JSON
mode, with the same ids and messages the compiler reports.

*In the repository:* `tests/SharpPortico.Tests/openapi/petstore.report.json` is the committed document that CI
regenerates on Linux and diffs byte for byte; `docs/reference.md` lists every exit code.

## 6. Read a 3.1 document that uses `$defs`

A 3.1 document maps as-is; when it uses `$defs`, the generator hoists those definitions into
`components/schemas` so every `$ref` into them resolves, and says so:

```text
warning SP1002: SharpPortico parsed 'fleet-3.1.yaml' as OpenAPI 3.0: the document is rewritten to the 3.0
equivalent before it is mapped, so each construct protobuf cannot carry is named - the declared version,
$defs references, webhooks, a type array, const, prefixItems, contentEncoding, a numeric exclusive bound
warning SP1003: SharpPortico mapped webhooks in 'fleet-3.1.yaml', but 1 webhook operation(s) were mapped to
RPCs; a webhook is a call the API makes to you, so a client method for one describes a payload and not a call
the server accepts
```

`SP1002` lists what was rewritten; `SP1003` says what the mapping does not carry over. Both are warnings on a
successful mapping, so a 3.1 contract builds — the two diagnostics are the record of what it cost.

*In the repository:* `samples/NativeAotExample/openapi/fleet-3.1.yaml` (the document these lines come from) and
`tests/SharpPortico.Tests/OpenApi31MappingTests.cs` (a test per construct).


# SharpPortico — Guide

**Version 2.1.1 · .NET 11 · C# 15 toolchain, C# 14-compatible output**

This guide shows how to use SharpPortico: from an OpenAPI document to a working gRPC service, a client and —
if you want one — a gateway that calls your existing REST API. Every example comes from this repository or was
run against this version; each one names the file it comes from.

> Reading this in the repository? The complete, in-depth manual is in [`docs/manual/src`](manual/src) and is
> published as a PDF by `python docs/manual/build-manual.py`. This guide is the practical route: start
> quickly, learn the main rules, and see many examples. For every member of the generated API,
> [`docs/reference.md`](reference.md) is the lookup page.
>
> This guide is also published as a PDF: [SharpPortico-Guide-2.1.1.pdf](SharpPortico-Guide-2.1.1.pdf), built
> from this file with `python docs/manual/build-manual.py --guide`.
>
> Nederlands nodig? Zie [HANDLEIDING.md](HANDLEIDING.md), ook als
> [PDF](SharpPortico-Handleiding-2.1.1.pdf). Deze gids en de Nederlandse handleiding worden gelijk
> gehouden: een wijziging in de één hoort in beide.

## Contents

1. [What SharpPortico does](#1-what-sharpportico-does)
2. [Installing](#2-installing)
3. [Quick start: petstore in five minutes](#3-quick-start-petstore-in-five-minutes)
4. [Declaring the contract](#4-declaring-the-contract)
5. [The mapping, with examples](#5-the-mapping-with-examples)
6. [The server](#6-the-server)
7. [The client](#7-the-client)
8. [Proxy mode: gRPC in front of a REST API](#8-proxy-mode-grpc-in-front-of-a-rest-api)
9. [The command line](#9-the-command-line)
10. [Diagnostics](#10-diagnostics)
11. [NativeAOT](#11-nativeaot)
12. [Recipes](#12-recipes)
13. [Symptoms and fixes](#13-symptoms-and-fixes)
14. [Where to read further](#14-where-to-read-further)

---

## 1. What SharpPortico does

SharpPortico is an **incremental source generator**. During your build it reads an OpenAPI 3.0 or 3.1
document (YAML or JSON) and writes C# into your compilation:

| What | Where it comes from |
| --- | --- |
| protobuf messages | every `components/schemas` entry and every request/response wrapper |
| protobuf enums | every OpenAPI `enum` |
| the service | `public static partial class {Service}` with `Method_…` descriptors and `BindService` |
| the server base | `abstract partial class {Service}Base` to inherit from |
| the client | `{Service}Client` (convenience) on top of `{Service}.{Service}Client` (low level) |
| DI | `ServiceCollectionExtensions.AddSharpPortico{Service}()` |
| auth | `{Service}Auth` and `{Service}AuthInterceptor`, when the document declares `securitySchemes` |
| the gateway | `{Service}Proxy : {Service}Base`, when `EnableProxyGeneration` is on |
| the descriptor | `{Service}Proto.Text`, the `.proto` text as a `const string` |

The generated messages are **hand-written implementations of `IMessage<T>`**: no reflection, no `Activator`,
no descriptor registry. That is what makes the product's three claims possible:

| Claim | How it is checked |
| --- | --- |
| reflection-free and NativeAOT-safe | `samples/NativeAotExample` is published as a native image and runs in CI to `SMOKE TEST PASSED`; `SharpPortico.Runtime` builds with the AOT/trim analyzers on |
| the descriptor is real protobuf | CI compiles every sample descriptor with `protoc` (`.github/scripts/check-protos.sh`) |
| the package works as installed | CI packs the `.nupkg`, consumes it from a throwaway project and runs the packed tool |

**What it does not do.** SharpPortico does not serve REST from the generated server (proxy mode is for that,
§8), does not validate credentials on the server side (§6), generates no health, reflection or metrics
service, and the CLI generates no C#. Also, in 2.1.1 an inline object under a property is named but not
emitted: declare such an object as a component and reference it with `$ref` (§5).

---

## 2. Installing

### 2.1 Requirements

- **.NET 11 SDK** — the product runs on `net11.0`. Check with:

```bash
dotnet --version
# 11.0.101
```

- A project that can compile the generated code: `Google.Protobuf` and a gRPC host or client (`Grpc.Core`,
  `Grpc.Net.Client`).

### 2.2 The packages

| Package | Needed for | Note |
| --- | --- | --- |
| `SharpPortico.SourceGenerator` | always | the generator; `PrivateAssets="all"` |
| `SharpPortico.Runtime` | proxy mode | `ProxyOptions`, `HttpRestClient`, cache, keys, audit |
| `SharpPortico.Cli` | the command line | a .NET tool, installed globally |

```xml
<ItemGroup>
  <PackageReference Include="SharpPortico.SourceGenerator" Version="2.1.1" PrivateAssets="all" />
  <PackageReference Include="Google.Protobuf" />
  <PackageReference Include="Grpc.Core" />
  <PackageReference Include="Grpc.Core.Api" />
  <PackageReference Include="Grpc.Net.Client" />
</ItemGroup>
```

The CLI is installed separately:

```bash
dotnet tool install -g SharpPortico.Cli --version 2.1.1
sharpportico --help
```

### 2.3 Making the spec visible

The generator reads the content from **`AdditionalFiles`**. A file that is not declared as an
`AdditionalFiles` item does not exist for the generator, even when it sits next to the project:

```xml
<ItemGroup>
  <AdditionalFiles Include="openapi/**/*.yaml" />
</ItemGroup>
```

### 2.4 Choosing the name

With no configuration the service is named after the file: `openapi/petstore.yaml` becomes `PetstoreService`,
with `PetstoreService` as the namespace and `petstoreservice` as the protobuf package.

**Route A — MSBuild properties** (works with the generator package alone):

```xml
<PropertyGroup>
  <SharpPorticoServiceName>PetService</SharpPorticoServiceName>
  <SharpPorticoNamespace>MyApp.Generated</SharpPorticoNamespace>
</PropertyGroup>
```

Per file also works, with metadata:

```xml
<AdditionalFiles Include="openapi/petstore.yaml"
                 SharpporticoServiceName="PetService"
                 SharpporticoNamespace="MyApp.Generated" />
```

**Route B — the assembly attribute** (needed for the mapping options, §4):

```csharp
using SharpPortico;

[assembly: OpenApiToGrpc(
    "openapi/petstore.yaml",
    "PetService",
    "MyApp.Generated")]
```

The attribute lives in `SharpPortico.Abstractions`. That assembly ships inside the generator package as an
analyzer assembly, not as a `lib` asset; the attribute route therefore needs a compile reference to it. In
this repository the samples use a `ProjectReference` (see
[`samples/MinimalApiExample/Properties/AssemblyInfo.cs`](../samples/MinimalApiExample/Properties/AssemblyInfo.cs)).
If you use only the NuGet package, route A is the route without an extra reference.

### 2.5 Checking that it works

```bash
dotnet build
```

Nothing appears on disk unless you ask for it; the generated syntax trees live in the compiler process. To
see them, build with:

```bash
dotnet build -p:EmitCompilerGeneratedFiles=true -p:CompilerGeneratedFilesOutputPath=obj/generated
```

You then get:

```text
obj/generated/SharpPortico.SourceGenerator/
  SharpPortico.Generator.SharpPorticoGenerator/
    petstore.g.cs        messages, service, server base, client, DI
    petstore.proto.cs    PetServiceProto.Text
```

The directory names are Roslyn's convention (`<generator assembly>/<generator type>`), not SharpPortico's. A
second build replaces the files rather than merging them: never edit them.

---

## 3. Quick start: petstore in five minutes

This is the example that lives in the repository as `samples/GrpcServerExample`, and it builds and runs in CI.
The console output below is the output of that run.

### 3.1 The contract

`openapi/petstore.yaml` — three operations, one schema, one inline enum:

```yaml
openapi: "3.0.3"
info:
  title: Petstore
  version: "1.0.0"
paths:
  /pets:
    get:
      operationId: listPets
      parameters:
        - name: limit
          in: query
          schema: { type: integer }
        - name: page
          in: query
          schema: { type: integer }
      responses:
        "200":
          description: paged pets
          content:
            application/json:
              schema:
                type: array
                items: { $ref: "#/components/schemas/Pet" }
    post:
      operationId: createPet
      requestBody:
        required: true
        content:
          application/json:
            schema: { $ref: "#/components/schemas/Pet" }
      responses:
        "201":
          description: created pet
          content:
            application/json:
              schema: { $ref: "#/components/schemas/Pet" }
  /pets/{petId}:
    get:
      operationId: getPet
      parameters:
        - name: petId
          in: path
          required: true
          schema: { type: integer, format: int64 }
      responses:
        "200":
          description: a pet
          content:
            application/json:
              schema: { $ref: "#/components/schemas/Pet" }
components:
  schemas:
    Pet:
      type: object
      properties:
        id: { type: integer, format: int64 }
        name: { type: string }
        status:
          type: string
          enum: [available, pending, sold]
```

### 3.2 Building

```bash
dotnet build
```

The build writes two syntax trees: `petstore.g.cs` (the types) and `petstore.proto.cs` (the descriptor as a
const). How to see them on disk is in §2.5.

The descriptor for this spec — generated here with
`sharpportico generate … --service-name PetService --namespace SharpPortico.Handleiding.Generated --out artifacts/manual-check` —
looks like this:

```protobuf
syntax = "proto3";

package sharpportico.handleiding.generated;

option csharp_namespace = "SharpPortico.Handleiding.Generated";

enum StatusEnum
{
    AVAILABLE = 0;
    PENDING = 1;
    SOLD = 2;
}

message Pet
{
    int64 id = 1;
    string name = 2;
    StatusEnum status = 3;
}

message ListPetsRequest
{
    int32 limit = 1;
    int32 page = 2;
}

message ListPetsResponse
{
    repeated Pet items = 1;
}

message CreatePetRequest
{
    Pet body = 1;
}

message CreatePetResponse
{
    Pet data = 1;
}

message GetPetRequest
{
    int64 pet_id = 1;
}

message GetPetResponse
{
    Pet data = 1;
}

service PetService
{
    rpc ListPets (ListPetsRequest) returns (ListPetsResponse);
    rpc CreatePet (CreatePetRequest) returns (CreatePetResponse);
    rpc GetPet (GetPetRequest) returns (GetPetResponse);
}
```

Two things stand out, and they are the mapping in miniature: `petId` with `format: int64` becomes
`int64 pet_id` (and `long PetId` in C#), and the array response becomes `repeated Pet items`.

### 3.3 The implementation

One class, overriding only the methods you care about. This is
[`samples/GrpcServerExample/Program.cs`](../samples/GrpcServerExample/Program.cs):

```csharp
using Grpc.Core;
using SharpPortico.Samples.Generated;

internal sealed class PetServiceImpl : PetServiceBase
{
    private readonly Dictionary<long, Pet> _pets = new();

    public PetServiceImpl()
    {
        _pets[1] = new Pet { Id = 1, Name = "Rex", Status = StatusEnum.Available };
        _pets[2] = new Pet { Id = 2, Name = "Milo", Status = StatusEnum.Pending };
    }

    public override Task<ListPetsResponse> ListPetsAsync(ListPetsRequest request, ServerCallContext context)
    {
        var page = request.Page <= 0 ? 1 : request.Page;
        var limit = request.Limit <= 0 ? 20 : request.Limit;
        var response = new ListPetsResponse();
        response.Items.Add(_pets.Values.OrderBy(p => p.Id).Skip((page - 1) * limit).Take(limit));
        return Task.FromResult(response);
    }

    public override Task<CreatePetResponse> CreatePetAsync(CreatePetRequest request, ServerCallContext context)
    {
        if (request.Body is null) throw new RpcException(new Status(StatusCode.InvalidArgument, "body required"));
        _pets[request.Body.Id] = request.Body;
        return Task.FromResult(new CreatePetResponse { Data = request.Body });
    }

    public override Task<GetPetResponse> GetPetAsync(GetPetRequest request, ServerCallContext context)
    {
        if (!_pets.TryGetValue(request.PetId, out var pet))
            throw new RpcException(new Status(StatusCode.NotFound, $"pet {request.PetId} not found"));
        return Task.FromResult(new GetPetResponse { Data = pet });
    }
}
```

Two details are the mapping in miniature:

- `GetPetRequest.PetId` is a `long`, because the parameter declares `format: int64`.
- `ListPetsResponse.Items` is a `RepeatedField<Pet>`, and `CreatePetRequest.Body` is a `Pet`: an array
  response becomes a repeated field on a wrapper, a `$ref` body becomes a field named `body`.

### 3.4 Hosting and calling

```csharp
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using SharpPortico.Samples.Generated;

const int Port = 50051;

var server = new Server
{
    Services = { PetService.BindService(new PetServiceImpl()) },
    Ports = { new ServerPort("localhost", Port, ServerCredentials.Insecure) }
};
server.Start();
Console.WriteLine($"gRPC server listening on {Port}");

using var channel = GrpcChannel.ForAddress($"http://localhost:{Port}");
var client = PetServiceClient.Create(channel);

var petResponse = await client.GetPetAsync(1);
Console.WriteLine($"GetPet(1) -> {petResponse.Data?.Name} (status {petResponse.Data?.Status})");

var created = await client.CreatePetAsync(new CreatePetRequest
{
    Body = new Pet { Id = 3, Name = "Luna", Status = StatusEnum.Sold }
});
Console.WriteLine($"CreatePet -> id={created.Data?.Id} {created.Data?.Name}");

var pets = await client.ListPetsAsync(new ListPetsRequest { Limit = 1, Page = 1 });
Console.WriteLine($"ListPets(limit=1, page=1) -> {pets.Items.Count} pet(s)");

var pet = petResponse.Data;
var roundTrip = Pet.Parser.ParseFrom(pet.ToByteArray());
Console.WriteLine($"Round-trip OK: name={roundTrip.Name}, status={roundTrip.Status}");

await server.ShutdownAsync();
```

### 3.5 The output

This run was produced with `dotnet run --project samples/GrpcServerExample`; this is the complete output:

```text
gRPC server listening on 50051
GetPet(1) -> Rex (status Available)
CreatePet -> id=3 Luna
ListPets(limit=1, page=1) -> 1 pet(s)
Round-trip OK: name=Rex, status=Available
```

`PetServiceClient.Create(channel)` is the convenience client: a `sealed partial class` deriving from the
nested `PetService.PetServiceClient`, adding `Task<T>` methods and overloads. The nested client remains
available when you need `AsyncUnaryCall<T>`, `CallOptions` or per-call headers (§7).

---

## 4. Declaring the contract

### 4.1 Two routes, one work item

A specification can arrive in one of two ways:

| Route | Where | Can set options? |
| --- | --- | --- |
| `AdditionalFiles` | `<AdditionalFiles Include="openapi/**/*.yaml" />` | no |
| attribute | `[assembly: OpenApiToGrpc("openapi/petstore.yaml", "PetService", "MyApp.Generated")]` | yes, as named arguments |

When both are present they are merged: attribute items first, and an `AdditionalFiles` item with the **same
file name** is dropped. The attribute route wins, which is exactly why the samples can declare both and still
generate once. Two `AdditionalFiles` with the same file name in different directories are not deduplicated;
they collide on the hint name and Roslyn fails the build.

The hint name is the file name without its extension (`petstore`). That is where the file names
`petstore.g.cs` and `petstore.proto.cs` come from. The service name is something else: it is derived from the
hint (or from your configuration).

### 4.2 Derived names

| Name | Derivation | Example for `openapi/petstore.yaml` |
| --- | --- | --- |
| service | file name, PascalCase, `Service` appended if not already present | `PetstoreService` |
| namespace | the service name, unless configured | `PetstoreService` |
| package | the namespace, lower-cased | `petstoreservice` |

The suffix is configurable with `ServiceNameSuffix` (default `"Service"`). The check is a simple `EndsWith`,
so `PetService` stays `PetService` rather than becoming `PetServiceService`.

### 4.3 All the options

Every option is a named argument on `[OpenApiToGrpc]`. The **read?** column says whether the generator
actually uses the value; a switch that does nothing is worse than no switch at all.

**Emission**

| Option | Default | Read? | Effect |
| --- | --- | --- | --- |
| `EmitProtoFile` | `true` | yes | `{hint}.proto.cs` with `{Service}Proto.Text` |
| `EmitClient` | `true` | yes | the convenience `{Service}Client`; the nested client always remains |
| `EmitServer` | `true` | yes | `{Service}Base`; turning it off alone does not work, because `BindService` references it |
| `EmitDependencyInjection` | `true` | yes | `AddSharpPortico{Service}()` |
| `EmitGeneratedCodeAttribute` | `true` | **no** | every generated type always carries `[GeneratedCode("SharpPortico", "2.1.1")]`; enums do not |
| `UseFileScopedNamespaces` | `true` | **no** | the output always uses a block-scoped namespace |

**Streaming and pagination**

| Option | Default | Read? | Effect |
| --- | --- | --- | --- |
| `RespectStreamingHints` | `true` | yes | honours `x-grpc-streaming` and the large-body heuristic |
| `LargePayloadStreamingThresholdBytes` | `1_000_000` | yes | a `POST` body at or above this estimate becomes client-streaming |
| `DetectPagination` | `true` | yes | recognises page and cursor parameters |
| `PaginationPageParameter` | `"page"` | yes | name treated as the page number |
| `PaginationLimitParameter` | `"limit"` | yes | name treated as the page size |
| `PaginationCursorParameter` | `"cursor"` | yes | cursor; makes the RPC server-streaming |
| `PaginationNextPageTokenParameter` | `"next_page_token"` | yes | token; makes the RPC server-streaming |

The comparison is against the **proto names** of the request fields, case-insensitively. A query parameter
`pageSize` therefore does not match `limit`; set `PaginationLimitParameter = "page_size"` if your contract uses
that spelling.

**Mapping and errors**

| Option | Default | Read? | Effect |
| --- | --- | --- | --- |
| `EmitDiagnosticsForUnmappableConstructs` | `true` | yes | reports `SP2000` for nullable arrays and elements |
| `EmitGoogleRpcStatusWrapper` | `true` | yes | without a success response, a `{Method}Error` message with `code` and `message` |
| `MapEnumsToProtobufEnums` | `true` | **no** | enums are always protobuf enums |
| `Default4xxStatus` / `Default5xxStatus` | `InvalidArgument` / `Internal` | **no** | the gateway table is fixed (§8) |
| `MessageNaming` / `MethodNaming` | `PascalCase` | **no** | naming is fixed by §5 |
| `StripApiVersionFromServiceName` | `true` | **no** | a `v1` segment is never stripped; name the service explicitly |

**Authentication, proxy and the rest**

| Option | Default | Read? | Effect |
| --- | --- | --- | --- |
| `GenerateAuthMetadataHelpers` | `true` | yes | `{Service}Auth` with `Create…Metadata` per security scheme |
| `GenerateAuthInterceptors` | `true` | yes | `{Service}AuthInterceptor` |
| `EnableProxyGeneration` | `false` | yes | `{Service}Proxy : {Service}Base` |
| `ProxyBaseUrl`, `ProxyApiKeyHeaderName`, `ProxyCacheTtlSeconds`, `ProxyBypassCacheMetadataKey`, `ProxyClientKeyHeaderName`, `ProxyClientKeyMode`, `ProxyAuditEnabled` | — | **no** | accepted, but the proxy reads the equivalent values from `ProxyOptions` at run time (§8) |

The auth options do nothing without `components.securitySchemes`; the proxy options do nothing without
`EnableProxyGeneration`.

### 4.4 An attribute with options

```csharp
using SharpPortico;

[assembly: OpenApiToGrpc(
    "openapi/petstore.yaml",
    "PetService",
    "MyApp.Generated",
    RespectStreamingHints = true,
    DetectPagination = true,
    PaginationLimitParameter = "limit",
    EmitDiagnosticsForUnmappableConstructs = true,
    GenerateAuthMetadataHelpers = true,
    GenerateAuthInterceptors = true,
    EnableProxyGeneration = true)]
```

The `AdditionalFiles` route uses fixed, sensible defaults: all four `Emit*` switches on, streaming and
pagination on, proxy off. `SharpPorticoOptions` exists as a class with the same properties, but the generator
does **not** read it: only the attribute's named arguments reach the pipeline.

---

## 5. The mapping, with examples

This section is the heart of the guide: what does an OpenAPI construct become in protobuf and C#? The rules
come from the manual (chapters 7–17); the examples are the fixtures in
[`docs/manual/fixtures`](manual/fixtures) and the samples.

### 5.1 Two names for every field

Every field has a C# name and a proto name:

| OpenAPI property | C# member | `.proto` field |
| --- | --- | --- |
| `petId` | `PetId` | `pet_id` |
| `x-rate-limit` | `XRateLimit` | `x_rate_limit` |
| `snake_case` | `SnakeCase` | `snake_case` |
| `2fa` | `N2fa` | `_2fa` |
| `status.code` | `StatusCode` | `status_code` |
| `URL` | `URL` | `u_r_l` |

The C# rule (`SanitizePascal`) keeps letters and digits, drops every other character and upper-cases the
character after a separator. An acronym survives: `URL` stays `URL`. The proto rule (`ToProtoName`)
lower-cases everything, turns `_ - . space :` into `_`, and inserts a `_` before an upper-case letter that
follows a lower-case one. That is why `URL` becomes `u_r_l`; if you want `url`, write `url`.

An RPC is named from `operationId`, through `SanitizePascal`:

| `operationId` | RPC |
| --- | --- |
| `listPets` | `ListPets` |
| `get-pet-by-id` | `GetPetById` |
| `Pets_Create` | `PetsCreate` |
| absent | `Op0POST` (index and verb) |

The wrappers are always `{Rpc}Request` and `{Rpc}Response`; an inline body becomes `{Rpc}Body`, an inline
response object `{Rpc}Data`, an inline array element `{Rpc}Item`, and the error wrapper `{Rpc}Error`. A
component keeps its name (`pet_summary` → `PetSummary`).

### 5.2 Scalars and formats

| OpenAPI `type` | `format` | Protobuf | C# |
| --- | --- | --- | --- |
| `string` | anything but `binary`/`byte` | `string` | `string` |
| `string` | `binary` | `bytes` | `ByteString` |
| `string` | `byte` | `bytes` | `ByteString` |
| `integer` | none | `int32` | `int` |
| `integer` | `int64` | `int64` | `long` |
| `integer` | anything else (`uint32`, `int16`, …) | `int32` | `int` |
| `number` | `float` | `float` | `float` |
| `number` | none, `double` or anything else | `double` | `double` |
| `boolean` | — | `bool` | `bool` |
| unknown or empty | — | `string` | `string` |

`date-time`, `uuid`, `date`, `email` and `uri` stay **string**. Protobuf has no such types, and the generator
does not guess: `date-time` can be RFC 3339, local time with an offset, or a date alone. Conversion to
`DateTimeOffset` or `Guid` belongs at the edge of your application.

A practical consequence: use `int64` for identifiers and counts that can grow. A `format: uint32` with values
above `2_147_483_647` overflows the generated `int`.

### 5.3 Objects, arrays and composition

An object with `properties` becomes a message with one field per property, in declaration order, numbered from
1.

```yaml
components:
  schemas:
    Pet:
      type: object
      properties:
        id: { type: integer, format: int64 }
        name: { type: string }
```

```protobuf
message Pet
{
    int64 id = 1;
    string name = 2;
}
```

- **Array** → `repeated`. An array response becomes `repeated Pet items`; an array property becomes a
  repeated field on the message.
- **`$ref` to an object** → a message field. **`$ref` to an enum** → an enum field.
- **Free-form object** (`type: object` without `properties`) → `google.protobuf.Struct`. There is no
  `map<string, T>`: even `additionalProperties: { type: integer }` becomes `Struct`.
- **Wildcard value** (`type: [object, array]`, or a tuple with different positional types) →
  `google.protobuf.Value`. `Struct` means "an object whose members I do not describe"; `Value` means "a value
  whose type I do not describe".
- **`allOf`** → members are merged, in order, followed by the schema's own `properties`. The mapper does not
  deduplicate: a property declared in two members appears twice. A component that is exactly one `$ref`
  becomes an **empty message**; proto3 has no type alias.
- **`oneOf` / `anyOf`** → flattened: one `string kind = 1` discriminator plus the fields of the first choice
  that declares properties. This is a loss too, and §5.8 says so.
- **An inline object under a property** is named but in 2.1.1 **not emitted**. Declare it as a component and
  use `$ref`. An inline object as a request body or response is fine: it becomes `body` or `data`.

### 5.4 Enums

```yaml
Pet:
  type: object
  properties:
    status:
      type: string
      enum: [available, pending, sold]
```

```protobuf
enum StatusEnum
{
    AVAILABLE = 0;
    PENDING = 1;
    SOLD = 2;
}
```

The rules:

1. An enum declared as a component keeps its name (`WidgetKind`).
2. An inline enum is named after the property plus `Enum` (`status` → `StatusEnum`).
3. C# members are PascalCase (`Available`), proto members upper-case with underscores (`AVAILABLE`).
4. String members are numbered from 0 in declaration order; numeric members keep their number (`1` → `N1`).

Two inline enums with the same name and the same members are one type and are shared. If the members differ,
the mapper tries a derived name (`StatePurged`); if that is not free, the document is refused (`SP2007`). A
numeric enum that starts at 1 compiles in C# but `protoc` rejects it: proto3 requires a zero value. Add a `0`
member if the descriptor has to compile.

### 5.5 Requests, responses and bodies

A request message contains, in this order:

1. one field per path, query and header parameter, in declaration order;
2. the request body as `body`, if there is one.

The location of a parameter (`path`, `query`, `header`, `cookie`) does not change the type and is not kept in
the descriptor. `required: true` adds no validation: a missing parameter reads as its default value.

The response depends on the success response — the first of `200`, `201`, `204` or `default`:

| Success response | Response message |
| --- | --- |
| `$ref` schema | `{ Pet data = 1; }` |
| inline object | `{ {Rpc}Data data = 1; }` |
| array | `{ repeated Pet items = 1; }` |
| `application/octet-stream` | `{ bytes body = 1; }` |
| no content | `{ bool has_value = 1; }` |
| no success response at all | `{ {Rpc}Error error = 1; }` |

A `204` is a valid response and produces `has_value`; it is not an error. A request with no parameters and no
body also gets `bool has_value = 1`, so the message is not empty.

A `required: true` body does not make the field mandatory: a message field is always optional on the wire. The
server sees `null` when nothing was sent, and that is the check `PetServiceImpl` performs:

```csharp
if (request.Body is null) throw new RpcException(new Status(StatusCode.InvalidArgument, "body required"));
```

### 5.6 Presence: `nullable` becomes `optional`

A scalar with `nullable: true` (or, in 3.1, a type array `[string, "null"]`) becomes a proto3 `optional` field
with `Has…`/`Clear…` members. That keeps "never sent" and "set to the default" different answers:

```yaml
callsign: { type: [string, "null"] }
```

```csharp
public bool HasCallsign => _has_Callsign;

public void ClearCallsign()
{
    _has_Callsign = false;
    _field_Callsign = null;
}

public string Callsign
{
    get { return _field_Callsign ?? string.Empty; }
    set { _field_Callsign = value; _has_Callsign = true; }
}
```

This is the generated shape from `samples/NativeAotExample` (`fleet-3.1.g.cs`). A few consequences:

```csharp
var absent = new Vehicle();
var set = new Vehicle { Callsign = "" };

absent.HasCallsign;      // false
set.HasCallsign;         // true - even for an empty string
absent.Equals(set);      // false - same value, different field
set.Clone().HasCallsign; // true  - Clone copies presence
```

The rule applies to singular scalars, enums and `bytes`. A **message field** does not need those members (and
does not get them): a message is already absent until you set it. A **repeated** field cannot carry it: a
sequence has no "not set" state. Such a contract is still mapped, and the loss is reported as `SP2000`.

### 5.7 RPC kinds and pagination

Every operation becomes one RPC; no HTTP verb is skipped.

| Kind | `.proto` | Trigger |
| --- | --- | --- |
| unary | `rpc X (Req) returns (Resp);` | default |
| server-streaming | `rpc X (Req) returns (stream Resp);` | `x-grpc-streaming: server`, or a cursor/next-token parameter |
| client-streaming | `rpc X (stream Req) returns (Resp);` | `x-grpc-streaming: client`, or a large `POST` body |
| bidirectional | `rpc X (stream Req) returns (stream Resp);` | `x-grpc-streaming: bidi` |

The hint sits on the operation and is compared case-sensitively; anything other than `client`, `server` or
`bidi` makes the RPC unary. `RespectStreamingHints = false` ignores the hint entirely.

```yaml
post:
  operationId: uploadReadings
  x-grpc-streaming: client
```

The large-body heuristic is deliberately crude: with `RespectStreamingHints` on and no explicit hint, a `POST`
whose body is estimated at or above `LargePayloadStreamingThresholdBytes` (default 1 MB) becomes
client-streaming. An object body counts 64 bytes per property, anything else 256 bytes. Only `POST` takes part;
a large `PUT` or `PATCH` stays unary.

Pagination sometimes changes the kind. `DetectPagination` looks at the **proto names** of the request fields:

| Fields | Result |
| --- | --- |
| `page` and/or `limit` | `HasPagination = true`; the kind stays unary |
| `cursor` or `next_page_token` | `HasPagination = true`; the kind becomes server-streaming, unless there is an explicit hint |
| none | nothing |

Pagination adds no fields and generates no loop: it marks the RPC and may change its kind. To keep a
cursor-based API unary, set `x-grpc-streaming: unary`.

### 5.8 OpenAPI 3.1

A 3.1 document is rewritten to the 3.0 equivalent before it is mapped. That is not silent: the build reports
`SP1002` and names, per construct, what protobuf cannot carry (`SP1003`). The fixture
`samples/NativeAotExample/openapi/fleet-3.1.yaml` uses all of them:

| 3.1 construct | Example | Becomes |
| --- | --- | --- |
| type array with `null` | `callsign: { type: [string, "null"] }` | `optional string` + `HasCallsign`/`ClearCallsign` |
| `const` | `kind: { const: truck }` | `KindEnum` with one member `Truck` |
| multi-type union | `telemetry: { type: [object, array] }` | `google.protobuf.Value` |
| tuple | `bounds: { prefixItems: [string, integer] }` | `repeated google.protobuf.Value` |
| `contentEncoding` | `manifest: { contentEncoding: base64 }` | `bytes` (`ByteString`) |
| `$defs` | `$ref: "#/$defs/ServiceWindow"` | the `ServiceWindow` message, hoisted into `components/schemas` |
| `webhooks` | `vehicleRetired.post` | an ordinary RPC `OnVehicleRetired` |
| `exclusiveMinimum` | `modelYear: { exclusiveMinimum: 0 }` | `int` — the bound is not preserved as a type |

The build of that sample reports (paths shortened):

```text
warning SP1002: SharpPortico parsed 'openapi/fleet-3.1.yaml' as OpenAPI 3.0: the document is rewritten to
the 3.0 equivalent before it is mapped, so each construct protobuf cannot carry is named - the declared
version, $defs references, webhooks, a type array, const, prefixItems, contentEncoding, a numeric exclusive
bound
warning SP1003: SharpPortico mapped jsonSchemaDialect in 'openapi/fleet-3.1.yaml', but the document declares
the dialect 'https://json-schema.org/draft/2020-12/schema' and the mapping reads 3.0 keywords, so the
dialect's own semantics are not honoured
warning SP1003: SharpPortico mapped webhooks in 'openapi/fleet-3.1.yaml', but 1 webhook operation(s) were
mapped to RPCs; a webhook is a call the API makes to you, so a client method for one describes a payload and
not a call the server accepts
warning SP1003: SharpPortico mapped the type array at components/schemas/Vehicle/properties/telemetry in
'openapi/fleet-3.1.yaml', but a value that is any one of {object, array} has no protobuf equivalent, so it
maps to google.protobuf.Value
warning SP1003: SharpPortico mapped the tuple at components/schemas/Vehicle/properties/bounds in
'openapi/fleet-3.1.yaml', but a JSON Schema tuple's fixed length and per-position types have no protobuf
equivalent, so it maps to a repeated field
```

These are **warnings on a successful mapping**: the contract builds, and the diagnostics are the record of what
the mapping widened. `SP1002` and `SP1003` cannot be silenced by an option; only `SP2000` falls under
`EmitDiagnosticsForUnmappableConstructs = false`.

### 5.9 What does not come across

The boundary between an HTTP contract and a protobuf contract is real. These things are **not** in the
descriptor or the generated types:

| HTTP/OpenAPI | In the generated world |
| --- | --- |
| HTTP method and path | not present; the CLI and the proxy keep them on the RPC model |
| status codes | not present; failures become `RpcException`, the mapping exists only in the gateway |
| `format: date-time`, `uuid`, `email` | ordinary `string`; no `Timestamp` or `Guid` |
| `map<string, T>` | `google.protobuf.Struct` |
| inline object under a property | named but not emitted in 2.1.1; use `$ref` |
| `oneOf`/`anyOf` | flattened with a `string kind` discriminator |
| `allOf` with a duplicate property | two fields, no deduplication; an alias of one `$ref` becomes an empty message |
| nullable array or element | `repeated`, and the loss is `SP2000` |
| `description`, `example`, `default` | not in the descriptor |
| `required`, `minimum`, `maximum`, `pattern` | no validation in the generated code |
| media types | only the first one with a schema; `application/octet-stream` gets special treatment |
| headers and cookies | ordinary request fields, without their HTTP meaning |

That is not a list to work around; it is the reason proxy mode exists (§8). For more detail: manual chapter
17 and [`docs/presence.md`](presence.md).

---

## 6. The server

### 6.1 The contract class

`PetService` is a `static partial class` holding everything that describes the service. This is the generated
shape (version 2.1.1, namespace from the sample):

```csharp
public const string ServiceFullName = "sharpportico.samples.minimalapi.generated.PetService";

public static readonly Grpc.Core.Method<ListPetsRequest, ListPetsResponse> Method_ListPets =
    new(Grpc.Core.MethodType.Unary, ServiceFullName, "ListPets",
        MarshallerFor<ListPetsRequest>(), MarshallerFor<ListPetsResponse>());

public static ServerServiceDefinition BindService(PetServiceBase serviceBase) { … }

public static void BindService(ServiceBinderBase serviceBinder, PetServiceBase serviceImpl) { … }
```

The method name in the descriptor is the RPC name (`ListPets`), not the C# method name. The service name is
`{package}.{Service}`. Both are visible to a gRPC caller.

The marshallers are built with `Grpc.Core.Marshallers.Create` from a serialize and a deserialize delegate:
writing through `CodedOutputStream`, reading through `CodedInputStream`. No reflection, no descriptor. Each
method descriptor is `static readonly`, so the marshaller pair is created once per RPC.

Two `BindService` overloads, because there are two hosts:

| Overload | Used by |
| --- | --- |
| `BindService(PetServiceBase)` → `ServerServiceDefinition` | `Grpc.Core.Server` |
| `BindService(ServiceBinderBase, PetServiceBase)` → `void` | `MapGrpcService` from grpc-dotnet |

The base class carries `[BindServiceMethod(typeof(PetService), "BindService")]`; that is how grpc-dotnet finds
the second overload. The first is what a `Grpc.Core` host calls:

```csharp
var server = new Server
{
    Services = { PetService.BindService(new PetServiceImpl()) },
    Ports = { new ServerPort("localhost", 50051, ServerCredentials.Insecure) }
};
server.Start();
```

### 6.2 The base class

`PetServiceBase` is abstract and has one virtual per RPC, in the shape its kind requires:

| Kind | Member to override | Default |
| --- | --- | --- |
| unary | `Task<Resp> XAsync(Req request, ServerCallContext context)` | throws `Unimplemented` |
| server-streaming | `Task X(Req request, IServerStreamWriter<Resp> stream, ServerCallContext context)` | completes |
| client-streaming | `Task<Resp> X(IAsyncStreamReader<Req> stream, ServerCallContext context)` | throws `Unimplemented` |
| bidi | `Task X(IAsyncStreamReader<Req> in, IServerStreamWriter<Resp> out, ServerCallContext context)` | completes |

For unary there are two forwarding members: `XHandler` (for the `Grpc.Core` binding) and `X` (for grpc-dotnet,
which binds by the RPC's own name). Both call `XAsync`, so overriding `XAsync` is enough. If you override `X`
instead of `XAsync`, the `Grpc.Core` route bypasses it.

The defaults differ on purpose. An unimplemented unary RPC should fail loudly, because the caller expects an
answer. An unimplemented stream may end cleanly, because an empty stream is a valid answer.

### 6.3 Errors and the call context

A handler reports a failure with `RpcException` and a `Status`:

```csharp
if (!_pets.TryGetValue(request.PetId, out var pet))
    throw new RpcException(new Status(StatusCode.NotFound, $"pet {request.PetId} not found"));
```

That is the only error channel: there is no error return and no error field on a response. Common codes are
`InvalidArgument`, `NotFound`, `PermissionDenied`, `FailedPrecondition` and `Internal`. The HTTP status from the
OpenAPI document does not choose one for you; the reverse mapping exists only in the gateway (§8).

`ServerCallContext` gives you:

- `CancellationToken` — cancelled on client cancel or deadline; pass it to your I/O;
- `RequestHeaders` and `ResponseTrailers` — the gRPC metadata, including auth headers;
- `Peer`, `Host`, `Method` and `Deadline` — transport information;
- `WriteResponseHeadersAsync` — for server-streaming that wants to send metadata before the first message.

### 6.4 Hosting on ASP.NET Core

```csharp
builder.Services.AddGrpc();
builder.Services.AddScoped<PetServiceBase, PetServiceImpl>();

var app = builder.Build();
app.MapGrpcService<PetServiceBase>();
```

`AddGrpc` supplies the HTTP/2 endpoint and the marshallers; the generated binder supplies the methods. DI for
the implementation arrives through its constructor, because grpc-dotnet resolves the service per call from the
request scope.

The generated `AddSharpPorticoPetService()` is **client-only**: it registers a singleton `PetServiceClient`
over a `GrpcChannel` that you have already registered.

```csharp
builder.Services.AddSingleton(GrpcChannel.ForAddress("https://localhost:5001"));
builder.Services.AddSharpPorticoPetService();
```

There is no server registration, and rightly so: the server type is your implementation, not a generated one.
An `AddSharpPortico…` that guessed a lifetime for `PetServiceImpl` would be wrong for half its users.

### 6.5 Threading and lifetime

A handler may be called concurrently. The base class and the generated messages hold no state, so concurrency
is entirely your implementation's concern. The sample uses a `Dictionary<long, Pet>` without a lock: fine for
one client, wrong for a server. In real code use a concurrent collection or a lock, and do not store a scoped
service in a singleton.

Server-streaming and bidi handlers live as long as the stream does. Make them observe
`context.CancellationToken`, or a loop keeps writing to a dead stream until the next write fails.

### 6.6 What the server does not have

- **No HTTP transcoding.** `MapGrpcService` serves gRPC (and gRPC-Web if you configure it), not REST. The
  OpenAPI paths are not routes on this server; proxy mode (§8) is for that.
- **No authorization policy.** The auth helpers generate metadata and a client interceptor; the server reads
  headers and decides.
- **No health, reflection or metrics service.** Add `Grpc.HealthCheck`, `Grpc.AspNetCore.Server.Reflection`
  (which cannot work without descriptors) or OpenTelemetry yourself.
- **No interceptors.** You register a server interceptor with the host; the generated binder does not stand in
  the way.

---

## 7. The client

### 7.1 Two clients, one descriptor

Every service gets two client types in the same file:

- `PetService.PetServiceClient` — the low level, as `protoc` would generate it;
- `PetServiceClient` — the convenience variant that derives from it.

```csharp
using var channel = GrpcChannel.ForAddress("http://localhost:50051");
var client = PetServiceClient.Create(channel);

var pet = await client.GetPetAsync(1);          // long -> GetPetResponse
var data = await client.GetPetDataAsync(1);     // long -> Pet
```

`Create` has two overloads: one for `GrpcChannel` and one for `ChannelBase`. The second throws
`NotSupportedException` unless the argument is a `GrpcChannel`, because the generated constructors need one. A
test that wants a `CallInvoker` therefore does not go through `Create`.

### 7.2 Convenience client overloads

For each unary RPC the client generates up to four overloads:

| Condition | Overload |
| --- | --- |
| always | `Task<Resp> XAsync(Req request, Metadata? headers = null, CancellationToken ct = default)` |
| request has exactly one field | `Task<Resp> XAsync(T value, CancellationToken ct = default)` |
| response has exactly one field | `Task<T> X{Field}Async(Req request, CancellationToken ct = default)` |
| both | `Task<T> X{Field}Async(T value, CancellationToken ct = default)` |

"Exactly one field" excludes the synthetic `has_value`. The parameter name is the field name with a lower-case
first letter (`PetId` → `petId`), and the response overload is named after the RPC plus the field
(`GetPetDataAsync`), not a generic `GetAsync`. A repeated response field counts as one field: you get the whole
`RepeatedField<T>`, not one element.

For the petstore these are the generated overloads (verified in `petstore.g.cs`):

```csharp
Task<GetPetResponse> GetPetAsync(long petId, CancellationToken ct = default);
Task<Pet> GetPetDataAsync(long petId, CancellationToken ct = default);
Task<CreatePetResponse> CreatePetAsync(Pet body, CancellationToken ct = default);
Task<Pet> CreatePetDataAsync(Pet body, CancellationToken ct = default);
Task<RepeatedField<Pet>> ListPetsItemsAsync(ListPetsRequest request, CancellationToken ct = default);
```

The `headers` parameter is per-call metadata. It is also the only way to bypass the proxy's response cache for
one call (§8), which is why it appears on the request-object overload and not only in `CallOptions`.

### 7.3 The low level: deadlines, `CallOptions`, streams

The nested client has a pair of overloads per RPC: one that builds `CallOptions` from named arguments, and one
that takes `CallOptions` whole.

```csharp
public virtual AsyncUnaryCall<ListPetsResponse> ListPetsAsync(
    ListPetsRequest request, Metadata? headers = null, DateTime? deadline = null,
    CancellationToken cancellationToken = default)
    => ListPetsAsync(request, new CallOptions(headers, deadline, cancellationToken));
```

Use the `CallOptions` overload when a deadline, `WriteOptions` or per-call credentials must be precise. The
convenience client sets **no deadline** and its overloads take none; a call without a deadline waits until the
transport gives up. For user-facing calls that is almost never what you want:

```csharp
var lowLevel = new PetService.PetServiceClient(channel);
var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(5));
var response = await lowLevel.ListPetsAsync(new ListPetsRequest(), options);
```

Streaming has the usual shapes:

| Kind | Call type | Method |
| --- | --- | --- |
| unary | `AsyncUnaryCall<Resp>` | `XAsync(Req, …)` |
| server-streaming | `AsyncServerStreamingCall<Resp>` | `X(Req, …)` |
| client-streaming | `AsyncClientStreamingCall<Req, Resp>` | `X(…)` |
| bidi | `AsyncDuplexStreamingCall<Req, Resp>` | `X(…)` |

Only unary has `Async` in its name. The convenience client adds an `XStream(…)` per streaming RPC that returns
the same call object, so one client type covers every kind:

```csharp
var call = client.ListEventsStream(new ListEventsRequest());
await foreach (var page in call.ResponseStream.ReadAllAsync())
{
    // one response message per iteration
}
```

### 7.4 The channel is yours

Nothing in the generated client chooses an address: the `servers` section is ignored and there is no default
endpoint. The channel is where transport decisions live:

```csharp
using var channel = GrpcChannel.ForAddress("https://api.example.com", new GrpcChannelOptions
{
    MaxReceiveMessageSize = 16 * 1024 * 1024,
    MaxSendMessageSize = 16 * 1024 * 1024,
    HttpHandler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true }
});
```

A `GrpcChannel` is thread-safe, long-lived and expensive to build: one per process or per target, shared. The
client is stateless apart from its `CallInvoker`, so one instance per channel is enough.

### 7.5 DI

```csharp
builder.Services.AddSingleton(GrpcChannel.ForAddress("https://localhost:5001"));
builder.Services.AddSharpPorticoPetService();
```

The extension registers one singleton `PetServiceClient` over the registered `GrpcChannel`. If you register no
channel, resolution fails with the standard DI error — on purpose: the generator chooses no address.

### 7.6 Authentication

When the document declares `components.securitySchemes`, SharpPortico generates two things:

```csharp
public static class PetServiceAuth
{
    public static Metadata CreateBearerTokenMetadata(string token)
        => new() { { "authorization", $"Bearer {token}" } };

    public static Metadata CreateApiKeyMetadata(string key)
        => new() { { "x-api-key", key } };
}
```

and an interceptor that attaches the credential to every call:

```csharp
var invoker = channel.Intercept(new PetServiceAuthInterceptor(() => tokenProvider.GetToken()));
var client = new PetService.PetServiceClient(invoker);
```

The factory is a `Func<string?>` so a rotated token is picked up on the next call; `null` or `""` sends the
call unauthenticated. The interceptor copies existing metadata and adds the scheme entries; it does not
overwrite an existing `authorization` but adds a second one, which servers usually reject. Give such a call its
credential through the helper instead.

The limits, stated plainly:

- **One credential for all schemes.** The factory returns one string, and the interceptor adds it under every
  scheme key. A contract that combines a bearer token and an API key cannot send two different values through
  the interceptor; the helpers can (one call per scheme).
- **Query API keys are misnamed in the helper.** For `in: query` the interceptor uses the query parameter name;
  `CreateApiKeyMetadata` always emits `x-api-key`. Treat the helper as header-only.
- **Two schemes of one kind collide.** The helper name is fixed per kind, so two `apiKey` schemes emit
  `CreateApiKeyMetadata` twice and the file does not compile.
- **Basic is not supported.** It becomes an `Unknown` scheme with a metadata entry keyed by the scheme name,
  which is not what an HTTP Basic server expects.
- **Nothing is refreshed or validated.** OAuth2 flows, token endpoints and scopes are documentation. The
  application owns acquisition and renewal; the generator only formats what it is given. On the server side
  there is no filter or policy.

For more than one bearer token or one API key, the generated auth is a starting point, not a solution. The
honest route is then `GenerateAuthInterceptors = false` and one interceptor of your own that knows the real
credential rules.

---

## 8. Proxy mode: gRPC in front of a REST API

Proxy mode generates `{Service}Proxy : {Service}Base`: a gRPC service that answers every unary call by calling
the REST service the OpenAPI document describes. It is the only generated type that makes an HTTP request, and
the only one whose behaviour depends on run-time options.

> For the adoption view — the topology, and what you can do **without changing the legacy service** (and where
> that promise runs out) — see [proxy-gateway.md](proxy-gateway.md).

### 8.1 Enabling it

`EnableProxyGeneration` (default `false`) adds the proxy class. You need `SharpPortico.Runtime` for
`ProxyOptions`, `IRestClient`, the cache, the key provider and the error mapper.

```csharp
[assembly: OpenApiToGrpc(
    "openapi/petstore.yaml",
    "PetService",
    "SharpPortico.Samples.LegacyProxy.Generated",
    EnableProxyGeneration = true,
    ProxyBaseUrl = "http://localhost:5099",
    ProxyApiKeyHeaderName = "X-Api-Key",
    ProxyCacheTtlSeconds = 60,
    ProxyClientKeyMode = ClientKeyMode.None,
    ProxyAuditEnabled = true)]
```

Only `EnableProxyGeneration` changes what the build emits. The other proxy properties are accepted but not read
by the emitter; the proxy reads the equivalent values from `ProxyOptions` at run time. `ProxyAuditEnabled` in
particular is **not** a switch: auditing happens when you pass an `IProxyAuditLogger`.

### 8.2 The object graph

Nothing is registered automatically; the host builds the graph. This is
[`samples/LegacyProxyExample/Program.cs`](../samples/LegacyProxyExample/Program.cs); the constants `LegacyKey`,
`LegacyApiKeyHeader` and `LegacyRestPort` come from that same file:

```csharp
var services = new ServiceCollection();
services.AddMemoryCache();
services.AddSingleton<IKeyProvider>(_ => new DelegateKeyProvider(_ => LegacyKey));
services.AddSingleton<IProxyCache, MemoryProxyCache>();
services.AddSingleton<IProxyAuditLogger>(_ => new NullAuditLogger());
using var provider = services.BuildServiceProvider();

var options = new ProxyOptions
{
    BaseUrl = $"http://localhost:{LegacyRestPort}",
    ApiKeyHeaderName = LegacyApiKeyHeader,
    CacheTtl = TimeSpan.FromSeconds(60),
    CacheReadsOnly = true,
    ClientKeyMode = ClientKeyMode.None
};

using var httpClient = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
var rest = new HttpRestClient(httpClient, options.BaseUrl, compressRequests: true);
var proxy = new PetServiceProxy(options, rest,
    cache: provider.GetRequiredService<IProxyCache>(),
    keys: provider.GetRequiredService<IKeyProvider>(),
    audit: provider.GetRequiredService<IProxyAuditLogger>());

var server = new Server
{
    Services = { PetService.BindService(proxy) },
    Ports = { new ServerPort("localhost", GrpcPort, ServerCredentials.Insecure) }
};
server.Start();
```

The generated constructor is (verified):

```csharp
public PetServiceProxy(
    SharpPortico.Proxy.ProxyOptions options,
    SharpPortico.Proxy.IRestClient rest,
    SharpPortico.Proxy.IProxyCache? cache = null,
    SharpPortico.Proxy.IKeyProvider? keys = null,
    SharpPortico.Proxy.IClientKeyValidator? validator = null,
    SharpPortico.Proxy.IProxyAuditLogger? audit = null)
```

`ProxyOptions.BaseUrl` is **not** read by the proxy: the address lives in the `HttpRestClient` constructor,
which is why the sample passes the same string twice. Treat `BaseUrl` as documentation on the options object,
not as the switch that moves the gateway.

`HttpRestClient` has one extra optional parameter: `compressRequests`. When on, the request body is
gzip-compressed and the request carries `Content-Encoding: gzip`. It is off by default, because whether the
legacy service reads compressed bodies is a property of that service.

`AddSharpPorticoProxyCore(options)` registers an `IHttpClientFactory`, an `IMemoryCache`, the options, a
config-backed `IKeyProvider`, the default cache and the audit logger. It does **not** register the proxy or
`IRestClient`; those are yours.

### 8.3 The cache

The cache is keyed on `{Service}/{Rpc}/{path}` plus every query entry in insertion order. It stores the raw
response bytes and returns them without calling the legacy service. Only `GET`-shaped RPCs are cached;
`CacheReadsOnly` sits on the options object but is not consulted, so `false` does not enable write caching.

A call bypasses the cache with the metadata entry `x-portico-bypass-cache: true`:

```csharp
var headers = new Metadata { { "x-portico-bypass-cache", "true" } };
await client.GetPetAsync(new GetPetRequest { PetId = 1 }, headers);
```

There is no invalidation on writes, no variation per client, no `Vary` and no negative caching. A write leaves
cached reads stale until the TTL expires. With more than trivial write traffic, install `NullProxyCache` or keep
the TTL short.

The demo output of `samples/LegacyProxyExample` (verified) shows the cache hit and the bypass:

```text
gRPC server listening on 50053
GetPet(1) -> Rex (REST calls so far: 2)
GetPet(1) cached -> Rex (REST calls so far: 2)
GetPet(1) bypass -> Rex (REST calls so far: 3)
ListPets -> 2 pets (REST calls so far: 4)
[legacy] POST /pets arrived with Content-Encoding 'gzip'
CreatePet -> id=3 Luna (REST calls so far: 4)
TOTAL REST calls: 4  (expected 4: get + bypass + list + create)
```

The counter starts at 2 because the sample probes the REST service once at startup and the first `GetPet(1)`
then makes one more call; the second `GetPet(1)` makes no REST call, the bypass does.

### 8.4 Client keys

`ProxyClientKeyMode` decides how the incoming gRPC client identifies itself:

| Mode | Behaviour |
| --- | --- |
| `None` | no incoming client auth; the outbound key comes from `IKeyProvider` |
| `Forward` | the incoming key becomes the outbound `X-Api-Key` 1:1 |
| `Own` | the incoming key is validated with `IClientKeyValidator`; then the outbound key comes from `IKeyProvider` |

An invalid key in `Own` throws `Unauthenticated`. Keys are never hardcoded: use `IKeyProvider` (config, Key
Vault, delegate) and, for `Own`, a `UlidClientKeyValidator` with the allowed keys. The metadata key for the
incoming client is `x-portico-key` (configurable with `ClientKeyHeaderName`).

### 8.5 Audit

Pass an `IProxyAuditLogger` and every call produces an `AuditEntry`:

```csharp
public readonly record struct AuditEntry(
    string ServiceName,
    string RpcName,
    string? ClientKeyId,
    string? ClientAddress,
    bool CacheHit,
    DateTime TimestampUtc,
    int? HttpStatusCode);
```

`DefaultAuditLogger` writes to `ILogger` with the line
`[portico-audit] service=… rpc=… client=… peer=… cacheHit=… http=… at=…`. For a SIEM, implement the interface
yourself; the sample uses a no-op (`NullAuditLogger`).

### 8.6 What goes over the wire

The request the legacy service sees is not the request the OpenAPI document describes. Three rules explain
almost all of the difference:

- **Every singular scalar field becomes a query parameter.** Path parameters are also put into the path, so
  `GET /pets/{petId}` with `PetId = 7` becomes `/pets/7?PetId=7`. A server that ignores unknown query
  parameters is fine; a strict one is not.
- **The names are C# field names.** The query key is `PetId`, not `petId` or `pet_id`. Path substitution is
  case-insensitive, so `{petId}` is filled correctly, but the duplicate query entry carries the C# spelling.
- **Only a `Body` message field is a body.** A body that mapped to a scalar (`bytes body`) has no
  serialization path. A request with path and body fields sends the body as `application/json`, whatever media
  type the contract declared.

Header parameters become query parameters here, because the parser does not record where a parameter came from.
Message-valued fields are skipped: they are neither path, query nor body, unless the field itself is the body.
Repeated scalars are not skipped, but the generated `IsSet` check compares the collection with `0`, so such a
proxy does not compile.

### 8.7 What comes back

Any 2xx is success, whatever success code the document named. The body is parsed as JSON even when the
`Content-Type` says otherwise. A 204 or an empty body leaves the response message at its defaults, which is why
the `has_value` member exists.

A non-2xx becomes an `RpcException` with a mapped code and the raw response body as `Detail`:

| HTTP | gRPC |
| --- | --- |
| 400, 422 | `InvalidArgument` |
| 401, 403 | `Unauthenticated` |
| 404 | `NotFound` |
| 408, 504 | `DeadlineExceeded` |
| 409 | `AlreadyExists` |
| 429 | `ResourceExhausted` |
| 500, 502 | `Internal` |
| 503 | `Unavailable` |
| 501, 505 | `Unimplemented` |
| anything else | `Unknown` |

`403` becomes `Unauthenticated` rather than `PermissionDenied`; that is the mapper's choice. A `405`, `410` or
`418` is `Unknown`.

### 8.8 JSON at the gateway

The proxy uses neither `System.Text.Json`'s serializer nor protobuf's `JsonFormatter`: it generates a writer and
a reader per message as C#, because the messages have no descriptor and the project may be AOT-published. The
grammar is therefore SharpPortico's, not protojson:

| What | Written as |
| --- | --- |
| keys | the **proto name** (`pet_id`, not `petId`) |
| non-optional fields | always, including the default (`0`, `""`, `[]`, `null`) |
| proto3 `optional`, set | the value |
| proto3 `optional`, not set | `null` |
| enum | its number |
| 64-bit integer | a number (protojson would write a string) |
| `bytes` | a base64 string |

Two consequences matter. A legacy API that expects camelCase sees different JSON from what the document
publishes, and a non-optional field the caller never set arrives as `0` or `""` — unless the contract was
`nullable`, in which case the field is `optional` and an unset field is `null`.

**A real defect in 2.1.1:** strings are not escaped. `sb.Append('"').Append(value).Append('"')` is the whole
implementation, so a value containing `"`, `\` or a newline produces invalid JSON. A contract whose strings can
contain quotes needs a hand-written adapter. The same applies to `NaN` and `Infinity`, which are written as bare
tokens.

When reading, keys are looked up **exactly** by proto name and case-sensitively. A missing key leaves the
default; an extra key is ignored; `null` on a non-optional numeric field throws; an enum as a string
(`"available"`) throws and becomes an `Internal` gRPC error. A malformed document throws `JsonException` the
same way. If the wrapper has exactly one non-sentinel field, the parser reads the body as that field (the
`data`/`items` case).

### 8.9 What the gateway cannot do

- **Streaming.** Only unary RPCs are overridden. A server-streaming RPC falls back to the base implementation
  and ends with an empty stream; client- and bidi-streaming throw `Unimplemented`. Because pagination can turn
  a list operation into server streaming, a paginated contract may produce a gateway method that silently
  returns nothing.
- **Non-JSON payloads.** `application/octet-stream`, `multipart/form-data` and form-encoded bodies are not
  handled. Binary request fields are skipped, binary response fields are not parsed.
- **Header parameters.** They become query parameters; an API that requires `X-Tenant` as a header does not see
  it.
- **Cancellation and deadlines.** `HttpRestClient.Send` is synchronous and passes `CancellationToken.None`. A
  client that cancels the gRPC call does not cancel the outbound HTTP request; `HttpClient.Timeout` is the only
  limit.
- **Free-form and binary fields.** `Struct`, `Value` and non-optional `bytes` fields make the generated proxy
  file fail to compile.
- **Strict JSON.** As in §8.8: proto names, no escaping, enums as numbers.

### 8.10 An impossible configuration fails at startup

`AddSharpPorticoProxyCore` refuses a configuration that would otherwise fail on the first call, and names the
property:

```csharp
var services = new ServiceCollection();
services.AddSharpPorticoProxyCore(new ProxyOptions { BaseUrl = "" });
// ArgumentException: SharpPortico proxy configuration: BaseUrl must be an absolute http or https URI, but is ''.
```

It checks: `BaseUrl` is an absolute **http or https** URI, `ApiKeyHeaderName`, `ClientKeyHeaderName` and
`BypassCacheMetadataKey` are not blank, and `CacheTtl` is not negative. The scheme is part of the check because
on Unix a bare path (`/pets`) parses as an absolute URI (`file:///pets`); a check for "absolute" alone accepted
that on Linux and rejected it on Windows.

---

## 9. The command line

`sharpportico` has one command. It runs the same parser and the same `ProtoEmitter` as the build, prints what
the mapping decided, and optionally writes the descriptor to a file. It generates **no C#**.

### 9.1 Installing and using it

```bash
dotnet tool install -g SharpPortico.Cli --version 2.1.1
sharpportico --help
```

```text
usage: sharpportico generate <openapi.yaml|json> [--out DIR|FILE] [--service-name NAME] [--namespace NS] [--format text|json]

  --out DIR|FILE      write the .proto descriptor (a directory gets <hint>.proto)
  --service-name NAME base name of the generated service ('Service' is appended when absent)
  --namespace NS      namespace of the generated C# (defaults to the service name)
  --format text|json  'text' (default) prints the summary; 'json' prints one document
```

The hint is the `--service-name` value, or the file name without that option; §9.3 shows the four cases.

Options are separate arguments (`--out build`), not `--out=build`; a value glued to the name is reported as an
unknown argument and exits 2. `--help` and `-h` print the text and exit 0.

### 9.2 A text run

```bash
sharpportico generate samples\MinimalApiExample\openapi\petstore.yaml
```

Output (verified on Windows):

```text
spec:       samples\MinimalApiExample\openapi\petstore.yaml
service:    PetstoreService
namespace:  PetstoreService
package:    petstoreservice
rpc:        PetstoreService (3)
  ListPets - GET /pets (Unary)
  CreatePet - POST /pets (Unary)
  GetPet - GET /pets/{petId} (Unary)
messages:   7
enums:      1
```

The `spec:` field shows the path **as you gave it**: with `/` on Linux, with `\` on Windows.

The `rpc:` line gives the count; each following line is one operation with the RPC name, the original HTTP
method, the path and the chosen kind. Those four columns are the whole contract-to-RPC decision in one place,
which makes the command useful in review even when no file is written.

### 9.3 `--out` and the file name

The name inside an `--out` directory is `<hint>.proto`, where the hint is the `--service-name` value and, without
that option, the file name without its extension. This was checked against this version:

| Command | File written |
| --- | --- |
| `… generate petstore.yaml --out out/` | `out/petstore.proto` |
| `… generate petstore.yaml --service-name PetService --out out/` | `out/PetService.proto` |
| `… generate petstore.yaml --service-name Pet --out out/` | `out/Pet.proto` (the service is called `PetService`) |
| `… generate petstore.yaml --out out/contract.proto` | exactly `out/contract.proto` |

A path ending in `.proto` is therefore written literally; otherwise `--out` is a directory. The directory is
created if it does not exist yet.

### 9.4 A JSON run

```bash
sharpportico generate samples\MinimalApiExample\openapi\petstore.yaml --format json
```

```json
{
  "formatVersion": 1,
  "spec": "samples\\MinimalApiExample\\openapi\\petstore.yaml",
  "service": {
    "name": "PetstoreService",
    "namespace": "PetstoreService",
    "package": "petstoreservice"
  },
  "services": [
    {
      "name": "PetstoreService",
      "rpcs": [
        {
          "name": "ListPets",
          "httpMethod": "GET",
          "path": "/pets",
          "kind": "Unary"
        },
        {
          "name": "CreatePet",
          "httpMethod": "POST",
          "path": "/pets",
          "kind": "Unary"
        },
        {
          "name": "GetPet",
          "httpMethod": "GET",
          "path": "/pets/{petId}",
          "kind": "Unary"
        }
      ]
    }
  ],
  "counts": {
    "messages": 7,
    "enums": 1
  },
  "diagnostics": []
}
```

The bytes are deterministic: UTF-8 without a BOM, `\n` line endings and exactly one trailing newline. `spec` is
the path **as you gave it**, so on Windows with backslashes. With `--out`, a `descriptor` object is added with
the path that was written.

### 9.5 A refused contract

A contract that does not map produces an `error` diagnostic and exit 1. With a spec where an operation `getPet`
and a component `GetPetResponse` collide, the text run is (verified):

```text
error SP2005: SharpPortico cannot map 'artifacts\refusal.yaml': the message name 'GetPetResponse' is
produced twice - an operation derives its messages as '{OperationId}Request' and
'{OperationId}Response', so a component schema of that name collides. Rename one of the two
'artifacts\refusal.yaml' was not mapped; nothing was generated.
```

The same run with `--format json` writes one document to stdout and exits 1:

```json
{
  "formatVersion": 1,
  "spec": "artifacts\\refusal.yaml",
  "services": [],
  "counts": {
    "messages": 0,
    "enums": 0
  },
  "diagnostics": [
    {
      "id": "SP2005",
      "severity": "error",
      "message": "SharpPortico cannot map 'artifacts\\refusal.yaml': the message name 'GetPetResponse' is produced twice - an operation derives its messages as '{OperationId}Request' and '{OperationId}Response', so a component schema of that name collides. Rename one of the two"
    }
  ]
}
```

The real bytes escape the apostrophes as `\u0027` and the error line is one long line; the content is the same.
A refused contract therefore **does** produce a document: the exit code is the first gate, the document the
second. There is no `service`, `services` is empty, and there is no `descriptor` — which is exactly what a gate
reads.

### 9.6 Exit codes and streams

| Code | Meaning |
| --- | --- |
| `0` | the contract mapped; the summary or the JSON document was written |
| `1` | the contract was refused, or the run threw |
| `2` | a usage error: no command, unknown command, missing spec, unknown argument, bad `--format`, file not found |

The streams are deliberately split:

- in **text** mode the summary goes to stdout and diagnostics to stderr. Redirecting stdout to a file therefore
  keeps the diagnostics visible;
- in **json** mode the report goes to stdout as one document. A refused contract still produces it, so a CI
  step can parse stdout without stripping warning lines.

A **warning** does not change the exit code. A contract with `SP1003` or `SP2000` maps and exits 0; the warnings
are in the report for a gate that chooses to fail on them.

### 9.7 In CI

A contract gate is two lines:

```bash
sharpportico generate openapi/petstore.yaml --format json > mapping.json
jq -e '.diagnostics | map(select(.severity == "error")) | length == 0' mapping.json
```

The first line already fails on a refusal (exit 1); the second makes the failure explicit without depending on
the exit code. To fail on a specific warning as well, use the compiler option in the build:

```bash
dotnet build -warnaserror:SP2000
```

For a descriptor diff between two revisions, write it with `--out` and compare the files: the output is
LF-normalized, so a Windows and a Linux job produce identical bytes for the same input.

### 9.8 What the command cannot do

- **No C#.** The descriptor and the report are the output; the messages, the service and the proxy come from
  the generator during a build.
- **No `validate` or `mapping` subcommand.** `generate` is the only command. Validating only is `generate`
  without `--out`: it maps, reports and writes nothing.
- **One file.** No glob or directory mode; run it in a loop for several documents.
- **No mapping options.** Pagination names, streaming hints and proxy switches sit at their build defaults,
  because the CLI builds the work item through the same `AdditionalFileRequest` route. A contract that depends
  on a non-default option cannot be reproduced exactly from the command line.
- **No stdin.** The first argument is a path that must exist.

The most important of these is the mapping options: if a build sets `DetectPagination = false` or
`RespectStreamingHints = false`, the CLI still applies the default and the RPC kinds in its report may differ
from the generated code. The descriptor text itself comes from the same emitter, so for the default
configuration the file and the `{Service}Proto.Text` const are byte-for-byte equal.

---

## 10. Diagnostics

Every diagnostic has an `SP` id, the category `SharpPortico` and a severity. The numbering follows the stage:
**1xxx** is reading the document, **2xxx** is mapping, **3xxx** is emitting code.

They arrive through two channels, with the same ids and the same text:

- **the compiler**, from the source generator, on the source that declared the specification;
- **the CLI**, from `sharpportico generate`, on stderr in text mode and as `id`, `severity` and `message` in the
  document in json mode.

### 10.1 Severity means one thing

| Severity | Meaning | What was generated |
| --- | --- | --- |
| `error` | the contract cannot be mapped to code that compiles | **nothing** for that specification |
| `warning` | the contract mapped, and something did not survive the mapping intact | the code, with the loss named |

An error is a refusal, not a partial result: emitting the valid part would produce a service that misses an
operation or a message that shadows another.

### 10.2 The ids

| Id | Severity | When | What to do |
| --- | --- | --- | --- |
| `SP1000` | warning | the specification could not be read: missing, empty, or not valid YAML/JSON | fix the path or the syntax |
| `SP1002` | warning | an OpenAPI **3.1** document was read through the 3.0 rewrite | nothing — it is the notice that the rewrite happened; `SP1003` names each construct |
| `SP1003` | warning | a 3.1 construct was mapped and something did not come across | accept the mapping, or change the contract |
| `SP2000` | warning | a construct could not be mapped faithfully: today a nullable array or element | nothing, unless the nullability matters |
| `SP2005` | **error** | two different messages would get the same name (usually a schema colliding with an `{OperationId}Request`/`Response`) | rename the schema or the operationId |
| `SP2006` | **error** | a property name would equal the name of its enclosing type (`CS0542`) | rename the property or the schema |
| `SP2007` | **error** | two inline enums would get the same name with different members | declare one of them as a named component |
| `SP2008` | **error** | a nullable property needs a `Has…`/`Clear…` member that the schema already declares | rename one of the two properties |

`SP2001`–`SP2004` and `SP3000` are in the registry but are not reported by 2.1.1. An id you see in an old note
therefore need not exist any more; [`docs/diagnostics.md`](diagnostics.md) says per id what is going on.

### 10.3 Failing a build on a warning

Warnings do not fail a build. If you want `SP2000` or `SP1003` to stop a pull request, put it in
`WarningsAsErrors`:

```xml
<PropertyGroup>
  <WarningsAsErrors>$(WarningsAsErrors);SP2000;SP1003</WarningsAsErrors>
</PropertyGroup>
```

Or once on the command line:

```bash
dotnet build -warnaserror:SP2000
```

`EmitDiagnosticsForUnmappableConstructs = false` silences only `SP2000`. Refusals (`SP2005`–`SP2008`) are
errors and cannot be silenced; that is deliberate, because a refusal that is not reported is a build that fails
without explanation.

---

## 11. NativeAOT

The messages, the contract and the client are reflection-free. `samples/NativeAotExample` proves it by
publishing the contract as a native image and then running it.

### 11.1 Project settings

```xml
<PropertyGroup>
  <TargetFramework>net11.0</TargetFramework>
  <OutputType>Exe</OutputType>
  <PublishAot>true</PublishAot>
  <InvariantGlobalization>true</InvariantGlobalization>
</PropertyGroup>
```

```bash
dotnet publish samples/NativeAotExample -c Release -r win-x64
```

### 11.2 What is AOT-safe and what is not

- **Safe:** the generated messages (hand-written `IMessage<T>`), the contract, the client, and
  `SharpPortico.Runtime` (which builds with `<IsAotCompatible>true</IsAotCompatible>`, so the AOT and trim
  analyzers report a reflection path in the pull request).
- **Not AOT:** an **ASP.NET Core gRPC server** using `MapGrpcService`. grpc-dotnet binds the service at startup
  through reflection: it looks up the binder and every handler. That is a property of grpc-dotnet, not of the
  generated code.
- **AOT-safe:** the `Grpc.Core` host. That is what `samples/NativeAotExample` publishes: one native binary that
  serves the generated contract and drives the generated client in the same process.

### 11.3 The run

This output is from `dotnet run --project samples/NativeAotExample` (verified):

```text
FleetService (NativeAOT)
dynamic code:      compiled=False supported=False
server:            listening on 50438
RegisterVehicle    -> id=1 callsign=Atlas kind=Truck year=2026 window=day-shift
GetVehicle(1)      -> callsign=Atlas labels=2 bounds=2 telemetry=StringValue
ListVehicles       -> 1 vehicle(s)
OnVehicleRetired   -> callsign=Atlas response=True
Round-trip OK      -> callsign=Atlas kind=Truck manifest=fleet region=eu-west
SMOKE TEST PASSED
```

The port is random (`ReserveFreePort`), so the number differs per run. The two `dynamic code` lines report how
the **build** was configured, not how the process was started; what proves the binary is a native image is the
publish step, and what proves the generated code survives a publish is that this run reaches its checks and
prints `SMOKE TEST PASSED`.

---

## 12. Recipes

Short, complete answers to the things that come after the quick start. Each recipe points at code in this
repository that is exercised by a build, a test or a sample.

### 12.1 Compress what the proxy sends

The generated proxy calls `IRestClient` and never constructs one; compression is a property of the transport
the host builds — and of the service it talks to. Turn it on at the transport:

```csharp
using var httpClient = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
var rest = new HttpRestClient(httpClient, options.BaseUrl, compressRequests: true);
```

The legacy service must be able to read gzip. On ASP.NET Core that is one middleware:

```csharp
builder.Services.AddRequestDecompression();
…
app.UseRequestDecompression();
```

Two traps: `compressRequests` is **not** on `ProxyOptions` (the transport belongs to the host), and the
decompression middleware removes `Content-Encoding` once it has decoded the body. A handler that reads the
header afterwards always sees an empty string. Capture it in a middleware before the decompressor — which is
what `samples/LegacyProxyExample/Program.cs` does.

### 12.2 Failing an impossible proxy configuration at startup

`AddSharpPorticoProxyCore` refuses a configuration that cannot work, at registration and with the property in
the message, instead of on the first call:

```csharp
var services = new ServiceCollection();
services.AddSharpPorticoProxyCore(new ProxyOptions { BaseUrl = "https://corporate.example" });
```

Checked: `BaseUrl` is an absolute http(s) URI, the header names are not blank, and `CacheTtl` is not negative.
See `tests/SharpPortico.Tests/ProxyRegistrationTests.cs` for one test per value.

### 12.3 Compiling the output at your consumers' language version

Generated code is a deliverable, and the language version it is read at is the consumer's choice. The suite
holds its own output against both ends of that range:

```csharp
[Theory]
[InlineData(LanguageVersion.CSharp14)]   // the floor: what the output is written in
[InlineData(LanguageVersion.CSharp15)]   // what a net11.0 project gets by default
public void The_Contract_Compiles_At_Every_Language_Version_A_Consumer_May_Pin(LanguageVersion languageVersion)
{
    var result = GeneratorTestDriver.Run(File.ReadAllText(PetstorePath), serviceName: "PetService");
    Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values, languageVersion));
}
```

See `tests/SharpPortico.Tests/GeneratedCodeCompilationTests.cs`. The same theory is the cheapest guard for your
own generation: it catches a construct only the newer compiler accepts and one the older compiler does not know.

### 12.4 Proving AOT safety before you publish

The native sample is the end-to-end proof, but it runs in CI only after a merge. The analyzers that produce
`IL2026` and `IL3050` ship in the SDK; a library can turn them on for its own build:

```xml
<PropertyGroup>
  <IsAotCompatible>true</IsAotCompatible>
</PropertyGroup>
```

A reflection call or a dynamic-code path then reports where it is written:

```text
warning IL2026: Using member 'System.Text.Json.JsonSerializer.Serialize<TValue>(TValue, JsonSerializerOptions)'
which has 'RequiresUnreferencedCodeAttribute' can break functionality when trimming application code.
warning IL3050: … which has 'RequiresDynamicCodeAttribute' can break functionality when AOT compiling.
```

The same property marks the assembly as trimmable for the publishes that consume it.

### 12.5 Gating a build on the CLI report

`sharpportico generate` writes the descriptor a build would embed and exits non-zero when the contract does not
map. The machine-readable form is one document on stdout:

```bash
sharpportico generate openapi/petstore.yaml --format json > petstore.report.json
jq -e '[.diagnostics[] | select(.severity == "error")] | length == 0' petstore.report.json
```

The bytes are deterministic and are regenerated on Linux and compared byte for byte with
`tests/SharpPortico.Tests/openapi/petstore.report.json`.

### 12.6 Reading a 3.1 document that uses `$defs`

A 3.1 document maps as it is; when it uses `$defs`, those definitions are hoisted into `components/schemas` so
every `$ref` resolves, and the build says so:

```text
warning SP1002: SharpPortico parsed 'fleet-3.1.yaml' as OpenAPI 3.0: the document is rewritten to the 3.0
equivalent before it is mapped, so each construct protobuf cannot carry is named - the declared version,
$defs references, webhooks, a type array, const, prefixItems, contentEncoding, a numeric exclusive bound
```

`SP1003` then names every construct that lost something. Both are warnings on a successful mapping, so the
contract builds; the diagnostics are the record of the cost.

---

## 13. Symptoms and fixes

| Symptom | Cause | Fix |
| --- | --- | --- |
| no generated file appears | the YAML is not an `AdditionalFiles` item | add `<AdditionalFiles Include="openapi/**/*.yaml" />` |
| `SP1000` and no output | wrong path, empty file or invalid YAML/JSON | check the path relative to the project, then the syntax |
| the service is called `PetstoreService` when you wanted `PetService` | no name configured | set `SharpPorticoServiceName` or use the attribute |
| the types are in an unexpected namespace | no namespace configured | set `SharpPorticoNamespace` |
| `CS0246` for `OpenApiToGrpc` | the attribute assembly is not referenced | use the MSBuild route, or reference `SharpPortico.Abstractions` |
| types appear twice in IntelliSense | the generator is referenced twice | reference the package once; do not also add an `<Analyzer Include="…" />` |
| `--out` writes a different file than expected | the hint is the `--service-name` value or the file name | see §9.3; pass an explicit `.proto` path to choose the name |
| the proxy seems to do nothing | cache hit | send `x-portico-bypass-cache: true` or lower the TTL |
| the legacy service sees different JSON | proto names, defaults always written, enums as numbers | §8.8; change the contract or write an adapter |
| the proxy does not compile | `Struct`, `Value` or a non-optional `bytes`, or a repeated scalar | avoid those fields in a proxy contract |
| a nullable field has no `Has…` | it is an array or an element | `repeated` cannot carry presence; the loss is `SP2000` |
| `protoc` rejects the descriptor | a numeric enum does not start at 0, or a duplicate name | add a `0` member or rename |
| the publish fails or the server does not start under AOT | grpc-dotnet binds through reflection | use the `Grpc.Core` host (§11) |
| the build fails with `SP2005`–`SP2008` | a name or member collision | rename the schema, the property or the operationId |
| the generated files look stale | `obj` artifacts are not overwritten without `EmitCompilerGeneratedFiles` | build with the property from §2.5, or run `-t:Rebuild` |

---

## 14. Where to read further

| Document | What it answers |
| --- | --- |
| [`docs/manual/src`](manual/src) · [PDF](SharpPortico-Manual-2.1.1.pdf) | the complete manual: the mapping in depth, the generated surface, the gateway, the CLI, diagnostics, a worked example |
| [`docs/SharpPortico.md`](SharpPortico.md) | the developer guide: packages, declaration, proxy, mapping, samples |
| [`docs/reference.md`](reference.md) | every option and default, every member of the generated surface, the runtime contracts, the CLI, compatibility |
| [`docs/presence.md`](presence.md) | `nullable` → proto3 `optional`: members, wire format, gateway behaviour, upgrading |
| [`docs/diagnostics.md`](diagnostics.md) | every `SP` id, the severity, what to do, and how to gate a build on it |
| [`docs/research/csharp15-dotnet11.md`](research/csharp15-dotnet11.md) | what C# 15 and .NET 11 offer this product, what was taken and what was turned down |
| [`CHANGELOG.md`](../CHANGELOG.md) | what changed release by release |

### 14.1 Reproducing this guide

The commands below are the ones that produced the output in this guide (.NET SDK 11.0.101, Windows,
SharpPortico 2.1.1):

```bash
# Server + client, with the console output from §3.5
dotnet run --project samples/GrpcServerExample

# Proxy: cache hit, bypass and gzip, with the output from §8.3
dotnet run --project samples/LegacyProxyExample

# OpenAPI 3.1 + presence, with the output from §11.3
dotnet run --project samples/NativeAotExample

# CLI: text and JSON (use --no-build after a build)
dotnet run --project src/SharpPortico.Cli -- generate samples/MinimalApiExample/openapi/petstore.yaml
dotnet run --project src/SharpPortico.Cli -- generate samples/MinimalApiExample/openapi/petstore.yaml --format json

# The descriptor, with the naming rule from §9.3
dotnet run --project src/SharpPortico.Cli -- generate samples/MinimalApiExample/openapi/petstore.yaml \
  --service-name PetService --out artifacts/manual-check

# This guide as a PDF (python-markdown, pygments, pypdf and Chrome or Edge)
python docs/manual/build-manual.py --guide
```

The `artifacts/` directory is a working directory; the files there are not needed for a build and can be
removed.

### 14.2 Version

This guide describes **2.1.1**, the version in `Directory.Build.props` and on nuget.org. Everything here was
checked against that version. Where behaviour changed, the old version is named only to explain the upgrade;
there is no "coming soon" and no "as of 1.x" without saying so.

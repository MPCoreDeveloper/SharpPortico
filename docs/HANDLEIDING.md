# SharpPortico — Handleiding

**Versie 2.1.1 · .NET 11 · C# 15-toolchain, C# 14-compatibele uitvoer**

Deze handleiding laat zien hoe je SharpPortico gebruikt: van een OpenAPI-document naar een werkende
gRPC-service, client en — als je wilt — een gateway die je bestaande REST-API aanroept. Elk voorbeeld komt uit
deze repository of is met deze versie gedraaid; bij elk voorbeeld staat het bestand waar het vandaan komt.

> Lees je dit in de repository? De Engelstalige, volledige manual staat in
> [`docs/manual/src`](manual/src) en verschijnt als PDF via `python docs/manual/build-manual.py`. Deze
> handleiding is de Nederlandstalige, praktische route: snel starten, de belangrijkste regels, en veel
> voorbeelden. Voor elk lid van de gegenereerde API is [`docs/reference.md`](reference.md) de opzoeklijst.
>
> English? See [GUIDE.md](GUIDE.md), ook als [PDF](SharpPortico-Guide-2.1.1.pdf). Deze handleiding en de
> Engelse guide worden gelijk gehouden: een wijziging in de één hoort in beide.
>
> Deze handleiding is er ook als [PDF](SharpPortico-Handleiding-2.1.1.pdf), gebouwd met
> `python docs/manual/build-manual.py --handleiding`.

## Inhoud

1. [Wat SharpPortico doet](#1-wat-sharpportico-doet)
2. [Installeren](#2-installeren)
3. [Snelstart: petstore in vijf minuten](#3-snelstart-petstore-in-vijf-minuten)
4. [Het contract declareren](#4-het-contract-declareren)
5. [De mapping, met voorbeelden](#5-de-mapping-met-voorbeelden)
6. [De server](#6-de-server)
7. [De client](#7-de-client)
8. [Proxy-modus: gRPC vóór een REST-API](#8-proxy-modus-grpc-vóór-een-rest-api)
9. [De opdrachtregel](#9-de-opdrachtregel)
10. [Diagnostiek](#10-diagnostiek)
11. [NativeAOT](#11-nativeaot)
12. [Recepten](#12-recepten)
13. [Symptomen en oplossingen](#13-symptomen-en-oplossingen)
14. [Waar verder lezen](#14-waar-verder-lezen)

---

## 1. Wat SharpPortico doet

SharpPortico is een **incrementele source generator**. Tijdens je build leest hij een OpenAPI 3.0- of
3.1-document (YAML of JSON) en schrijft hij C# in je compilatie:

| Wat | Waar het vandaan komt |
| --- | --- |
| protobuf-berichten | elke `components/schemas`-entry en elke request/response-wrapper |
| protobuf-enums | elke OpenAPI-`enum` |
| de service | `public static partial class {Service}` met `Method_…`-descriptors en `BindService` |
| de serverbasis | `abstract partial class {Service}Base` om te overerven |
| de client | `{Service}Client` (gemakkelijk) bovenop `{Service}.{Service}Client` (laag niveau) |
| DI | `ServiceCollectionExtensions.AddSharpPortico{Service}()` |
| auth | `{Service}Auth` en `{Service}AuthInterceptor`, als het document `securitySchemes` heeft |
| de gateway | `{Service}Proxy : {Service}Base`, als `EnableProxyGeneration` aan staat |
| de descriptor | `{Service}Proto.Text`, de `.proto`-tekst als `const string` |

De gegenereerde berichten zijn **handgeschreven implementaties van `IMessage<T>`**: geen reflectie, geen
`Activator`, geen descriptor-registry. Dat is wat de drie beloften van het product mogelijk maakt:

| Belofte | Hoe hij gecontroleerd wordt |
| --- | --- |
| reflection-free en NativeAOT-veilig | `samples/NativeAotExample` wordt als native image gepubliceerd en draait in CI tot `SMOKE TEST PASSED`; `SharpPortico.Runtime` bouwt met de AOT/trim-analyzers aan |
| de descriptor is echte protobuf | CI compileert elk sample-descriptor met `protoc` (`.github/scripts/check-protos.sh`) |
| het pakket werkt zoals geïnstalleerd | CI pakt de `.nupkg`, consumeert hem uit een wegwerpproject en draait de packed tool |

**Wat het niet doet.** SharpPortico serveert geen REST op de gegenereerde server (daarvoor is proxy-modus, §8),
valideert geen credentials aan de serverkant (§6), genereert geen health-, reflection- of metrics-service, en de
CLI genereert geen C#. Ook worden inline objecten onder een property in 2.1.1 wel benoemd maar niet
uitgezonden: declareer zo'n object als component en gebruik `$ref` (§5).

---

## 2. Installeren

### 2.1 Vereisten

- **.NET 11 SDK** — het product draait op `net11.0`. Controleer met:

```bash
dotnet --version
# 11.0.101
```

- Een project dat de gegenereerde code kan compileren: `Google.Protobuf` en een gRPC-host of -client
  (`Grpc.Core`, `Grpc.Net.Client`).

### 2.2 De pakketten

| Pakket | Nodig voor | Bijzonderheid |
| --- | --- | --- |
| `SharpPortico.SourceGenerator` | altijd | de generator; `PrivateAssets="all"` |
| `SharpPortico.Runtime` | proxy-modus | `ProxyOptions`, `HttpRestClient`, cache, keys, audit |
| `SharpPortico.Cli` | de opdrachtregel | een .NET tool, wereldwijd te installeren |

```xml
<ItemGroup>
  <PackageReference Include="SharpPortico.SourceGenerator" Version="2.1.1" PrivateAssets="all" />
  <PackageReference Include="Google.Protobuf" />
  <PackageReference Include="Grpc.Core" />
  <PackageReference Include="Grpc.Core.Api" />
  <PackageReference Include="Grpc.Net.Client" />
</ItemGroup>
```

De CLI installeer je apart:

```bash
dotnet tool install -g SharpPortico.Cli --version 2.1.1
sharpportico --help
```

### 2.3 Het specbestand zichtbaar maken

De generator leest de inhoud uit **`AdditionalFiles`**. Een bestand dat niet als `AdditionalFiles` is
opgegeven bestaat voor de generator niet, ook al staat het naast het project:

```xml
<ItemGroup>
  <AdditionalFiles Include="openapi/**/*.yaml" />
</ItemGroup>
```

### 2.4 De naam kiezen

Zonder configuratie heet de service naar het bestand: `openapi/petstore.yaml` wordt `PetstoreService`, met
`PetstoreService` als namespace en `petstoreservice` als protobuf-package.

**Route A — MSBuild-eigenschappen** (werkt met alleen het generatorpakket):

```xml
<PropertyGroup>
  <SharpPorticoServiceName>PetService</SharpPorticoServiceName>
  <SharpPorticoNamespace>MyApp.Generated</SharpPorticoNamespace>
</PropertyGroup>
```

Per bestand kan het ook, met metadata:

```xml
<AdditionalFiles Include="openapi/petstore.yaml"
                 SharpporticoServiceName="PetService"
                 SharpporticoNamespace="MyApp.Generated" />
```

**Route B — het assembly-attribuut** (nodig voor de mapping-opties, §4):

```csharp
using SharpPortico;

[assembly: OpenApiToGrpc(
    "openapi/petstore.yaml",
    "PetService",
    "MyApp.Generated")]
```

Het attribuut staat in `SharpPortico.Abstractions`. Dat assembly zit als analyzer-assembly in het
generatorpakket, niet als `lib`-asset; de attribuutroute vraagt dus om een compile-referentie erheen. In deze
repository doen de samples dat met een `ProjectReference` (zie
[`samples/MinimalApiExample/Properties/AssemblyInfo.cs`](../samples/MinimalApiExample/Properties/AssemblyInfo.cs)).
Gebruik je alleen het NuGet-pakket, dan is route A de route zonder extra referentie.

### 2.5 Controleren of het werkt

```bash
dotnet build
```

Er verschijnt niets op schijf tenzij je erom vraagt; de gegenereerde syntax trees leven in het compilerproces.
Wil je ze zien, bouw dan met:

```bash
dotnet build -p:EmitCompilerGeneratedFiles=true -p:CompilerGeneratedFilesOutputPath=obj/generated
```

Je krijgt dan:

```text
obj/generated/SharpPortico.SourceGenerator/
  SharpPortico.Generator.SharpPorticoGenerator/
    petstore.g.cs        berichten, service, serverbasis, client, DI
    petstore.proto.cs    PetServiceProto.Text
```

De mapnamen zijn Roslyn's conventie (`<generator-assembly>/<generator-type>`), niet die van SharpPortico. Bij
een tweede build worden de bestanden vervangen, niet samengevoegd: bewerk ze dus nooit.


---

## 3. Snelstart: petstore in vijf minuten

Dit is het voorbeeld dat in de repository als `samples/GrpcServerExample` staat en in CI bouwt en draait. De
console-uitvoer verderop is de uitvoer van die run.

### 3.1 Het contract

`openapi/petstore.yaml` — drie operaties, één schema, één inline enum:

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

### 3.2 Bouwen

```bash
dotnet build
```

De build schrijft twee syntax trees: `petstore.g.cs` (de types) en `petstore.proto.cs` (de descriptor als
const). Hoe je ze op schijf ziet staan in §2.5.

De descriptor voor deze spec — hier gegenereerd met
`sharpportico generate … --service-name PetService --namespace SharpPortico.Handleiding.Generated --out artifacts/manual-check` —
ziet er zo uit:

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

Twee dingen vallen op, en het zijn de mapping in het klein: `petId` met `format: int64` wordt `int64 pet_id`
(en in C# `long PetId`), en de array-response wordt `repeated Pet items`.


### 3.3 De implementatie

Eén klasse, alleen de methodes die je nodig hebt overschreven. Dit is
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

Twee details zijn de mapping in het klein:

- `GetPetRequest.PetId` is een `long`, want de parameter declares `format: int64`.
- `ListPetsResponse.Items` is een `RepeatedField<Pet>`, en `CreatePetRequest.Body` is een `Pet`: een
  array-response wordt een repeated field op een wrapper, een `$ref`-body wordt een veld `body`.

### 3.4 Hosten en aanroepen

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

### 3.5 De uitvoer

Deze run is met `dotnet run --project samples/GrpcServerExample` uitgevoerd; dit is de volledige uitvoer:

```text
gRPC server listening on 50051
GetPet(1) -> Rex (status Available)
CreatePet -> id=3 Luna
ListPets(limit=1, page=1) -> 1 pet(s)
Round-trip OK: name=Rex, status=Available
```

`PetServiceClient.Create(channel)` is de gemakkelijke client: een `sealed partial class` die van de geneste
`PetService.PetServiceClient` erft en `Task<T>`-methodes plus overloads toevoegt. De geneste client blijft
beschikbaar als je `AsyncUnaryCall<T>`, `CallOptions` of per-call headers nodig hebt (§7).


---

## 4. Het contract declareren

### 4.1 Twee routes, één work item

Een specificatie kan op twee manieren binnenkomen:

| Route | Waar | Kan opties zetten? |
| --- | --- | --- |
| `AdditionalFiles` | `<AdditionalFiles Include="openapi/**/*.yaml" />` | nee |
| attribuut | `[assembly: OpenApiToGrpc("openapi/petstore.yaml", "PetService", "MyApp.Generated")]` | ja, als named arguments |

Staan beide er, dan worden ze samengevoegd: attribuut-items eerst, en een `AdditionalFiles`-item met **dezelfde
bestandsnaam** vervalt. De attribuutroute wint dus, en dat is precies waarom de samples beide kunnen declareren
en toch één keer genereren. Twee `AdditionalFiles` met dezelfde bestandsnaam in verschillende mappen worden
niet gededupliceerd; die botsen op de hint name en Roslyn laat de build falen.

De hint name is de bestandsnaam zonder extensie (`petstore`). Daar komen de bestandsnamen `petstore.g.cs` en
`petstore.proto.cs` vandaan. De servicenaam is iets anders: die wordt afgeleid uit de hint (of uit je
configuratie).

### 4.2 Afgeleide namen

| Naam | Afleiding | Voorbeeld voor `openapi/petstore.yaml` |
| --- | --- | --- |
| service | bestandsnaam, PascalCase, `Service` erachter als het er nog niet staat | `PetstoreService` |
| namespace | de servicenaam, tenzij geconfigureerd | `PetstoreService` |
| package | de namespace, lower-case | `petstoreservice` |

De suffix is instelbaar met `ServiceNameSuffix` (standaard `"Service"`). De controle is een simpele
`EndsWith`, dus `PetService` blijft `PetService` en wordt geen `PetServiceService`.

### 4.3 Alle opties

Elke optie is een named argument op `[OpenApiToGrpc]`. De kolom **gelezen?** zegt of de generator de waarde
werkelijk gebruikt; een schakelaar die niets doet is erger dan geen schakelaar.

**Emissie**

| Optie | Standaard | Gelezen? | Effect |
| --- | --- | --- | --- |
| `EmitProtoFile` | `true` | ja | `{hint}.proto.cs` met `{Service}Proto.Text` |
| `EmitClient` | `true` | ja | de gemakkelijke `{Service}Client`; de geneste client blijft altijd |
| `EmitServer` | `true` | ja | `{Service}Base`; uitzetten alleen werkt niet, want `BindService` verwijst ernaar |
| `EmitDependencyInjection` | `true` | ja | `AddSharpPortico{Service}()` |
| `EmitGeneratedCodeAttribute` | `true` | **nee** | elk gegenereerd type krijgt altijd `[GeneratedCode("SharpPortico", "2.1.1")]`; enums niet |
| `UseFileScopedNamespaces` | `true` | **nee** | de uitvoer gebruikt altijd een block-scoped namespace |

**Streaming en paginering**

| Optie | Standaard | Gelezen? | Effect |
| --- | --- | --- | --- |
| `RespectStreamingHints` | `true` | ja | respecteert `x-grpc-streaming` en de grote-body-heuristiek |
| `LargePayloadStreamingThresholdBytes` | `1_000_000` | ja | een `POST`-body op of boven deze schatting wordt client-streaming |
| `DetectPagination` | `true` | ja | herkent pagina-/cursorparameters |
| `PaginationPageParameter` | `"page"` | ja | naam die als paginanummer telt |
| `PaginationLimitParameter` | `"limit"` | ja | naam die als paginagrootte telt |
| `PaginationCursorParameter` | `"cursor"` | ja | cursor; maakt de RPC server-streaming |
| `PaginationNextPageTokenParameter` | `"next_page_token"` | ja | token; maakt de RPC server-streaming |

De vergelijking gebeurt tegen de **proto-namen** van de requestvelden, case-insensitief. Een queryparameter
`pageSize` matcht dus niet met `limit`; zet `PaginationLimitParameter = "page_size"` als je contract die
spelling gebruikt.

**Mapping en fouten**

| Optie | Standaard | Gelezen? | Effect |
| --- | --- | --- | --- |
| `EmitDiagnosticsForUnmappableConstructs` | `true` | ja | meldt `SP2000` voor nullable arrays en elementen |
| `EmitGoogleRpcStatusWrapper` | `true` | ja | zonder succesrespons een `{Method}Error`-bericht met `code` en `message` |
| `MapEnumsToProtobufEnums` | `true` | **nee** | enums zijn altijd protobuf-enums |
| `Default4xxStatus` / `Default5xxStatus` | `InvalidArgument` / `Internal` | **nee** | de gatewaytabel is vast (§8) |
| `MessageNaming` / `MethodNaming` | `PascalCase` | **nee** | naming ligt vast in §5 |
| `StripApiVersionFromServiceName` | `true` | **nee** | een `v1`-segment wordt nooit gestript; noem de service expliciet |

**Authenticatie, proxy en overig**

| Optie | Standaard | Gelezen? | Effect |
| --- | --- | --- | --- |
| `GenerateAuthMetadataHelpers` | `true` | ja | `{Service}Auth` met `Create…Metadata` per security scheme |
| `GenerateAuthInterceptors` | `true` | ja | `{Service}AuthInterceptor` |
| `EnableProxyGeneration` | `false` | ja | `{Service}Proxy : {Service}Base` |
| `ProxyBaseUrl`, `ProxyApiKeyHeaderName`, `ProxyCacheTtlSeconds`, `ProxyBypassCacheMetadataKey`, `ProxyClientKeyHeaderName`, `ProxyClientKeyMode`, `ProxyAuditEnabled` | — | **nee** | geaccepteerd, maar de proxy leest de equivalente waarden uit `ProxyOptions` bij run time (§8) |

De auth-opties doen niets zonder `components.securitySchemes`; de proxy-opties doen niets zonder
`EnableProxyGeneration`.

### 4.4 Een attribuut met opties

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

De `AdditionalFiles`-route gebruikt vaste, verstandige standaarden: alle vier `Emit*`-schakelaars aan,
streaming en paginering aan, proxy uit. `SharpPorticoOptions` bestaat als klasse met dezelfde properties,
maar de generator leest hem **niet**: alleen de named arguments van het attribuut bereiken de pipeline.


---

## 5. De mapping, met voorbeelden

Deze paragraaf is de kern: wat wordt een OpenAPI-construct in protobuf en C#? De regels komen uit de manual
(hoofdstukken 7–17); de voorbeelden zijn de fixtures in [`docs/manual/fixtures`](manual/fixtures) en de samples.

### 5.1 Twee namen voor elk veld

Elk veld heeft een C#-naam en een proto-naam:

| OpenAPI-property | C#-lid | `.proto`-veld |
| --- | --- | --- |
| `petId` | `PetId` | `pet_id` |
| `x-rate-limit` | `XRateLimit` | `x_rate_limit` |
| `snake_case` | `SnakeCase` | `snake_case` |
| `2fa` | `N2fa` | `_2fa` |
| `status.code` | `StatusCode` | `status_code` |
| `URL` | `URL` | `u_r_l` |

De C#-regel (`SanitizePascal`) houdt letters en cijfers, gooit andere tekens weg en maakt het teken ná een
scheidingsteken hoofdletter. Een acroniem blijft staan: `URL` blijft `URL`. De proto-regel (`ToProtoName`)
maakt alles lower-case, vervangt `_ - . spatie :` door `_`, en zet een `_` vóór een hoofdletter die op een
kleine letter volgt. Daarom wordt `URL` `u_r_l`; wil je `url`, schrijf dan `url`.

Een RPC heet naar `operationId`, door `SanitizePascal`:

| `operationId` | RPC |
| --- | --- |
| `listPets` | `ListPets` |
| `get-pet-by-id` | `GetPetById` |
| `Pets_Create` | `PetsCreate` |
| ontbreekt | `Op0POST` (index en verb) |

De wrappers heten altijd `{Rpc}Request` en `{Rpc}Response`; een inline body wordt `{Rpc}Body`, een inline
response-object `{Rpc}Data`, een inline array-element `{Rpc}Item`, en de foutwrapper `{Rpc}Error`. Een
component behoudt zijn naam (`pet_summary` → `PetSummary`).

### 5.2 Scalars en formats

| OpenAPI `type` | `format` | Protobuf | C# |
| --- | --- | --- | --- |
| `string` | alles behalve `binary`/`byte` | `string` | `string` |
| `string` | `binary` | `bytes` | `ByteString` |
| `string` | `byte` | `bytes` | `ByteString` |
| `integer` | geen | `int32` | `int` |
| `integer` | `int64` | `int64` | `long` |
| `integer` | iets anders (`uint32`, `int16`, …) | `int32` | `int` |
| `number` | `float` | `float` | `float` |
| `number` | geen, `double` of anders | `double` | `double` |
| `boolean` | — | `bool` | `bool` |
| onbekend of leeg | — | `string` | `string` |

`date-time`, `uuid`, `date`, `email` en `uri` blijven **string**. Protobuf heeft die types niet, en de
generator gokt niet: `date-time` kan RFC 3339, lokale tijd met offset of alleen een datum zijn. Conversie naar
`DateTimeOffset` of `Guid` hoort bij de rand van je applicatie.

Praktisch gevolg: gebruik `int64` voor identifiers en aantallen die kunnen groeien. Een `format: uint32` met
waarden boven `2_147_483_647` loopt over in de gegenereerde `int`.

### 5.3 Objecten, arrays en samenstelling

Een object met `properties` wordt een bericht met één veld per property, in declaratievolgorde, genummerd
vanaf 1.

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

- **Array** → `repeated`. Een array-response wordt `repeated Pet items`; een array-property wordt een
  repeated veld op het bericht.
- **`$ref` naar een object** → een berichtveld. **`$ref` naar een enum** → een enumveld.
- **Vrij object** (`type: object` zonder `properties`) → `google.protobuf.Struct`. Er is geen
  `map<string, T>`: ook `additionalProperties: { type: integer }` wordt `Struct`.
- **Wildcard-waarde** (`type: [object, array]`, of een tuple met verschillende positietypes) →
  `google.protobuf.Value`. `Struct` betekent "een object waarvan ik de leden niet beschrijf"; `Value`
  betekent "een waarde waarvan ik het type niet beschrijf".
- **`allOf`** → leden worden samengevoegd, in volgorde, en daarna de eigen `properties`. De mapper
  dedupliceert niet: staat een property in twee leden, dan komt hij twee keer voor. Een component die
  helemaal één `$ref` is, wordt een **leeg bericht**; proto3 heeft geen type-alias.
- **`oneOf` / `anyOf`** → afgeplat: één `string kind = 1`-discriminator plus de velden van de eerste keuze
  die properties heeft. Ook dit is verlies, en het staat in §5.8.
- **Inline object onder een property** wordt benoemd maar in 2.1.1 **niet uitgezonden**. Declareer het als
  component en gebruik `$ref`. Een inline object als request-body of response wél: dat wordt `body` of `data`.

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

De regels:

1. Een enum als component behoudt zijn naam (`WidgetKind`).
2. Een inline enum heet naar de property plus `Enum` (`status` → `StatusEnum`).
3. C#-leden zijn PascalCase (`Available`), proto-leden upper-case met underscores (`AVAILABLE`).
4. String-leden worden genummerd vanaf 0 in declaratievolgorde; numerieke leden behouden hun nummer
   (`1` → `N1`).

Twee inline enums met dezelfde naam en dezelfde leden zijn één type en worden gedeeld. Verschillen de leden,
dan probeert de mapper een afgeleide naam (`StatePurged`); lukt dat niet, dan is het een weigering (`SP2007`).
Een numerieke enum die bij 1 begint, compileert in C# maar wordt door `protoc` afgekeurd: proto3 eist een
nulwaarde. Voeg er een `0`-lid aan toe als de descriptor moet compileren.


### 5.5 Requests, responses en bodies

Een requestbericht bevat, in deze volgorde:

1. één veld per path-, query- en headerparameter, in declaratievolgorde;
2. de request-body als `body`, als die er is.

De locatie van een parameter (`path`, `query`, `header`, `cookie`) verandert het type niet en wordt niet in
de descriptor bewaard. `required: true` voegt geen validatie toe: een ontbrekende parameter leest als de
standaardwaarde.

De response hangt af van de succesresponse — de eerste van `200`, `201`, `204` of `default`:

| Succesresponse | Responsebericht |
| --- | --- |
| `$ref`-schema | `{ Pet data = 1; }` |
| inline object | `{ {Rpc}Data data = 1; }` |
| array | `{ repeated Pet items = 1; }` |
| `application/octet-stream` | `{ bytes body = 1; }` |
| geen content | `{ bool has_value = 1; }` |
| helemaal geen succesresponse | `{ {Rpc}Error error = 1; }` |

Een `204` is een geldige response en levert `has_value`; hij is geen fout. Een request zonder parameters en
zonder body krijgt ook `bool has_value = 1`, zodat het bericht niet leeg is.

Een `required: true`-body maakt het veld niet verplicht: een berichtveld is op de wire altijd optioneel. De
server ziet `null` als er niets is gestuurd, en dat is de controle die `PetServiceImpl` doet:

```csharp
if (request.Body is null) throw new RpcException(new Status(StatusCode.InvalidArgument, "body required"));
```

### 5.6 Presence: `nullable` wordt `optional`

Een scalair met `nullable: true` (of in 3.1 een type-array `[string, "null"]`) wordt een proto3
`optional`-veld met `Has…`/`Clear…`-leden. Daardoor blijven "nooit gestuurd" en "op de standaardwaarde gezet"
verschillende antwoorden:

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

Dit is de gegenereerde vorm uit `samples/NativeAotExample` (`fleet-3.1.g.cs`). Een paar gevolgen:

```csharp
var absent = new Vehicle();
var set = new Vehicle { Callsign = "" };

absent.HasCallsign;      // false
set.HasCallsign;         // true - ook bij een lege string
absent.Equals(set);      // false - dezelfde waarde, ander veld
set.Clone().HasCallsign; // true  - Clone kopieert presence
```

De regel geldt voor enkelvoudige scalars, enums en `bytes`. Een **berichtveld** heeft die leden niet nodig
(en krijgt ze niet): een bericht is al afwezig tot je het zet. Een **repeated** veld kan het niet: een
sequence heeft geen "niet gezet"-toestand. Zo'n contract wordt nog steeds gemapt, en het verlies wordt als
`SP2000` gemeld.

### 5.7 RPC-soorten en paginering

Elke operatie wordt één RPC; geen enkele HTTP-methode wordt overgeslagen.

| Soort | `.proto` | Trigger |
| --- | --- | --- |
| unary | `rpc X (Req) returns (Resp);` | standaard |
| server-streaming | `rpc X (Req) returns (stream Resp);` | `x-grpc-streaming: server`, of een cursor/next-token-parameter |
| client-streaming | `rpc X (stream Req) returns (Resp);` | `x-grpc-streaming: client`, of een grote `POST`-body |
| bidirectioneel | `rpc X (stream Req) returns (stream Resp);` | `x-grpc-streaming: bidi` |

De hint staat op de operatie en wordt case-sensitief vergeleken; alles anders dan `client`, `server` of `bidi`
maakt de RPC unary. `RespectStreamingHints = false` negeert de hint volledig.

```yaml
post:
  operationId: uploadReadings
  x-grpc-streaming: client
```

De grote-body-heuristiek is bewust grof: met `RespectStreamingHints` aan en geen expliciete hint wordt een
`POST` waarvan de body op of boven `LargePayloadStreamingThresholdBytes` (standaard 1 MB) wordt geschat,
client-streaming. Een object-body telt 64 bytes per property, al het andere 256 bytes. Alleen `POST` doet mee;
een grote `PUT` of `PATCH` blijft unary.

Paginering verandert soms de soort. `DetectPagination` kijkt naar de **proto-namen** van de requestvelden:

| Velden | Gevolg |
| --- | --- |
| `page` en/of `limit` | `HasPagination = true`; de soort blijft unary |
| `cursor` of `next_page_token` | `HasPagination = true`; de soort wordt server-streaming, tenzij er een expliciete hint is |
| geen | niets |

Paginering voegt géén velden toe en genereert geen loop: het markeert de RPC en kan de soort veranderen. Wil
je een cursor-API unary houden, zet dan `x-grpc-streaming: unary`.


### 5.8 OpenAPI 3.1

Een 3.1-document wordt vóór het mappen herschreven naar het 3.0-equivalent. Dat is geen stilzwijgen: de build
meldt `SP1002` en noemt per construct wat er niet in protobuf past (`SP1003`). De fixture
`samples/NativeAotExample/openapi/fleet-3.1.yaml` gebruikt ze allemaal:

| 3.1-construct | Voorbeeld | Wordt |
| --- | --- | --- |
| type-array met `null` | `callsign: { type: [string, "null"] }` | `optional string` + `HasCallsign`/`ClearCallsign` |
| `const` | `kind: { const: truck }` | `KindEnum` met één lid `Truck` |
| multi-type union | `telemetry: { type: [object, array] }` | `google.protobuf.Value` |
| tuple | `bounds: { prefixItems: [string, integer] }` | `repeated google.protobuf.Value` |
| `contentEncoding` | `manifest: { contentEncoding: base64 }` | `bytes` (`ByteString`) |
| `$defs` | `$ref: "#/$defs/ServiceWindow"` | het bericht `ServiceWindow`, gehoist naar `components/schemas` |
| `webhooks` | `vehicleRetired.post` | een gewone RPC `OnVehicleRetired` |
| `exclusiveMinimum` | `modelYear: { exclusiveMinimum: 0 }` | `int` — de grens wordt niet als type bewaard |

De build van dat sample meldt (paden ingekort):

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

Het zijn **warnings op een geslaagde mapping**: het contract bouwt, en de diagnostics zijn de administratie van
wat de mapping heeft verbreed. `SP1002` en `SP1003` zijn niet met een optie te dempen; alleen `SP2000` valt
onder `EmitDiagnosticsForUnmappableConstructs = false`.

### 5.9 Wat niet meekomt

De grens tussen een HTTP-contract en een protobuf-contract is echt. Deze dingen staan **niet** in de
descriptor of de gegenereerde types:

| HTTP/OpenAPI | In de gegenereerde wereld |
| --- | --- |
| HTTP-methode en pad | niet aanwezig; de CLI en de proxy bewaren ze op het RPC-model |
| statuscodes | niet aanwezig; fouten worden `RpcException`, de mapping bestaat alleen in de gateway |
| `format: date-time`, `uuid`, `email` | gewone `string`; geen `Timestamp` of `Guid` |
| `map<string, T>` | `google.protobuf.Struct` |
| inline object onder een property | benoemd maar niet uitgezonden in 2.1.1; gebruik `$ref` |
| `oneOf`/`anyOf` | afgeplat met een `string kind`-discriminator |
| `allOf` met dubbele property | twee velden, geen deduplicatie; een alias van één `$ref` wordt een leeg bericht |
| nullable array of element | `repeated`, en het verlies wordt `SP2000` |
| `description`, `example`, `default` | niet in de descriptor |
| `required`, `minimum`, `maximum`, `pattern` | geen validatie in de gegenereerde code |
| media types | alleen de eerste met een schema; `application/octet-stream` krijgt speciale behandeling |
| headers en cookies | gewone requestvelden, zonder hun HTTP-betekenis |

Dat is geen lijst om omheen te werken; het is de reden dat proxy-modus bestaat (§8). Voor meer detail:
manual-hoofdstuk 17 en [`docs/presence.md`](presence.md).


---

## 6. De server

### 6.1 De contractklasse

`PetService` is een `static partial class` met alles wat de service beschrijft. Dit is de gegenereerde vorm
(versie 2.1.1, namespace uit het sample):

```csharp
public const string ServiceFullName = "sharpportico.samples.minimalapi.generated.PetService";

public static readonly Grpc.Core.Method<ListPetsRequest, ListPetsResponse> Method_ListPets =
    new(Grpc.Core.MethodType.Unary, ServiceFullName, "ListPets",
        MarshallerFor<ListPetsRequest>(), MarshallerFor<ListPetsResponse>());

public static ServerServiceDefinition BindService(PetServiceBase serviceBase) { … }

public static void BindService(ServiceBinderBase serviceBinder, PetServiceBase serviceImpl) { … }
```

De methodenaam in de descriptor is de RPC-naam (`ListPets`), niet de C#-methodenaam. De servicenaam is
`{package}.{Service}`. Beide zijn zichtbaar voor een gRPC-caller.

De marshallers worden met `Grpc.Core.Marshallers.Create` gebouwd uit een serialize- en deserialize-delegate:
schrijven via `CodedOutputStream`, lezen via `CodedInputStream`. Geen reflectie, geen descriptor. Elk
methodedescriptor is `static readonly`, dus het marshallerpaar wordt één keer per RPC gemaakt.

Twee `BindService`-overloads, omdat er twee hosts zijn:

| Overload | Gebruikt door |
| --- | --- |
| `BindService(PetServiceBase)` → `ServerServiceDefinition` | `Grpc.Core.Server` |
| `BindService(ServiceBinderBase, PetServiceBase)` → `void` | `MapGrpcService` van grpc-dotnet |

De basisklasse draagt `[BindServiceMethod(typeof(PetService), "BindService")]`; zo vindt grpc-dotnet de tweede
overload. De eerste is wat een `Grpc.Core`-host aanroept:

```csharp
var server = new Server
{
    Services = { PetService.BindService(new PetServiceImpl()) },
    Ports = { new ServerPort("localhost", 50051, ServerCredentials.Insecure) }
};
server.Start();
```

### 6.2 De basisklasse

`PetServiceBase` is abstract en heeft één virtual per RPC, in de vorm die de soort vereist:

| Soort | Lid om te overschrijven | Standaard |
| --- | --- | --- |
| unary | `Task<Resp> XAsync(Req request, ServerCallContext context)` | gooit `Unimplemented` |
| server-streaming | `Task X(Req request, IServerStreamWriter<Resp> stream, ServerCallContext context)` | rondt af |
| client-streaming | `Task<Resp> X(IAsyncStreamReader<Req> stream, ServerCallContext context)` | gooit `Unimplemented` |
| bidi | `Task X(IAsyncStreamReader<Req> in, IServerStreamWriter<Resp> out, ServerCallContext context)` | rondt af |

Voor unary zijn er twee doorgeefleden: `XHandler` (voor de `Grpc.Core`-binding) en `X` (voor grpc-dotnet, dat
op de RPC-naam bindt). Beide roepen `XAsync` aan; het overschrijven van `XAsync` is dus genoeg. Overschrijf je
`X` in plaats van `XAsync`, dan gaat de `Grpc.Core`-route eraan voorbij.

De standaarden zijn bewust verschillend. Een niet-geïmplementeerde unary RPC moet luid falen, want de caller
verwacht een antwoord. Een niet-geïmplementeerde stream mag netjes eindigen, want een lege stream is een
geldig antwoord.

### 6.3 Fouten en de call-context

Een handler meldt een fout met `RpcException` en een `Status`:

```csharp
if (!_pets.TryGetValue(request.PetId, out var pet))
    throw new RpcException(new Status(StatusCode.NotFound, $"pet {request.PetId} not found"));
```

Dat is het enige foutkanaal: er is geen error-return en geen error-veld op een response. Gangbare codes zijn
`InvalidArgument`, `NotFound`, `PermissionDenied`, `FailedPrecondition` en `Internal`. De HTTP-status uit het
OpenAPI-document kiest er geen voor je; de omgekeerde mapping bestaat alleen in de gateway (§8).

`ServerCallContext` geeft je:

- `CancellationToken` — geannuleerd bij client-cancel of deadline; geef hem door aan je I/O;
- `RequestHeaders` en `ResponseTrailers` — de gRPC-metadata, inclusief auth-headers;
- `Peer`, `Host`, `Method` en `Deadline` — transportinformatie;
- `WriteResponseHeadersAsync` — voor server-streaming die metadata vóór het eerste bericht wil sturen.


### 6.4 Hosten op ASP.NET Core

```csharp
builder.Services.AddGrpc();
builder.Services.AddScoped<PetServiceBase, PetServiceImpl>();

var app = builder.Build();
app.MapGrpcService<PetServiceBase>();
```

`AddGrpc` levert het HTTP/2-endpoint en de marshallers; de gegenereerde binder levert de methodes. DI voor de
implementatie komt via de constructor, omdat grpc-dotnet de service per call uit de request-scope haalt.

De gegenereerde `AddSharpPorticoPetService()` is **alleen voor de client**: hij registreert een singleton
`PetServiceClient` op een `GrpcChannel` die je zelf al hebt geregistreerd.

```csharp
builder.Services.AddSingleton(GrpcChannel.ForAddress("https://localhost:5001"));
builder.Services.AddSharpPorticoPetService();
```

Een serverregistratie bestaat niet, en terecht: het servertype is jouw implementatie, niet een gegenereerd
type. Een `AddSharpPortico…` die een lifetime voor `PetServiceImpl` gokt, is voor de helft van de gebruikers
fout.

### 6.5 Threading en lifetime

Een handler kan gelijktijdig worden aangeroepen. De basisklasse en de gegenereerde berichten houden geen
state, dus concurrency is volledig je implementatie's zorg. Het sample gebruikt een `Dictionary<long, Pet>`
zonder slot: goed voor één client, fout voor een server. Gebruik in het echt een concurrent collectie of een
lock, en stop geen scoped service in een singleton.

Server-streaming- en bidi-handlers leven zolang de stream duurt. Laat ze `context.CancellationToken`
observeren, anders blijft een loop schrijven naar een dode stream tot de volgende write faalt.

### 6.6 Wat de server niet heeft

- **Geen HTTP-transcoding.** `MapGrpcService` serveert gRPC (en gRPC-Web als je dat configureert), geen REST.
  De OpenAPI-paden zijn geen routes op deze server; daarvoor is de proxy (§8).
- **Geen autorisatiebeleid.** De auth-hulpjes genereren metadata en een interceptor voor de client; de server
  leest headers en beslist.
- **Geen health-, reflection- of metrics-service.** Voeg `Grpc.HealthCheck`, `Grpc.AspNetCore.Server.Reflection`
  (werkt niet zonder descriptors) of OpenTelemetry zelf toe.
- **Geen interceptors.** Een serverinterceptor registreer je bij de host; de gegenereerde binder staat hem
  niet in de weg.


---

## 7. De client

### 7.1 Twee clients, één descriptor

Elke service krijgt twee clienttypes in hetzelfde bestand:

- `PetService.PetServiceClient` — het lage niveau, zoals `protoc` het zou genereren;
- `PetServiceClient` — de gemakkelijke variant die daarvan erft.

```csharp
using var channel = GrpcChannel.ForAddress("http://localhost:50051");
var client = PetServiceClient.Create(channel);

var pet = await client.GetPetAsync(1);          // long -> GetPetResponse
var data = await client.GetPetDataAsync(1);     // long -> Pet
```

`Create` heeft twee overloads: één voor `GrpcChannel` en één voor `ChannelBase`. De tweede gooit
`NotSupportedException` als het argument geen `GrpcChannel` is, want de gegenereerde constructors hebben er
een nodig. Een test die een `CallInvoker` wil gebruiken, gaat dus niet via `Create`.

### 7.2 Overloads van de gemakkelijke client

Voor elke unary RPC genereert de client maximaal vier overloads:

| Voorwaarde | Overload |
| --- | --- |
| altijd | `Task<Resp> XAsync(Req request, Metadata? headers = null, CancellationToken ct = default)` |
| request heeft precies één veld | `Task<Resp> XAsync(T value, CancellationToken ct = default)` |
| response heeft precies één veld | `Task<T> X{Field}Async(Req request, CancellationToken ct = default)` |
| beide | `Task<T> X{Field}Async(T value, CancellationToken ct = default)` |

"Precies één veld" sluit het synthetische `has_value` uit. De parameternaam is de veldnaam met een kleine
eerste letter (`PetId` → `petId`), en de respons-overload heet naar de RPC plus het veld (`GetPetDataAsync`),
niet generiek `GetAsync`. Een repeated responseveld telt als één veld: je krijgt de hele
`RepeatedField<T>`, niet één element.

Voor de petstore zijn dit de gegenereerde overloads (geverifieerd in `petstore.g.cs`):

```csharp
Task<GetPetResponse> GetPetAsync(long petId, CancellationToken ct = default);
Task<Pet> GetPetDataAsync(long petId, CancellationToken ct = default);
Task<CreatePetResponse> CreatePetAsync(Pet body, CancellationToken ct = default);
Task<Pet> CreatePetDataAsync(Pet body, CancellationToken ct = default);
Task<RepeatedField<Pet>> ListPetsItemsAsync(ListPetsRequest request, CancellationToken ct = default);
```

De `headers`-parameter is per-call metadata. Het is ook de enige manier om de response-cache van de proxy voor
één call te omzeilen (§8), en daarom staat hij op de request-object-overload en niet alleen in `CallOptions`.

### 7.3 Het lage niveau: deadlines, `CallOptions`, streams

De geneste client heeft per RPC een paar overloads: één die `CallOptions` uit named arguments bouwt, en één
die `CallOptions` als geheel neemt.

```csharp
public virtual AsyncUnaryCall<ListPetsResponse> ListPetsAsync(
    ListPetsRequest request, Metadata? headers = null, DateTime? deadline = null,
    CancellationToken cancellationToken = default)
    => ListPetsAsync(request, new CallOptions(headers, deadline, cancellationToken));
```

De `CallOptions`-overload gebruik je als deadline, `WriteOptions` of per-call credentials precies moeten
zijn. De gemakkelijke client zet **geen deadline** en zijn overloads nemen er ook geen; een call zonder
deadline wacht tot de transportlaag opgeeft. Voor user-facing calls is dat bijna nooit wat je wilt:

```csharp
var lowLevel = new PetService.PetServiceClient(channel);
var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(5));
var response = await lowLevel.ListPetsAsync(new ListPetsRequest(), options);
```

Streaming heeft de gebruikelijke vormen:

| Soort | Call-type | Methode |
| --- | --- | --- |
| unary | `AsyncUnaryCall<Resp>` | `XAsync(Req, …)` |
| server-streaming | `AsyncServerStreamingCall<Resp>` | `X(Req, …)` |
| client-streaming | `AsyncClientStreamingCall<Req, Resp>` | `X(…)` |
| bidi | `AsyncDuplexStreamingCall<Req, Resp>` | `X(…)` |

Alleen unary heeft `Async` in de naam. De gemakkelijke client voegt per streaming-RPC een `XStream(…)` toe
die hetzelfde call-object teruggeeft, zodat je met één clienttype alle soorten kunt aanroepen:

```csharp
var call = client.ListEventsStream(new ListEventsRequest());
await foreach (var page in call.ResponseStream.ReadAllAsync())
{
    // één responsbericht per iteratie
}
```


### 7.4 De channel is van jou

Niets in de gegenereerde client kiest een adres: de `servers`-sectie wordt genegeerd en er is geen
standaard-endpoint. De channel is waar transportkeuzes leven:

```csharp
using var channel = GrpcChannel.ForAddress("https://api.example.com", new GrpcChannelOptions
{
    MaxReceiveMessageSize = 16 * 1024 * 1024,
    MaxSendMessageSize = 16 * 1024 * 1024,
    HttpHandler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true }
});
```

Een `GrpcChannel` is thread-safe, langlevend en duur om te bouwen: één per proces of per doel, en delen. De
client is stateless buiten zijn `CallInvoker`, dus één instantie per channel volstaat.

### 7.5 DI

```csharp
builder.Services.AddSingleton(GrpcChannel.ForAddress("https://localhost:5001"));
builder.Services.AddSharpPorticoPetService();
```

De extensie registreert één singleton `PetServiceClient` op de geregistreerde `GrpcChannel`. Registreer je
geen channel, dan faalt de resolutie met de standaard DI-fout — dat is bewust: de generator kiest geen adres.

### 7.6 Authenticatie

Als het document `components.securitySchemes` declareert, genereert SharpPortico twee dingen:

```csharp
public static class PetServiceAuth
{
    public static Metadata CreateBearerTokenMetadata(string token)
        => new() { { "authorization", $"Bearer {token}" } };

    public static Metadata CreateApiKeyMetadata(string key)
        => new() { { "x-api-key", key } };
}
```

en een interceptor die de credential aan elke call toevoegt:

```csharp
var invoker = channel.Intercept(new PetServiceAuthInterceptor(() => tokenProvider.GetToken()));
var client = new PetService.PetServiceClient(invoker);
```

De factory is een `Func<string?>` zodat een geroteerd token bij de volgende call wordt opgepakt; `null` of
`""` stuurt de call ongeauthenticeerd. De interceptor kopieert bestaande metadata en voegt de scheme-entries
toe; hij overschrijft een bestaande `authorization` niet maar zet er een tweede naast, en dat keuren servers
meestal af. Geef een call dan liever zelf zijn credential mee via de helper.

De grenzen, eerlijk opgeschreven:

- **Eén credential voor alle schemes.** De factory levert één string, en de interceptor zet die onder elke
  scheme-sleutel. Een contract dat een bearer-token én een API-key combineert, kan met de interceptor niet
  twee verschillende waarden sturen; de helpers kunnen dat wel (één call per scheme).
- **Query-API-keys zijn in de helper fout benoemd.** Voor `in: query` gebruikt de interceptor de
  queryparameternaam; `CreateApiKeyMetadata` zendt altijd `x-api-key` uit. Behandel de helper als header-only.
- **Twee schemes van dezelfde soort botsen.** De helpernaam is per soort vast, dus twee `apiKey`-schemes
  leveren twee keer `CreateApiKeyMetadata` op en het bestand compileert niet.
- **Basic is niet ondersteund.** Het wordt een `Unknown`-scheme met een metadata-entry op schemanaam; dat is
  niet wat een HTTP Basic-server verwacht.
- **Niets wordt vernieuwd of gevalideerd.** OAuth2-flows, token-endpoints en scopes zijn documentatie. De
  applicatie bezit acquisitie en renewal; de generator formatteert alleen wat hij krijgt. Aan de serverkant
  is er geen filter of policy.

Voor meer dan één bearer-token of één API-key is de gegenereerde auth een startpunt, geen oplossing. De
eerlijke route is dan `GenerateAuthInterceptors = false` en één eigen interceptor die de echte regels kent.


---

## 8. Proxy-modus: gRPC vóór een REST-API

Proxy-modus genereert `{Service}Proxy : {Service}Base`: een gRPC-service die elke unary call beantwoordt
door de REST-service uit het OpenAPI-document aan te roepen. Het is het enige gegenereerde type dat een
HTTP-request doet, en het enige waarvan het gedrag van run-time-opties afhangt.

### 8.1 Aanzetten

`EnableProxyGeneration` (standaard `false`) voegt de proxyklasse toe. Je hebt `SharpPortico.Runtime` nodig
voor `ProxyOptions`, `IRestClient`, de cache, de key provider en de foutmapper.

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

Alleen `EnableProxyGeneration` verandert wat de build uitzendt. De andere proxy-properties worden
geaccepteerd maar niet door de emitter gelezen; de proxy leest de equivalente waarden uit `ProxyOptions` bij
run time. `ProxyAuditEnabled` is in het bijzonder **geen** schakelaar: auditing gebeurt wanneer je een
`IProxyAuditLogger` meegeeft.

### 8.2 De objectgraph

Niets wordt automatisch geregistreerd; de host bouwt de objectgraph. Dit is
[`samples/LegacyProxyExample/Program.cs`](../samples/LegacyProxyExample/Program.cs); de constanten `LegacyKey`,
`LegacyApiKeyHeader` en `LegacyRestPort` komen uit datzelfde bestand:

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

De gegenereerde constructor is (geverifieerd):

```csharp
public PetServiceProxy(
    SharpPortico.Proxy.ProxyOptions options,
    SharpPortico.Proxy.IRestClient rest,
    SharpPortico.Proxy.IProxyCache? cache = null,
    SharpPortico.Proxy.IKeyProvider? keys = null,
    SharpPortico.Proxy.IClientKeyValidator? validator = null,
    SharpPortico.Proxy.IProxyAuditLogger? audit = null)
```

`ProxyOptions.BaseUrl` wordt **niet** door de proxy gelezen: het adres zit in de `HttpRestClient`-constructor,
en daarom geeft het sample dezelfde string twee keer mee. Behandel `BaseUrl` als documentatie op het
options-object, niet als de schakelaar die de gateway verplaatst.

`HttpRestClient` heeft één extra optionele parameter: `compressRequests`. Staat hij aan, dan wordt de
requestbody gzip-gecomprimeerd en draagt het request `Content-Encoding: gzip`. Standaard staat hij uit, want
of de legacy-service gecomprimeerde bodies leest is een eigenschap van die service.

`AddSharpPorticoProxyCore(options)` registreert een `IHttpClientFactory`, een `IMemoryCache`, de options, een
config-gebaseerde `IKeyProvider`, de standaardcache en de auditlogger. Het registreert **niet** de proxy of
`IRestClient`; die zijn van jou.


### 8.3 De cache

De cache is gesleuteld op `{Service}/{Rpc}/{path}` plus elke query-entry in invoegvolgorde. Hij bewaart de
ruwe responsebytes en geeft ze terug zonder de legacy-service aan te roepen. Alleen `GET`-vormige RPC's worden
gecachet; `CacheReadsOnly` staat op het options-object maar wordt niet geconsulteerd, dus `false` zet
write-caching niet aan.

Een call omzeilt de cache met de metadata-entry `x-portico-bypass-cache: true`:

```csharp
var headers = new Metadata { { "x-portico-bypass-cache", "true" } };
await client.GetPetAsync(new GetPetRequest { PetId = 1 }, headers);
```

Er is geen invalidatie bij writes, geen variatie per client, geen `Vary` en geen negative caching. Een write
laat gecachte reads verouderen tot de TTL verloopt. Bij meer dan trivial write-verkeer kun je `NullProxyCache`
installeren of de TTL kort houden.

De demo-uitvoer van `samples/LegacyProxyExample` (geverifieerd) laat cache-hit en bypass zien:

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

De teller begint op 2 doordat de sample bij het starten de REST-service één keer probeert en de eerste
`GetPet(1)` daarna nog een call doet; de tweede `GetPet(1)` doet geen REST-call, de bypass wel.

### 8.4 Client-sleutels

`ProxyClientKeyMode` bepaalt hoe de inkomende gRPC-client zich identificeert:

| Mode | Gedrag |
| --- | --- |
| `None` | geen inkomende clientauth; de outbound key komt uit `IKeyProvider` |
| `Forward` | de inkomende sleutel wordt 1:1 de outbound `X-Api-Key` |
| `Own` | de inkomende sleutel wordt gevalideerd met `IClientKeyValidator`; daarna komt de outbound key uit `IKeyProvider` |

Een ongeldige sleutel in `Own` gooit `Unauthenticated`. Sleutels staan nooit hardcoded: gebruik
`IKeyProvider` (config, Key Vault, delegate) en voor `Own` een `UlidClientKeyValidator` met de toegestane
sleutels. De metadata-sleutel voor de inkomende client is `x-portico-key` (instelbaar met
`ClientKeyHeaderName`).

### 8.5 Audit

Geef een `IProxyAuditLogger` mee en elke call levert een `AuditEntry`:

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

`DefaultAuditLogger` schrijft naar `ILogger` met de regel
`[portico-audit] service=… rpc=… client=… peer=… cacheHit=… http=… at=…`. Voor een SIEM implementeer je de
interface zelf; het sample gebruikt een no-op (`NullAuditLogger`).

### 8.6 Wat er over de lijn gaat

Het request dat de legacy-service ziet is niet het request dat het OpenAPI-document beschrijft. Drie regels
verklaren bijna het hele verschil:

- **Elk enkelvoudig scalair veld wordt een queryparameter.** Pathparameters worden óók in het pad gezet, dus
  `GET /pets/{petId}` met `PetId = 7` wordt `/pets/7?PetId=7`. Een server die onbekende queryparameters
  negeert is prima; een strikte niet.
- **De namen zijn C#-veldnamen.** De querykey is `PetId`, niet `petId` of `pet_id`. De padvervanging is
  case-insensitief, dus `{petId}` wordt goed gevuld, maar de dubbele query-entry draagt de C#-spelling.
- **Alleen een `Body`-berichtveld is een body.** Een body die een scalar werd (`bytes body`) heeft geen
  serialisatiepad. Een request met path- en bodyvelden stuurt de body als `application/json`, ongeacht het
  medietype dat het contract declareerde.

Headerparameters worden hier queryparameters, omdat de parser niet bewaart waar een parameter vandaan kwam.
Berichtvelden worden overgeslagen: ze zijn geen path, query of body, tenzij het veld zelf de body is. Repeated
scalars worden niet overgeslagen, maar de gegenereerde `IsSet`-controle vergelijkt de collectie met `0`, dus
zo'n proxy compileert niet.

### 8.7 Wat er terugkomt

Elke 2xx is succes, welke successcode het document ook noemde. De body wordt als JSON geparseerd, ook als de
`Content-Type` iets anders zegt. Een 204 of een lege body laat het responsebericht op zijn standaarden, en
daarom bestaat het `has_value`-lid.

Een niet-2xx wordt `RpcException` met een gemapte code en de ruwe responsebody als `Detail`:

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
| anders | `Unknown` |

`403` wordt `Unauthenticated` en niet `PermissionDenied`; dat is een keuze van de mapper. Een `405`, `410` of
`418` is `Unknown`.


### 8.8 De JSON aan de gateway

De proxy gebruikt noch de serializer van `System.Text.Json`, noch protobuf's `JsonFormatter`: hij genereert per
bericht een schrijver en een lezer als C#, omdat de berichten geen descriptor hebben en het project AOT kan
worden gepubliceerd. De grammatica is dus die van SharpPortico, niet protojson:

| Wat | Geschreven als |
| --- | --- |
| keys | de **proto-naam** (`pet_id`, niet `petId`) |
| niet-optionele velden | altijd, ook de standaardwaarde (`0`, `""`, `[]`, `null`) |
| proto3 `optional`, gezet | de waarde |
| proto3 `optional`, niet gezet | `null` |
| enum | het nummer |
| 64-bit integer | een nummer (protojson zou een string schrijven) |
| `bytes` | een base64-string |

Twee gevolgen zijn belangrijk. Een legacy-API die camelCase verwacht ziet andere JSON dan het document
publiceert, en een niet-optioneel veld dat de caller nooit zette, komt als `0` of `""` aan — tenzij het
contract `nullable` was, want dan is het `optional` en wordt een niet-gezet veld `null`.

**Een echte fout in 2.1.1:** strings worden niet ge-escaped. `sb.Append('"').Append(value).Append('"')` is de
hele implementatie, dus een waarde met `"`, `\` of een newline levert ongeldige JSON op. Een contract waarvan
de strings aanhalingstekens kunnen bevatten, heeft een handgeschreven adapter nodig. Hetzelfde geldt voor
`NaN` en `Infinity`, die als kale tokens worden geschreven.

Bij het lezen worden keys **exact** op proto-naam en case-sensitive opgezocht. Een ontbrekende key laat de
standaardwaarde staan; een extra key wordt genegeerd; `null` op een niet-optioneel numeriek veld gooit; een
enum als string (`"available"`) gooit en wordt een `Internal`-gRPC-fout. Een malformed document gooit
`JsonException` op dezelfde manier. Heeft de wrapper precies één niet-sentinelveld, dan leest de parser de
body als dat veld (het `data`/`items`-geval).

### 8.9 Wat de gateway niet kan

- **Streaming.** Alleen unary RPC's worden overschreven. Een server-streaming RPC valt terug op de
  basisimplementatie en eindigt met een lege stream; client- en bidi-streaming gooien `Unimplemented`. Omdat
  paginering een list-operatie server-streaming kan maken, kan een gepagineerd contract een gateway-methode
  opleveren die stil niets teruggeeft.
- **Niet-JSON-payloads.** `application/octet-stream`, `multipart/form-data` en form-encoded bodies worden niet
  behandeld. Binaire requestvelden worden overgeslagen, binaire responsevelden niet geparseerd.
- **Headerparameters.** Ze worden queryparameters; een API die `X-Tenant` als header eist, ziet hem niet.
- **Annulering en deadlines.** `HttpRestClient.Send` is synchroon en geeft `CancellationToken.None` mee. Een
  client die de gRPC-call annuleert, annuleert het uitgaande HTTP-request niet; `HttpClient.Timeout` is de
  enige limiet.
- **Vrije en binaire velden.** `Struct`, `Value` en niet-optionele `bytes`-velden zorgen dat het gegenereerde
  proxybestand niet compileert.
- **Strikte JSON.** Zoals in §8.8: proto-namen, geen escaping, enum als nummer.

### 8.10 Een onmogelijke configuratie faalt bij startup

`AddSharpPorticoProxyCore` weigert een configuratie die anders bij de eerste call zou falen, en noemt de
property:

```csharp
var services = new ServiceCollection();
services.AddSharpPorticoProxyCore(new ProxyOptions { BaseUrl = "" });
// ArgumentException: SharpPortico proxy configuration: BaseUrl must be an absolute http or https URI, but is ''.
```

Gecontroleerd worden: `BaseUrl` is een absolute **http- of https**-URI, `ApiKeyHeaderName`,
`ClientKeyHeaderName` en `BypassCacheMetadataKey` zijn niet leeg, en `CacheTtl` is niet negatief. Het schema
is deel van de controle omdat op Unix een kaal pad (`/pets`) als absolute URI parseert (`file:///pets`); een
controle op "absolute" alleen accepteerde dat op Linux en verwierp het op Windows.


---

## 9. De opdrachtregel

`sharpportico` heeft één commando. Het draait dezelfde parser en dezelfde `ProtoEmitter` als de build, print
wat de mapping besloot, en schrijft optioneel de descriptor naar een bestand. Het genereert **geen C#**.

### 9.1 Installeren en gebruik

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

De hint is de `--service-name`-waarde, of de bestandsnaam zonder die optie; §9.3 laat de vier gevallen zien.

Opties zijn losse argumenten (`--out build`), niet `--out=build`; een waarde die aan de naam vastzit, wordt
als onbekend argument gemeld en exit 2. `--help` en `-h` printen de tekst en exit 0.

### 9.2 Een text-run

```bash
sharpportico generate samples\MinimalApiExample\openapi\petstore.yaml
```

Uitvoer (geverifieerd op Windows):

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

Het `spec:`-veld toont het pad **zoals je het opgaf**: met `/` op Linux, met `\` op Windows.

De `rpc:`-regel geeft het aantal; elke volgende regel is één operatie met de RPC-naam, de oorspronkelijke
HTTP-methode, het pad en de gekozen soort. Die vier kolommen zijn de hele contract-naar-RPC-beslissing op één
plek, wat de opdracht ook nuttig maakt in review als er geen bestand wordt geschreven.

### 9.3 `--out` en de bestandsnaam

De naam in een `--out`-map is `<hint>.proto`, waarbij de hint de `--service-name`-waarde is en, zonder die
optie, de bestandsnaam zonder extensie. Dit is met deze versie gecontroleerd:

| Commando | Geschreven bestand |
| --- | --- |
| `… generate petstore.yaml --out out/` | `out/petstore.proto` |
| `… generate petstore.yaml --service-name PetService --out out/` | `out/PetService.proto` |
| `… generate petstore.yaml --service-name Pet --out out/` | `out/Pet.proto` (de service heet `PetService`) |
| `… generate petstore.yaml --out out/contract.proto` | precies `out/contract.proto` |

Een pad dat op `.proto` eindigt, wordt dus letterlijk geschreven; anders is `--out` een map. De map wordt
aangemaakt als hij nog niet bestaat.

### 9.4 Een JSON-run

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

De bytes zijn deterministisch: UTF-8 zonder BOM, `\n`-regeleinden en precies één afsluitende newline. `spec`
is het pad **zoals je het opgaf**, dus op Windows met backslashes. Met `--out` komt er een `descriptor`-object
bij met het pad dat geschreven is.


### 9.5 Een geweigerd contract

Een contract dat niet mapt levert een `error`-diagnostic en exit 1. Met een spec waarin een operatie `getPet`
en een component `GetPetResponse` botsen, is de text-run (geverifieerd):

```text
error SP2005: SharpPortico cannot map 'artifacts\refusal.yaml': the message name 'GetPetResponse' is
produced twice - an operation derives its messages as '{OperationId}Request' and
'{OperationId}Response', so a component schema of that name collides. Rename one of the two
'artifacts\refusal.yaml' was not mapped; nothing was generated.
```

Dezelfde run met `--format json` schrijft één document naar stdout en exit 1:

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

De echte bytes escapen de apostrofs als `\u0027` en de foutregel is één lange regel; de inhoud is gelijk. Een
geweigerd contract produceert dus **wel** een document: de exitcode is de eerste poort, het document de tweede.
Er is geen `service`, `services` is leeg, en er is geen `descriptor` — dat is precies wat een gate leest.

### 9.6 Exitcodes en streams

| Code | Betekenis |
| --- | --- |
| `0` | het contract is gemapt; de samenvatting of het JSON-document is geschreven |
| `1` | het contract is geweigerd, of de run wierp een uitzondering |
| `2` | een usage-fout: geen commando, onbekend commando, ontbrekende spec, onbekend argument, slechte `--format`, bestand niet gevonden |

De streams zijn bewust gescheiden:

- in **text**-modus gaat de samenvatting naar stdout en gaan diagnostics naar stderr. Stdout naar een bestand
  redirecten houdt de diagnostics dus zichtbaar;
- in **json**-modus gaat het rapport als één document naar stdout. Een geweigerd contract levert dat document
  nog steeds, zodat een CI-stap stdout kan parsen zonder waarschuwingsregels te strippen.

Een **warning** verandert de exitcode niet. Een contract met `SP1003` of `SP2000` mapt en exit 0; de warnings
staan in het rapport voor een gate die erop wil falen.

### 9.7 In CI

Een contractgate is twee regels:

```bash
sharpportico generate openapi/petstore.yaml --format json > mapping.json
jq -e '.diagnostics | map(select(.severity == "error")) | length == 0' mapping.json
```

De eerste regel faalt al op een weigering (exit 1); de tweede maakt de fout expliciet zonder van de exitcode
af te hangen. Wil je ook op een specifieke waarschuwing falen, gebruik dan de compileroptie in de build:

```bash
dotnet build -warnaserror:SP2000
```

Voor een descriptor-diff tussen twee revisies schrijf je hem met `--out` en vergelijk je de bestanden: de
uitvoer is LF-genormaliseerd, dus een Windows- en een Linux-job produceren voor dezelfde input dezelfde bytes.

### 9.8 Wat de opdracht niet kan

- **Geen C#.** De descriptor en het rapport zijn de uitvoer; de berichten, de service en de proxy komen uit
  de generator tijdens een build.
- **Geen `validate`- of `mapping`-subcommando.** `generate` is het enige commando. Alleen valideren is
  `generate` zonder `--out`: het mapt, rapporteert en schrijft niets.
- **Eén bestand.** Geen glob of mapmodus; draai het in een loop voor meerdere documenten.
- **Geen mapping-opties.** Pagineringnamen, streaminghints en proxyschakelaars staan op hun builddefaults,
  omdat de CLI het work item via dezelfde `AdditionalFileRequest`-route bouwt. Een contract dat van een
  niet-standaardoptie afhangt, is niet exact vanaf de opdrachtregel te reproduceren.
- **Geen stdin.** Het eerste argument is een pad dat moet bestaan.

De belangrijkste daarvan is de mapping-opties: zet een build `DetectPagination = false` of
`RespectStreamingHints = false`, dan past de CLI nog steeds de standaard toe en kunnen de RPC-soorten in zijn
rapport afwijken van de gegenereerde code. De descriptortekst zelf komt uit dezelfde emitter, dus voor de
standaardconfiguratie zijn het bestand en de `{Service}Proto.Text`-const byte-for-byte gelijk.


---

## 10. Diagnostiek

Elke diagnostic heeft een `SP`-id, de categorie `SharpPortico` en een severity. De nummering volgt de fase:
**1xxx** is het document lezen, **2xxx** is mappen, **3xxx** is code uitzenden.

Ze komen via twee kanalen, met dezelfde ids en dezelfde tekst:

- **de compiler**, vanuit de source generator, op de bron die de specificatie declareerde;
- **de CLI**, vanuit `sharpportico generate`, in text-modus op stderr en in json-modus als `id`, `severity` en
  `message` in het document.

### 10.1 Severity betekent één ding

| Severity | Betekenis | Wat er gegenereerd is |
| --- | --- | --- |
| `error` | het contract kan niet worden gemapt naar code die compileert | **niets** voor die specificatie |
| `warning` | het contract is gemapt, en iets heeft de mapping niet intact overleefd | de code, met het verlies benoemd |

Een error is een weigering, geen deelresultaat: het geldige deel uitzenden zou een service opleveren die een
operatie mist of een bericht dat een ander schaduwt.

### 10.2 De ids

| Id | Severity | Wanneer | Wat je doet |
| --- | --- | --- | --- |
| `SP1000` | warning | de specificatie kon niet worden gelezen: ontbreekt, leeg, of geen geldige YAML/JSON | herstel het pad of de syntaxis |
| `SP1002` | warning | een OpenAPI **3.1**-document is door de 3.0-rewrite gelezen | niets — het is de melding dat de rewrite gebeurde; `SP1003` noemt elk construct |
| `SP1003` | warning | een 3.1-construct is gemapt en iets is niet overgekomen | accepteer de mapping, of wijzig het contract |
| `SP2000` | warning | een construct kon niet trouw worden gemapt: vandaag een nullable array of element | niets, tenzij de nullability belangrijk is |
| `SP2005` | **error** | twee verschillende berichten zouden dezelfde naam krijgen (meestal een schema dat botst met een `{OperationId}Request`/`Response`) | hernoem het schema of de operationId |
| `SP2006` | **error** | een propertynaam zou gelijk worden aan de naam van het omsluitende type (`CS0542`) | hernoem de property of het schema |
| `SP2007` | **error** | twee inline enums zouden dezelfde naam met verschillende leden krijgen | declareer er één als benoemd component |
| `SP2008` | **error** | een nullable property heeft een `Has…`/`Clear…`-lid nodig dat het schema al declareert | hernoem één van de twee properties |

`SP2001`–`SP2004` en `SP3000` staan in de registry maar worden door 2.1.1 niet gerapporteerd. Een id dat je in
een oude notitie ziet, hoeft dus niet meer te bestaan; [`docs/diagnostics.md`](diagnostics.md) zegt per id wat
er aan de hand is.

### 10.3 Een build op een waarschuwing laten falen

Warnings falen een build niet. Wil je dat `SP2000` of `SP1003` een pull request tegenhoudt, zet hem dan in
`WarningsAsErrors`:

```xml
<PropertyGroup>
  <WarningsAsErrors>$(WarningsAsErrors);SP2000;SP1003</WarningsAsErrors>
</PropertyGroup>
```

Of eenmalig op de opdrachtregel:

```bash
dotnet build -warnaserror:SP2000
```

`EmitDiagnosticsForUnmappableConstructs = false` demt alleen `SP2000`. Weigeringen (`SP2005`–`SP2008`) zijn
errors en zijn niet te dempen; dat is bewust, want een weigering die niet gemeld wordt is een build die faalt
zonder uitleg.

---

## 11. NativeAOT

De berichten, het contract en de client zijn reflection-free. `samples/NativeAotExample` bewijst dat door het
contract als native image te publiceren en daarna te draaien.

### 11.1 Projectinstellingen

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

### 11.2 Wat AOT-veilig is en wat niet

- **Veilig:** de gegenereerde berichten (handgeschreven `IMessage<T>`), het contract, de client, en
  `SharpPortico.Runtime` (dat met `<IsAotCompatible>true</IsAotCompatible>` bouwt, zodat de AOT- en
  trim-analyzers een reflectiepad in de pull request melden).
- **Niet AOT:** een **ASP.NET Core gRPC-server** met `MapGrpcService`. grpc-dotnet bindt de service bij
  startup via reflectie: het zoekt de binder en elke handler op. Dat is een eigenschap van grpc-dotnet, niet
  van de gegenereerde code.
- **Wel AOT:** de `Grpc.Core`-host. Dat is wat `samples/NativeAotExample` publiceert: één native binary die
  het gegenereerde contract serveert en de gegenereerde client in hetzelfde proces aanstuurt.

### 11.3 De run

Deze uitvoer is van `dotnet run --project samples/NativeAotExample` (geverifieerd):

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

De poort is willekeurig (`ReserveFreePort`), dus het nummer verschilt per run. De twee `dynamic code`-regels
rapporteren hoe de **build** is geconfigureerd, niet hoe het proces is gestart; wat bewijst dat de binary een
native image is, is de publish-stap, en wat bewijst dat de gegenereerde code een publish overleeft, is dat
deze run zijn checks haalt en `SMOKE TEST PASSED` print.


---

## 12. Recepten

Korte, complete antwoorden op dingen die na de snelstart komen. Elk recept verwijst naar code in deze
repository die door een build, test of sample wordt uitgeoefend.

### 12.1 Comprimeer wat de proxy verstuurt

De gegenereerde proxy roept `IRestClient` aan en bouwt er nooit zelf een; compressie is een eigenschap van het
transport dat de host bouwt — en van de service waarmee hij praat. Zet hem aan op het transport:

```csharp
using var httpClient = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
var rest = new HttpRestClient(httpClient, options.BaseUrl, compressRequests: true);
```

De legacy-service moet gzip kunnen lezen. Op ASP.NET Core is dat één middleware:

```csharp
builder.Services.AddRequestDecompression();
…
app.UseRequestDecompression();
```

Twee valkuilen: `compressRequests` staat **niet** op `ProxyOptions` (de transportlaag is van de host), en de
decompressiemiddleware verwijdert `Content-Encoding` zodra hij de body heeft gedecodeerd. Een handler die de
header daarna leest, ziet altijd een lege string. Leg hem vast in een middleware vóór de decompressor — dat
doet `samples/LegacyProxyExample/Program.cs`.

### 12.2 Een onmogelijke proxyconfiguratie bij startup laten falen

`AddSharpPorticoProxyCore` weigert een configuratie die niet kan werken, bij registratie en met de property
in de melding, in plaats van bij de eerste call:

```csharp
var services = new ServiceCollection();
services.AddSharpPorticoProxyCore(new ProxyOptions { BaseUrl = "https://corporate.example" });
```

Gecontroleerd: `BaseUrl` is een absolute http(s)-URI, de headernamen zijn niet leeg, en `CacheTtl` is niet
negatief. Zie `tests/SharpPortico.Tests/ProxyRegistrationTests.cs` voor één test per waarde.

### 12.3 De uitvoer op de taalversie van je consumenten compileren

Gegenereerde code is een deliverable, en de taalversie waarin hij wordt gelezen is de keuze van de
consument. De suite houdt de eigen uitvoer tegen beide einden aan:

```csharp
[Theory]
[InlineData(LanguageVersion.CSharp14)]   // de vloer: waarin de uitvoer is geschreven
[InlineData(LanguageVersion.CSharp15)]   // wat een net11.0-project standaard krijgt
public void The_Contract_Compiles_At_Every_Language_Version_A_Consumer_May_Pin(LanguageVersion languageVersion)
{
    var result = GeneratorTestDriver.Run(File.ReadAllText(PetstorePath), serviceName: "PetService");
    Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values, languageVersion));
}
```

Zie `tests/SharpPortico.Tests/GeneratedCodeCompilationTests.cs`. Dezelfde theorie is de goedkoopste bewaking
voor je eigen generatie: ze vangt een construct dat alleen de nieuwe compiler accepteert én een dat de oude
niet kent.

### 12.4 AOT-veiligheid bewijzen vóór de publish

De native sample is het end-to-end bewijs, maar draait in CI pas na een merge. De analyzers die `IL2026` en
`IL3050` produceren zitten in de SDK; een library kan ze voor zijn eigen build aanzetten:

```xml
<PropertyGroup>
  <IsAotCompatible>true</IsAotCompatible>
</PropertyGroup>
```

Een reflectiecall of dynamisch codepad meldt zich dan waar hij wordt geschreven:

```text
warning IL2026: Using member 'System.Text.Json.JsonSerializer.Serialize<TValue>(TValue, JsonSerializerOptions)'
which has 'RequiresUnreferencedCodeAttribute' can break functionality when trimming application code.
warning IL3050: … which has 'RequiresDynamicCodeAttribute' can break functionality when AOT compiling.
```

Dezelfde property markeert de assembly als trimmable voor de publishes die hem consumeren.

### 12.5 Een build op het CLI-rapport gaten

`sharpportico generate` schrijft de descriptor dat een build zou insluiten en exit non-zero als het contract
niet mapt. De machineleesbare vorm is één document op stdout:

```bash
sharpportico generate openapi/petstore.yaml --format json > petstore.report.json
jq -e '[.diagnostics[] | select(.severity == "error")] | length == 0' petstore.report.json
```

De bytes zijn deterministisch en worden op Linux opnieuw gegenereerd en byte-for-byte vergeleken met
`tests/SharpPortico.Tests/openapi/petstore.report.json`.

### 12.6 Een 3.1-document met `$defs` lezen

Een 3.1-document mapt zoals het is; gebruikt het `$defs`, dan worden die definities naar
`components/schemas` gehoist zodat elke `$ref` resolveert, en de build zegt het:

```text
warning SP1002: SharpPortico parsed 'fleet-3.1.yaml' as OpenAPI 3.0: the document is rewritten to the 3.0
equivalent before it is mapped, so each construct protobuf cannot carry is named - the declared version,
$defs references, webhooks, a type array, const, prefixItems, contentEncoding, a numeric exclusive bound
```

`SP1003` noemt daarna elk construct dat iets verloor. Beide zijn warnings op een geslaagde mapping, dus het
contract bouwt; de diagnostics zijn de administratie van de kosten.


---

## 13. Symptomen en oplossingen

| Symptoom | Oorzaak | Oplossing |
| --- | --- | --- |
| er verschijnt geen gegenereerd bestand | de YAML is geen `AdditionalFiles`-item | voeg `<AdditionalFiles Include="openapi/**/*.yaml" />` toe |
| `SP1000` en geen uitvoer | verkeerd pad, leeg bestand of ongeldige YAML/JSON | controleer het pad relatief aan het project, dan de syntaxis |
| de service heet `PetstoreService` terwijl je `PetService` wilde | geen naam geconfigureerd | zet `SharpPorticoServiceName` of gebruik het attribuut |
| de types staan in een onverwachte namespace | geen namespace geconfigureerd | zet `SharpPorticoNamespace` |
| `CS0246` voor `OpenApiToGrpc` | het attribuut-assembly is niet gerefereerd | gebruik de MSBuild-route, of refereer `SharpPortico.Abstractions` |
| types verschijnen dubbel in IntelliSense | de generator is twee keer gerefereerd | refereer het pakket één keer; voeg niet óók een `<Analyzer Include="…" />` toe |
| `--out` schrijft een ander bestand dan verwacht | de hint is de `--service-name`-waarde of de bestandsnaam | zie §9.3; geef een expliciet `.proto`-pad om de naam te kiezen |
| de proxy lijkt niets te doen | cache-hit | stuur `x-portico-bypass-cache: true` mee of verlaag de TTL |
| de legacy-service ziet andere JSON | proto-namen, altijd geschreven defaults, enums als nummer | §8.8; wijzig het contract of schrijf een adapter |
| de proxy compileert niet | `Struct`, `Value` of een niet-optionele `bytes`, of een repeated scalar | vermijd die velden in een proxycontract |
| een nullable veld heeft geen `Has…` | het is een array of een element | `repeated` kan geen presence dragen; het verlies is `SP2000` |
| `protoc` keurt de descriptor af | een numerieke enum begint niet bij 0, of een dubbele naam | voeg een `0`-lid toe of hernoem |
| de publish faalt of de server start niet AOT | grpc-dotnet bindt via reflectie | gebruik de `Grpc.Core`-host (§11) |
| de build faalt met `SP2005`–`SP2008` | een naam- of lidbotsing | hernoem het schema, de property of de operationId |
| de gegenereerde bestanden lijken oud | `obj`-artifacts worden niet overschreven zonder `EmitCompilerGeneratedFiles` | bouw met de property uit §2.5, of doe een `-t:Rebuild` |

---

## 14. Waar verder lezen

| Document | Wat het antwoordt |
| --- | --- |
| [`docs/manual/src`](manual/src) · [PDF](SharpPortico-Manual-2.1.1.pdf) | de volledige manual: de mapping in diepte, de gegenereerde surface, de gateway, de CLI, diagnostics, een uitgewerkt voorbeeld |
| [`docs/SharpPortico.md`](SharpPortico.md) | de developer guide: packages, declaratie, proxy, mapping, samples |
| [`docs/reference.md`](reference.md) | elke optie en default, elk lid van de gegenereerde surface, de runtime-contracten, de CLI, compatibiliteit |
| [`docs/presence.md`](presence.md) | `nullable` → proto3 `optional`: leden, wire-formaat, gatewaygedrag, upgraden |
| [`docs/diagnostics.md`](diagnostics.md) | elk `SP`-id, de severity, wat te doen, en hoe je een build erop gatet |
| [`docs/research/csharp15-dotnet11.md`](research/csharp15-dotnet11.md) | wat C# 15 en .NET 11 dit product bieden, wat is overgenomen en wat is afgewezen |
| [`CHANGELOG.md`](../CHANGELOG.md) | wat er per release veranderde |

### 14.1 Deze handleiding reproduceren

De commando's hieronder zijn de commando's waarmee de uitvoer in deze handleiding is gecontroleerd
(.NET SDK 11.0.101, Windows, SharpPortico 2.1.1):

```bash
# Server + client, met de console-uitvoer uit §3.5
dotnet run --project samples/GrpcServerExample

# Proxy: cache-hit, bypass en gzip, met de uitvoer uit §8.3
dotnet run --project samples/LegacyProxyExample

# OpenAPI 3.1 + presence, met de uitvoer uit §11.3
dotnet run --project samples/NativeAotExample

# CLI: text en JSON (gebruik --no-build na een build)
dotnet run --project src/SharpPortico.Cli -- generate samples/MinimalApiExample/openapi/petstore.yaml
dotnet run --project src/SharpPortico.Cli -- generate samples/MinimalApiExample/openapi/petstore.yaml --format json

# De descriptor, met de naamregel uit §9.3
dotnet run --project src/SharpPortico.Cli -- generate samples/MinimalApiExample/openapi/petstore.yaml \
  --service-name PetService --out artifacts/manual-check

# Deze handleiding als PDF (python-markdown, pygments, pypdf en Chrome of Edge)
python docs/manual/build-manual.py --handleiding
```

De map `artifacts/` is een werkmap; de bestanden daar zijn niet nodig voor een build en kunnen worden
verwijderd.

### 14.2 Versie

Deze handleiding beschrijft **2.1.1**, de versie in `Directory.Build.props` en op nuget.org. Alles wat
hier staat is tegen die versie gecontroleerd. Waar gedrag veranderde, staat de oude versie alleen genoemd om
de upgrade uit te leggen; er is geen "binnenkort" en geen "vanaf 1.x" zonder dat erbij te zeggen.


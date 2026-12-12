using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SharpPortico.Proxy;
using SharpPortico.Samples.LegacyProxy.Generated;
using SharpPortico.Samples.LegacyProxyExample;

const string LegacyKey = "legacy-secret-key";
const string LegacyApiKeyHeader = "X-Api-Key";
const int LegacyRestPort = 5099;
const int GrpcPort = 50053;

// ------------------------------------------------------------------ legacy REST service
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls($"http://localhost:{LegacyRestPort}");

// The generated proxy compresses the bodies it sends (see compressRequests below), so the legacy service has to
// read them: this middleware accepts gzip, deflate and brotli, and it is the only thing on this side that had to
// change to turn the feature on.
builder.Services.AddRequestDecompression();

var app = builder.Build();

// The decompression middleware below removes Content-Encoding once it has decoded the body, so a handler would
// always see an empty header. This sample exists to show what the proxy put on the wire, so the value is captured
// before it is stripped.
app.Use(async (context, next) =>
{
    context.Items["legacy-request-encoding"] = context.Request.Headers.ContentEncoding.ToString();
    await next(context);
});
app.UseRequestDecompression();

var restCallCount = 0;
var pets = new Dictionary<long, Pet>
{
    [1] = new Pet { Id = 1, Name = "Rex", Status = StatusEnum.Available },
    [2] = new Pet { Id = 2, Name = "Milo", Status = StatusEnum.Pending }
};

app.MapGet("/pets", (HttpContext ctx) =>
{
    if (ctx.Request.Headers[LegacyApiKeyHeader].ToString() != LegacyKey)
        return Results.Unauthorized();
    Interlocked.Increment(ref restCallCount);
    return Results.Json(pets.Values.ToList());
});

app.MapGet("/pets/{petId:long}", (HttpContext ctx, long petId) =>
{
    if (ctx.Request.Headers[LegacyApiKeyHeader].ToString() != LegacyKey)
        return Results.Unauthorized();
    Interlocked.Increment(ref restCallCount);
    return pets.TryGetValue(petId, out var pet) ? Results.Json(pet) : Results.NotFound();
});

app.MapPost("/pets", async (HttpContext ctx) =>
{
    if (ctx.Request.Headers[LegacyApiKeyHeader].ToString() != LegacyKey)
        return Results.Unauthorized();
    // What the proxy put on the wire, captured before the decompression middleware removed the header: "gzip" for
    // the create below, and an empty string for a proxy that was not asked to compress.
    var contentEncoding = ctx.Items["legacy-request-encoding"] as string ?? string.Empty;
    var pet = await ctx.Request.ReadFromJsonAsync<Pet>();
    if (pet is null) return Results.BadRequest();
    pets[pet.Id] = pet;
    Console.WriteLine($"[legacy] POST /pets arrived with Content-Encoding '{contentEncoding}'");
    return Results.Json(pet, statusCode: StatusCodes.Status201Created);
});

await app.StartAsync();

// Wait until the legacy REST service accepts connections (avoids startup races).
using (var probeClient = new HttpClient { BaseAddress = new Uri($"http://localhost:{LegacyRestPort}") })
{
    probeClient.DefaultRequestHeaders.Add(LegacyApiKeyHeader, LegacyKey);
    for (var attempt = 0; attempt < 50; attempt++)
    {
        try
        {
            using var probe = await probeClient.GetAsync("/pets");
            _ = probe.StatusCode; // any response means the server is up
            break;
        }
        catch (HttpRequestException)
        {
            await Task.Delay(100);
        }
    }
}

// ------------------------------------------------------------------ generated proxy (gRPC server)
var services = new ServiceCollection();
services.AddMemoryCache();
services.AddSingleton<IKeyProvider>(_ => new DelegateKeyProvider(_ => LegacyKey));
services.AddSingleton<IProxyCache, MemoryProxyCache>();
services.AddSingleton<IProxyAuditLogger>(_ => new NullAuditLogger());
// ASP0000: this sample hosts the generated gRPC service with Grpc.Core rather than an ASP.NET Core host, so
// there is no `Configure` for the services to be injected into - the provider is the composition root itself.
#pragma warning disable ASP0000 // Do not call 'BuildServiceProvider' from application code
using var provider = services.BuildServiceProvider();
#pragma warning restore ASP0000

var options = new ProxyOptions
{
    BaseUrl = $"http://localhost:{LegacyRestPort}",
    ApiKeyHeaderName = LegacyApiKeyHeader,
    CacheTtl = TimeSpan.FromSeconds(60),
    CacheReadsOnly = true,
    ClientKeyMode = ClientKeyMode.None
};

using var httpClient = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
// The transport is the host's: the generated proxy calls IRestClient and never constructs one. compressRequests is
// the one switch that changes the bytes on the wire, and the legacy service above is what decides whether it can be
// turned on.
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
Console.WriteLine($"gRPC server listening on {GrpcPort}");

// ------------------------------------------------------------------ local gRPC clients
using var channel = GrpcChannel.ForAddress($"http://localhost:{GrpcPort}");
var client = PetServiceClient.Create(channel);

// 1) Path param -> REST /pets/{id} with X-Api-Key (cacheable GET)
var get1 = await client.GetPetAsync(1);
Console.WriteLine($"GetPet(1) -> {get1.Data?.Name} (REST calls so far: {restCallCount})");

// 2) Same request again -> cache hit; REST count unchanged
var get2 = await client.GetPetAsync(1);
Console.WriteLine($"GetPet(1) cached -> {get2.Data?.Name} (REST calls so far: {restCallCount})");

// 3) Bypass cache per call -> REST again
var headers = new Metadata { { "x-portico-bypass-cache", "true" } };
var get3 = await client.GetPetAsync(new GetPetRequest { PetId = 1 }, headers);
Console.WriteLine($"GetPet(1) bypass -> {get3.Data?.Name} (REST calls so far: {restCallCount})");

// 4) Query params -> REST /pets?limit=20&page=1
var list = await client.ListPetsAsync(new ListPetsRequest { Limit = 20, Page = 1 });
Console.WriteLine($"ListPets -> {list.Items.Count} pets (REST calls so far: {restCallCount})");

// 5) POST body -> REST /pets (not cached)
var created = await client.CreatePetAsync(new CreatePetRequest { Body = new Pet { Id = 3, Name = "Luna", Status = StatusEnum.Sold } });
Console.WriteLine($"CreatePet -> id={created.Data?.Id} {created.Data?.Name} (REST calls so far: {restCallCount})");

Console.WriteLine($"TOTAL REST calls: {restCallCount}  (expected 4: get + bypass + list + create)");
Console.WriteLine("The create was sent gzip-compressed; the legacy line above shows the encoding it received.");
Console.WriteLine("Proxy demo complete.");
await server.ShutdownAsync();
await app.StopAsync();

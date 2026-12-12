using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.IO.Compression;
using SharpPortico.Proxy;
using Xunit;

namespace SharpPortico.Tests;

/// <summary>
/// The transport the generated proxy calls for every RPC. It is the only place the request is assembled - path
/// substitution, query string, headers, body - so a mistake here is a call the legacy service rejects, and the
/// assembled URI is asserted rather than described.
/// </summary>
public class HttpRestClientTests
{
    /// <summary>The legacy service the client is pointed at; every assembled URI is asserted against it.</summary>
    private const string LegacyAddress = "https://legacy.example";

    /// <summary>The same address with the trailing slash a host may configure, which the client has to trim.</summary>
    private const string LegacyAddressWithSlash = "https://legacy.example/";

    /// <summary>The path a collection of pets lives under.</summary>
    private const string PetsPath = "/pets";

    /// <summary>The media type every JSON body in this file travels as.</summary>
    private const string JsonMediaType = "application/json";

    [Fact]
    public void Path_And_Query_Parameters_Reach_The_Uri()
    {
        var handler = new RecordingHandler("{}");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddress);

        client.Send(new RestRequest(
            "GET",
            "/pets/{petId}/toys",
            new Dictionary<string, string> { ["petId"] = "42" },
            new Dictionary<string, string> { ["page"] = "2", ["q"] = "red toy" },
            new Dictionary<string, string>(),
            Body: null));

        Assert.Equal("/pets/42/toys?page=2&q=red%20toy", handler.Uri?.PathAndQuery);
    }

    [Fact]
    public void A_Path_Parameter_Is_Escaped_Once()
    {
        var handler = new RecordingHandler("{}");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddress);

        client.Send(new RestRequest(
            "GET",
            "/pets/{petId}",
            new Dictionary<string, string> { ["petId"] = "a b" },
            new Dictionary<string, string>(),
            new Dictionary<string, string>(),
            Body: null));

        // A space in a path segment is %20 on the wire; passing it through raw is a request the service refuses.
        Assert.Equal("/pets/a%20b", handler.Uri?.PathAndQuery);
    }

    [Fact]
    public void A_Base_Url_With_A_Trailing_Slash_Does_Not_Double_It()
    {
        var handler = new RecordingHandler("{}");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddressWithSlash);

        client.Send(new RestRequest("GET", PetsPath, NoParameters(), NoParameters(), NoParameters(), Body: null));

        Assert.Equal(LegacyAddress + PetsPath, handler.Uri?.AbsoluteUri);
    }

    [Fact]
    public void A_Header_Reaches_The_Outgoing_Request()
    {
        var handler = new RecordingHandler("{}");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddress);

        client.Send(new RestRequest(
            "GET",
            PetsPath,
            NoParameters(),
            NoParameters(),
            new Dictionary<string, string> { ["X-Api-Key"] = "secret" },
            Body: null));

        Assert.Equal("secret", handler.Headers["X-Api-Key"]);
    }

    [Fact]
    public void A_Body_Is_Sent_With_Its_Content_Type()
    {
        var handler = new RecordingHandler("{}");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddress);
        byte[] payload = [123, 125]; // the two bytes of an empty JSON object

        client.Send(new RestRequest(
            "POST", PetsPath, NoParameters(), NoParameters(), NoParameters(), payload, JsonMediaType));

        Assert.Equal(payload, handler.Body);
        Assert.Equal(JsonMediaType, handler.RequestContentType);
    }

    [Fact]
    public void A_Body_Is_Sent_Gzip_Compressed_When_The_Host_Asks_For_It()
    {
        var handler = new RecordingHandler("{}");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddress, compressRequests: true);
        byte[] payload = Encoding.UTF8.GetBytes("{\"name\":\"Rex\",\"age\":3}");

        client.Send(new RestRequest(
            "POST", PetsPath, NoParameters(), NoParameters(), NoParameters(), payload, JsonMediaType));

        // The bytes on the wire are the encoding the header names, and what the server decodes is the payload:
        // a gzip flag that produced a body the legacy service cannot read would be worse than no flag at all.
        Assert.Equal("gzip", handler.RequestContentEncoding);
        Assert.Equal(payload, Gunzip(handler.Body));
        Assert.Equal(JsonMediaType, handler.RequestContentType);
    }

    [Fact]
    public void A_Body_Is_Not_Compressed_Unless_The_Host_Asks_For_It()
    {
        var handler = new RecordingHandler("{}");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddress);
        byte[] payload = Encoding.UTF8.GetBytes("{\"name\":\"Rex\"}");

        client.Send(new RestRequest(
            "POST", PetsPath, NoParameters(), NoParameters(), NoParameters(), payload));

        // Compression is a property of the endpoint the proxy talks to, so it is never assumed.
        Assert.Null(handler.RequestContentEncoding);
        Assert.Equal(payload, handler.Body);
    }

    [Fact]
    public void The_Response_Carries_The_Status_The_Bytes_And_The_Media_Type()
    {
        var handler = new RecordingHandler("{\"id\":1}", HttpStatusCode.Created, "application/problem+json");
        var client = new HttpRestClient(new HttpClient(handler), LegacyAddress);

        var response = client.Send(
            new RestRequest("POST", PetsPath, NoParameters(), NoParameters(), NoParameters(), Body: null));

        Assert.Equal(201, response.StatusCode);
        Assert.Equal("{\"id\":1}", Encoding.UTF8.GetString(response.Body));
        Assert.Equal("application/problem+json", response.ContentType);
    }

    private static Dictionary<string, string> NoParameters() => [];

    /// <summary>The bytes a gzip body carries, so a test compares the payload rather than the encoding.</summary>
    private static byte[] Gunzip(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Records what the client actually put on the wire, then answers with a canned response.</summary>
    private sealed class RecordingHandler(string content, HttpStatusCode status = HttpStatusCode.OK,
        string contentType = JsonMediaType) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }

        public Dictionary<string, string> Headers { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

        public byte[] Body { get; private set; } = [];

        public string? RequestContentType { get; private set; }

        public string? RequestContentEncoding { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            => Record(request);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(Record(request));

        private HttpResponseMessage Record(HttpRequestMessage request)
        {
            Uri = request.RequestUri;
            Headers = request.Headers.ToDictionary(
                static header => header.Key,
                static header => string.Join(",", header.Value),
                StringComparer.OrdinalIgnoreCase);
            RequestContentType = request.Content?.Headers.ContentType?.MediaType;
            RequestContentEncoding = request.Content?.Headers.ContentEncoding.FirstOrDefault();
            Body = request.Content?.ReadAsByteArrayAsync().GetAwaiter().GetResult() ?? [];

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(content, Encoding.UTF8, contentType)
            };
        }
    }
}

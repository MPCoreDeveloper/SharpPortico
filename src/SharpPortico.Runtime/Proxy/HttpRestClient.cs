using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;

namespace SharpPortico.Proxy;

/// <summary>
/// <see cref="IRestClient"/> backed by <see cref="HttpClient"/>. Substitutes path parameters,
/// appends query parameters, sets headers and dispatches the request. Fully sync and AOT-safe.
/// </summary>
public sealed class HttpRestClient : IRestClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly bool _compressRequests;

    /// <summary>Creates a transport over an <see cref="HttpClient"/>.</summary>
    /// <param name="http">The client the calls travel over.</param>
    /// <param name="baseUrl">The legacy service's base URL, without a trailing slash.</param>
    /// <param name="compressRequests">
    /// When <see langword="true"/>, a request body is sent gzip-compressed and the request carries
    /// <c>Content-Encoding: gzip</c>. It is off by default because it is a property of the <em>server</em> the proxy
    /// talks to, not of the proxy: an endpoint that does not read compressed bodies refuses every call, so the host
    /// turns it on once it knows the legacy service accepts them. The transport is chosen by the host rather than by
    /// the generated proxy - the proxy calls <see cref="IRestClient"/> and never constructs one - which is why the
    /// flag lives here and not on <see cref="ProxyOptions"/>.
    /// </param>
    public HttpRestClient(HttpClient http, string baseUrl, bool compressRequests = false)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _baseUrl = (baseUrl ?? string.Empty).TrimEnd('/');
        _compressRequests = compressRequests;
    }

    public RestResponse Send(RestRequest request)
    {
        var uri = BuildUri(request);
        using var msg = new HttpRequestMessage(new HttpMethod(request.Method), uri);

        if (request.Headers is not null)
        {
            foreach (var (key, value) in request.Headers)
            {
                msg.Headers.TryAddWithoutValidation(key, value);
            }
        }

        if (request.Body is { Length: > 0 } body)
        {
            // .NET 11's wrapper compresses while the request serializes and owns the Content-Encoding header, so
            // the body is never inflated into a second array just to be compressed into a third.
            HttpContent content = _compressRequests
                ? new GZipCompressedContent(new ByteArrayContent(body))
                : new ByteArrayContent(body);

            msg.Content = content;
            if (!string.IsNullOrEmpty(request.ContentType))
                msg.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(request.ContentType);
        }

        using var response = _http.Send(msg, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);
        var payload = ReadBody(response);
        var status = (int)response.StatusCode;

        return new RestResponse(status, payload, response.Content?.Headers?.ContentType?.MediaType ?? "application/json");
    }

    private Uri BuildUri(RestRequest request)
    {
        var path = request.PathTemplate ?? string.Empty;
        if (request.PathParameters is not null)
        {
            foreach (var (key, value) in request.PathParameters)
            {
                var token = "{" + key + "}";
                var escaped = Uri.EscapeDataString(value ?? string.Empty);
                while (true)
                {
                    var idx = path.IndexOf(token, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) break;
                    path = string.Concat(path.AsSpan(0, idx), escaped.AsSpan(), path.AsSpan(idx + token.Length));
                }
            }
        }

        var sb = new StringBuilder(_baseUrl).Append(path);
        if (request.QueryParameters is { Count: > 0 })
        {
            var first = true;
            foreach (var (key, value) in request.QueryParameters)
            {
                sb.Append(first ? '?' : '&');
                first = false;
                sb.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value ?? string.Empty));
            }
        }
        return new Uri(sb.ToString(), UriKind.Absolute);
    }

    private static byte[] ReadBody(HttpResponseMessage response)
    {
        if (response.Content is null) return [];

        using var stream = response.Content.ReadAsStream();

        // A body that declares its length is buffered once, at its size; a chunked one declares nothing and keeps
        // the default growth. Copying into a stream that has to double its buffer each time is the difference
        // between one allocation and a handful of them per call, on the path every proxied response travels.
        using var ms = new MemoryStream(CapacityFor(response.Content));
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>The buffer size a content declares, or zero when it declares none.</summary>
    /// <remarks>
    /// The declared length is a hint from the other end and is not trusted as a size: a value that is absent,
    /// zero, negative or larger than an array can be answers zero, which leaves <see cref="MemoryStream"/> on its
    /// own default rather than reserving what a response claimed.
    /// </remarks>
    /// <param name="content">The response content.</param>
    /// <returns>The capacity to create the buffer with.</returns>
    private static int CapacityFor(HttpContent content)
        => content.Headers.ContentLength is { } length && length is > 0 and <= int.MaxValue
            ? (int)length
            : 0;
}
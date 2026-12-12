using System;
using System.Collections.Generic;
using Grpc.Core;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using SharpPortico.Proxy;
using Xunit;

namespace SharpPortico.Tests;

/// <summary>
/// The gateway runtime (<c>SharpPortico.Runtime</c>) is what a proxy deployment puts between a gRPC caller and a
/// legacy REST service: the response cache, the client-key check, the outbound API key, the audit line and the
/// status mapping. Nothing here is about OpenAPI or code generation, and until this file existed the suite only
/// *compiled* against these types - the coverage report showed the package at 0% lines. Each test asserts a
/// behaviour a deployment depends on, not an implementation detail.
/// </summary>
public class ProxyRuntimeTests
{
    /// <summary>A cache key in the shape the generated proxy builds: service, RPC, argument.</summary>
    private const string CacheKey = "petstore/GetPet/abc";

    /// <summary>The header the outbound key is configured for.</summary>
    private const string ApiKeyHeader = "X-Api-Key";

    /// <summary>The metadata key that asks the proxy to bypass its cache.</summary>
    private const string BypassMetadataKey = "x-portico-bypass-cache";

    /// <summary>A ULID from the format's own documentation, whose first ten characters are its timestamp.</summary>
    private const string KnownUlid = "01ARZ3NDEKTSV4RRFFQ69G5FAV";

    /// <summary>The instant that ULID's timestamp prefix encodes.</summary>
    private static readonly DateTime KnownUlidIssuedAt = new(2016, 7, 30, 23, 54, 10, DateTimeKind.Utc);

    [Fact]
    public void The_Memory_Cache_Returns_What_It_Stored()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MemoryProxyCache(memory);

        cache.Set(CacheKey, [1, 2, 3], TimeSpan.FromMinutes(5));

        Assert.Equal(new byte[] { 1, 2, 3 }, cache.Get(CacheKey));
    }

    [Fact]
    public void The_Memory_Cache_Returns_Nothing_For_A_Key_It_Never_Saw()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());

        Assert.Null(new MemoryProxyCache(memory).Get("never-written"));
    }

    [Fact]
    public void The_Null_Cache_Stores_Nothing()
    {
        var cache = NullProxyCache.Instance;

        cache.Set(CacheKey, [1, 2, 3], TimeSpan.FromMinutes(5));

        Assert.Null(cache.Get(CacheKey));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("too-short")]
    [InlineData("01ARZ3NDEKTSV4RRFFQ69G5FAVX")] // 27 characters
    [InlineData("01ARZ3NDEKTSV4RRFFQ69G5FAU")] // U is not in Crockford base32
    [InlineData("01ARZ3NDEKTSV4RRFFQ69G5FAI")] // nor is I
    [InlineData("01ARZ3NDEKTSV4RRFFQ69G5FAL")] // nor is L
    [InlineData("01ARZ3NDEKTSV4RRFFQ6-G5FA")] // nor is '-'
    public void A_Key_That_Is_Not_Ulid_Shaped_Is_Refused(string? key)
    {
        var validator = new UlidClientKeyValidator([KnownUlid]);

        Assert.False(validator.IsValid(key));
    }

    [Fact]
    public void Only_A_Key_On_The_Allowed_List_Is_Accepted()
    {
        var validator = new UlidClientKeyValidator([KnownUlid]);

        Assert.True(validator.IsValid(KnownUlid));

        // Well shaped, and still not issued by this deployment: the list is the authority, not the shape.
        Assert.False(validator.IsValid("01ARZ3NDEKTSV4RRFFQ69G5FAW"));
    }

    [Fact]
    public void A_Custom_Validator_Replaces_The_Shape_Check()
    {
        // The hook exists so a host can defer to its own key store (Posseth.UlidFactory, a database, Key Vault).
        // When one is supplied it decides, and the ULID shape assertion is not a second gate in front of it.
        var validator = new UlidClientKeyValidator([], customValidate: key => key == "not-a-ulid");

        Assert.True(validator.IsValid("not-a-ulid"));
        Assert.False(validator.IsValid(KnownUlid));
    }

    [Fact]
    public void The_Issued_Timestamp_Is_Derived_From_The_Ulid_Prefix()
    {
        var validator = new UlidClientKeyValidator([KnownUlid]);

        // An audit line is only useful if it says when the key was issued, and the prefix is a 48-bit
        // millisecond count. Reading it as anything else reports the wrong year, quietly.
        Assert.Equal($"ulid:{KnownUlidIssuedAt:yyyy-MM-ddTHH:mm:ssZ}", validator.Describe(KnownUlid));
    }

    [Fact]
    public void A_Key_Too_Short_To_Carry_A_Timestamp_Describes_Nothing()
    {
        var validator = new UlidClientKeyValidator([KnownUlid]);

        Assert.Null(validator.Describe("ABC"));
    }

    [Fact]
    public void The_Composite_Provider_Returns_The_First_Key_That_Exists()
    {
        var empty = new DelegateKeyProvider(_ => null);
        var blank = new DelegateKeyProvider(_ => "  ");
        var real = new DelegateKeyProvider(name => name == ApiKeyHeader ? "secret" : null);

        Assert.Equal("secret", new CompositeKeyProvider(empty, blank, real).GetApiKey(ApiKeyHeader));
        Assert.Null(new CompositeKeyProvider(empty, blank).GetApiKey(ApiKeyHeader));
    }

    [Fact]
    public void The_Configuration_Provider_Prefers_The_Key_For_That_Header()
    {
        var config = new StubConfiguration(new Dictionary<string, string?>
        {
            ["SharpPortico:Proxy:ApiKeys:Outbound-Key"] = "per-header",
            ["SharpPortico:Proxy:ApiKey"] = "fallback"
        });

        var provider = new ConfigurationKeyProvider(config);

        Assert.Equal("per-header", provider.GetApiKey("Outbound-Key"));

        // A header the configuration knows nothing about falls back to the single configured key.
        Assert.Equal("fallback", provider.GetApiKey("Other-Header"));
    }

    [Fact]
    public void The_Configuration_Provider_Answers_Null_When_Nothing_Is_Configured()
    {
        var provider = new ConfigurationKeyProvider(new StubConfiguration([]));

        Assert.Null(provider.GetApiKey(ApiKeyHeader));
    }

    [Fact]
    public void The_Audit_Logger_Writes_One_Line_With_Every_Field()
    {
        var logger = new CapturingLogger<DefaultAuditLogger>();
        var at = new DateTime(2026, 12, 11, 20, 30, 0, DateTimeKind.Utc);

        new DefaultAuditLogger(logger).Log(new AuditEntry(
            "Petstore", "GetPet", ClientKeyId: null, ClientAddress: null, CacheHit: true, at, HttpStatusCode: 200));

        var line = Assert.Single(logger.Messages);
        Assert.Contains("service=Petstore", line);
        Assert.Contains("rpc=GetPet", line);
        Assert.Contains("client=-", line); // a caller with no key is still a line
        Assert.Contains("peer=-", line);
        Assert.Contains("cacheHit=True", line);
        Assert.Contains("http=200", line);
    }

    [Fact]
    public void The_Audit_Logger_Builds_Nothing_When_Information_Is_Filtered_Out()
    {
        var logger = new CapturingLogger<DefaultAuditLogger>(enabled: false);

        new DefaultAuditLogger(logger).Log(new AuditEntry(
            "Petstore", "GetPet", KnownUlid, "ipv4:10.0.0.1:5000", false, DateTime.UtcNow, null));

        Assert.Empty(logger.Messages);
    }

    [Theory]
    [InlineData(400, 3)]  // InvalidArgument
    [InlineData(401, 16)] // Unauthenticated
    [InlineData(403, 16)]
    [InlineData(404, 5)]  // NotFound
    [InlineData(408, 4)]  // DeadlineExceeded
    [InlineData(409, 6)]  // AlreadyExists
    [InlineData(429, 8)]  // ResourceExhausted
    [InlineData(500, 13)] // Internal
    [InlineData(502, 13)]
    [InlineData(503, 14)] // Unavailable
    [InlineData(504, 4)]
    [InlineData(501, 12)] // Unimplemented
    [InlineData(418, 2)]  // Unknown
    public void An_Http_Status_Maps_To_The_Grpc_Code_A_Caller_Can_Act_On(int httpStatus, int grpcStatus)
    {
        Assert.Equal(grpcStatus, GrpcStatusMapper.ToGrpcStatusCode(httpStatus));
    }

    [Fact]
    public void The_Proxy_Exception_Carries_The_Status_And_The_Body()
    {
        var inner = new InvalidOperationException("transport");
        var exception = new ProxyRestException(503, "{\"error\":\"down\"}", inner);

        Assert.Equal(503, exception.StatusCode);
        Assert.Equal("{\"error\":\"down\"}", exception.ResponseBody);
        Assert.Same(inner, exception.InnerException);
        Assert.Contains("HTTP 503", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Bypass_Flag_Is_Read_From_Metadata_Case_Insensitively()
    {
        var metadata = new Metadata { { "X-Portico-Bypass-Cache", "true" } };

        Assert.NotNull(ProxyContext.ParseBypass(metadata, BypassMetadataKey));
        Assert.Null(ProxyContext.ParseBypass(metadata, "another-key"));
        Assert.Null(ProxyContext.ParseBypass(new Metadata { { BypassMetadataKey, "false" } },
            BypassMetadataKey));
        Assert.Null(ProxyContext.ParseBypass([], BypassMetadataKey));
    }

    /// <summary>The two configuration paths <see cref="ConfigurationKeyProvider"/> reads, and nothing else.</summary>
    // S2325 and S1172 are suppressed for this stub rather than project-wide: the members that follow exist to
    // satisfy IConfiguration, so none of them can be static, and the ones that only throw take a parameter they
    // cannot use. Every other finding in this file is still reported.
#pragma warning disable S2325, S1172
    private sealed class StubConfiguration(Dictionary<string, string?> values) : IConfiguration
    {
        public string? this[string key]
        {
            get => values.TryGetValue(key, out var value) ? value : null;
            set => values[key] = value;
        }

        public IEnumerable<IConfigurationSection> GetChildren() => [];

        public IChangeToken GetReloadToken() => throw new NotSupportedException();

        public IConfigurationSection GetSection(string key) => throw new NotSupportedException();
    }
#pragma warning restore S2325, S1172

    /// <summary>Captures the formatted text of each log call, which is what a log sink would parse.</summary>
    // The same two rules and the same reason: ILogger<T>'s members cannot be static, and the level and event id
    // a test logger is handed are not part of the line it captures.
#pragma warning disable S2325, S1172
    private sealed class CapturingLogger<T>(bool enabled = true) : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => enabled;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
#pragma warning restore S2325, S1172
}

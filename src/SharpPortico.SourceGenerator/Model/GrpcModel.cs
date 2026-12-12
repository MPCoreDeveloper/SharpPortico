using System;
using System.Collections.Immutable;

namespace SharpPortico.Generator.Model;

/// <summary>
/// Immutable intermediate representation produced by the OpenAPI parser/mapper and
/// consumed by the emitters. Every collection is immutable so the incremental pipeline
/// can cache pipeline stages by value equality.
/// </summary>
public sealed record GrpcModel(
    string ServiceName,
    string Namespace,
    string ProtoPackage,
    string FileHintName,
    ImmutableArray<MessageModel> Messages,
    ImmutableArray<ServiceModel> Services,
    ImmutableArray<EnumModel> Enums,
    ImmutableArray<AuthSchemeModel> AuthSchemes,
    ProxyConfigModel? Proxy = null);

/// <summary>Proxy (gRPC-to-REST) generation configuration, populated when proxy mode is enabled.</summary>
public sealed record ProxyConfigModel(
    bool Enabled,
    string BaseUrl,
    string ApiKeyHeaderName,
    int CacheTtlSeconds,
    string BypassCacheMetadataKey,
    string ClientKeyHeaderName,
    int ClientKeyMode,
    bool AuditEnabled);

/// <summary>HTTP metadata for one RPC needed to forward calls to the legacy REST service.</summary>
public sealed record HttpOperationModel(
    string HttpMethod,
    string OriginalPath,
    string? QueryParameterNamesCsv,
    string? RequestBodyFieldName,
    string? ResponseFieldName);

public sealed record MessageModel(
    string Name,
    ImmutableArray<FieldModel> Fields,
    bool IsRequest = false,
    bool IsResponse = false)
{
    public int FieldCount => Fields.Length;
}

/// <summary>One field of a generated message.</summary>
/// <remarks>
/// <see cref="IsOptional"/> is proto3's <c>optional</c> label: the field is a singular scalar the contract
/// declared nullable, so it gets explicit presence and the generated message grows <c>Has</c>/<c>Clear</c>
/// members. A message field never needs it - a message field is already absent until it is set - and a repeated
/// field cannot have it, because proto3 has no per-element presence.
/// </remarks>
public sealed record FieldModel(
    string Name,
    string ProtoName,
    int Number,
    FieldKind Kind,
    string CsType,
    string? TypeName = null,
    bool IsRepeated = false,
    bool IsOptional = false);

// CA1720: these members are named after the protobuf scalar types they map to - that is the vocabulary of the
// schema this generator reads and of the descriptor it writes, so the type name is the identifier, not an
// accident. Suppressed here rather than project-wide, so a new CA1720 a few files away still reports.
#pragma warning disable CA1720 // Identifier contains type name
public enum FieldKind
{
    String,
    Int32,
    Int64,
    UInt32,
    UInt64,
    Float,
    Double,
    Bool,
    Bytes,
    Enum,
    Message,
    Timestamp
}
#pragma warning restore CA1720

public sealed record ServiceModel(
    string Name,
    ImmutableArray<RpcModel> RpcMethods);

public sealed record RpcModel(
    string Name,
    string OriginalPath,
    string HttpMethod,
    string RequestType,
    string ResponseType,
    RpcKind Kind,
    bool HasPagination,
    string? RequestStreamingMessage = null,
    string? ResponseStreamingMessage = null,
    HttpOperationModel? Http = null);

public enum RpcKind
{
    Unary,
    ServerStreaming,
    ClientStreaming,
    BidiStreaming
}

public sealed record EnumModel(string Name, ImmutableArray<EnumValueModel> Values);

public sealed record EnumValueModel(string Name, int Number);

public sealed record AuthSchemeModel(string Name, AuthKind Kind, string? HeaderName = null, string? QueryParameterName = null);

public enum AuthKind
{
    Bearer,
    ApiKey,
    OAuth2,
    Unknown
}

/// <summary>
/// Holds the raw content plus configuration of a single OpenAPI file to process.
/// Designed for cheap value comparison in the incremental pipeline.
/// </summary>
public sealed record OpenApiWorkItem(
    string FilePath,
    string HintName,
    string? ServiceName,
    string? NamespaceName,
    string Content,
    bool EmitProtoFile,
    bool EmitClient,
    bool EmitServer,
    bool EmitDependencyInjection,
    bool RespectStreamingHints,
    bool EmitDiagnosticsForUnmappableConstructs,
    bool GenerateAuthMetadataHelpers,
    bool GenerateAuthInterceptors,
    bool DetectPagination,
    string PaginationPageParameter,
    string PaginationLimitParameter,
    string PaginationCursorParameter,
    string PaginationNextPageTokenParameter,
    bool EmitGoogleRpcStatusWrapper,
    string ServiceNameSuffix,
    int LargePayloadStreamingThresholdBytes,
    bool EnableProxyGeneration = false,
    string? ProxyBaseUrl = null,
    string ProxyApiKeyHeaderName = "X-Api-Key",
    int ProxyCacheTtlSeconds = 60,
    string ProxyBypassCacheMetadataKey = "x-portico-bypass-cache",
    string ProxyClientKeyHeaderName = "x-portico-key",
    int ProxyClientKeyMode = 0,
    bool ProxyAuditEnabled = false);

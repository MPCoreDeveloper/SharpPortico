using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using SharpPortico.Generator.Model;

namespace SharpPortico.Generator.Mapping;

/// <summary>
/// Parses OpenAPI 3.0/3.1 documents (YAML/JSON) via Microsoft.OpenApi and maps them
/// to the immutable <see cref="GrpcModel"/> IR consumed by the emitters.
/// The mapping is pure and side-effect free so it can be cached by the incremental pipeline.
/// </summary>
internal static class OpenApiParser
{
    private const string StreamingHintExtension = "x-grpc-streaming";
    private const string BytesTypeName = "Google.Protobuf.ByteString";

    public static ParseResult ParseAndMap(OpenApiWorkItem item, ImmutableArray<AdditionalFileRequest> files, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var diags = ImmutableArray.CreateBuilder<GeneratorDiagnostic>();

        // 1) Resolve content (attribute requests carry it lazily)
        var content = ResolveContent(item, files);
        if (content is null || content.Length == 0)
        {
            return ParseResult.Failure(item, new GeneratorDiagnostic(
                Diagnostics.Diagnostics.CannotParseOpenApiFile,
                new object[] { item.FilePath, "file not found in AdditionalFiles" }));
        }

        // 2) Parse. OpenApiStringReader reads OpenAPI 3.0 documents; a 3.1 document is rewritten to 3.0
        //    first, with a diagnostic that says what was rewritten (see OpenApi31Downgrade).
        var (document, parseFailure) = TryParseDocument(content, item, diags);
        if (parseFailure is not null)
        {
            return ParseResult.Failure(item, parseFailure);
        }
        if (document is null || document.Info is null)
        {
            // A document that came back without an info section is a document that failed to parse, and the reader
            // already said why - reporting the symptom instead ("missing info/title section") sends the caller looking
            // at the one part of the file that is almost always fine, while the reader's own message names the line.
            var detail = ReaderComplaint(diags)
                ?? "missing info/title section";

            return ParseResult.Failure(item, new GeneratorDiagnostic(
                Diagnostics.Diagnostics.CannotParseOpenApiFile,
                new object[] { item.FilePath, detail }));
        }

        ct.ThrowIfCancellationRequested();

        // 3) Derive names
        var serviceName = DeriveServiceName(item, document);
        var ns = item.NamespaceName is { } configuredNamespace && !string.IsNullOrWhiteSpace(configuredNamespace)
            ? configuredNamespace
            : serviceName;
        var protoPackage = ns.ToLowerInvariant();

        // 4) Map schemas. The components are projected once into the 3.0-shaped view the mapper reads, so the
        //    mapping rules are about OpenAPI's vocabulary rather than about the reader's types.
        var componentSchemas = ComponentSchemaViews(document);
        var schemaMapper = new SchemaMapper(componentSchemas, ct);
        var allMessages = MapComponentMessages(componentSchemas, schemaMapper, ct);
        var allEnums = ImmutableArray.CreateBuilder<EnumModel>();
        allEnums.AddRange(schemaMapper.GetAllEnums());

        // 5) Map paths -> RPCs + request/response messages
        var rpcs = MapPathOperations(document, item, schemaMapper, allMessages, ct);

        // 5b) A contract that cannot compile is refused here, with the reason, rather than emitted and
        //     left for the consumer to diagnose from generated code. gRPC keeps one namespace per
        //     package, so two messages with one name cannot both exist.
        if (FindContractConflict(allMessages, item) is { } conflict)
        {
            return ParseResult.Failure(item, conflict);
        }

        // 5c) Two enumerations behind one name is the same class of defect as two messages behind one name, and it is
        //     refused here for the same reason: the generated file would either not compile or quietly carry one
        //     lifecycle's members under the other's name, and the consumer would be reading generated source to find out
        //     which.
        if (schemaMapper.EnumConflicts.Count > 0)
        {
            var (name, existing, declared) = schemaMapper.EnumConflicts[0];

            return ParseResult.Failure(item, new GeneratorDiagnostic(
                Diagnostics.Diagnostics.DuplicateEnumerationName,
                new object[] { item.FilePath, name, existing, declared }));
        }

        // 5d) A nullable position protobuf cannot carry is stated rather than silently mapped to the nearest value.
        //     This is a warning, not a refusal: the contract still maps, and what it costs is exactly what the
        //     caller has to know. The option that gates it is the one that means "tell me about the constructs that
        //     did not survive intact".
        if (item.EmitDiagnosticsForUnmappableConstructs)
        {
            foreach (var (where, why) in schemaMapper.NullabilityLosses)
            {
                diags.Add(new GeneratorDiagnostic(
                    Diagnostics.Diagnostics.UnmappableConstruct,
                    new object[] { "nullable", where, why }));
            }
        }

        // 6) Auth schemes
        var authSchemes = (item.GenerateAuthMetadataHelpers || item.GenerateAuthInterceptors)
            ? MapAuthSchemes(document)
            : ImmutableArray<AuthSchemeModel>.Empty;

        // 7) Proxy config (gRPC -> legacy REST gateway)
        var proxy = BuildProxyConfig(item, document);

        var model = new GrpcModel(
            serviceName,
            ns,
            protoPackage,
            item.HintName,
            allMessages.ToImmutable(),
            ImmutableArray.Create(new ServiceModel(serviceName, rpcs.ToImmutable())),
            allEnums.ToImmutable(),
            authSchemes,
            proxy);

        return ParseResult.Success(item, model, diags.ToImmutable());
    }

    private static string? ResolveContent(OpenApiWorkItem item, ImmutableArray<AdditionalFileRequest> files)
    {
        if (!string.IsNullOrEmpty(item.Content)) return item.Content;
        return ResolveContentFromFiles(item, files);
    }

    /// <summary>
    /// The first complaint the OpenAPI reader itself made, or <see langword="null"/> when it made none.
    /// </summary>
    /// <remarks>
    /// The reader reports recoverable errors while still returning a document, and a document in that state can be
    /// missing whole sections - which is exactly when a caller needs the reader's words rather than the generator's.
    /// The SP1000 diagnostics are the reader's own messages, so that is where this reads them from.
    /// </remarks>
    /// <param name="diags">The diagnostics collected so far.</param>
    /// <returns>The complaint, or <see langword="null"/>.</returns>
    private static string? ReaderComplaint(ImmutableArray<GeneratorDiagnostic>.Builder diags)
    {
        foreach (var diagnostic in diags)
        {
            if (diagnostic.Descriptor.Id != Diagnostics.Diagnostics.CannotParseOpenApiFile.Id) continue;

            if (diagnostic.Arguments.Length > 0
                && diagnostic.Arguments[diagnostic.Arguments.Length - 1]?.ToString() is { Length: > 0 } complaint)
            {
                return complaint;
            }
        }

        return null;
    }

    private static (OpenApiDocument? Document, GeneratorDiagnostic? Fatal) TryParseDocument(
        string content, OpenApiWorkItem item, ImmutableArray<GeneratorDiagnostic>.Builder diags)
    {
        try
        {
            // Microsoft.OpenApi 3.x reads 3.0 and 3.1 alike, but the mapping layer speaks the 3.0 vocabulary, so
            // a 3.1 document is rewritten to it first, with a diagnostic that says what was rewritten (see
            // OpenApi31Downgrade). External references are not loaded: a document handed to a build must not
            // make the compiler reach out over the network.
            var settings = new OpenApiReaderSettings { LoadExternalRefs = false };

            // The syntax is JSON because that is what the rewrite produces: the document is read into a JSON
            // tree by this generator's own YAML reader (SharpYaml 3's parser events), so the reader downstream
            // never sees YAML and needs no YAML reader registered - which is what lets the analyzer ship
            // SharpYaml 3.x, a version the Microsoft.OpenApi.YamlReader package cannot load.
            var result = OpenApiDocument.Parse(
                OpenApi31Downgrade.Prepare(content, item, diags),
                OpenApiConstants.Json,
                settings);
            var document = result.Document;
            if (result.Diagnostic?.Errors is { Count: > 0 } errors)
            {
                var first = errors[0];
                diags.Add(new GeneratorDiagnostic(
                    Diagnostics.Diagnostics.CannotParseOpenApiFile,
                    new object[] { item.FilePath, first.Message }));
            }
            return (document, null);
        }
        catch (Exception ex)
        {
            return (null, new GeneratorDiagnostic(
                Diagnostics.Diagnostics.CannotParseOpenApiFile,
                new object[] { item.FilePath, ex.Message }));
        }
    }

    /// <summary>Projects the document's component schemas into the view the mapper reads.</summary>
    /// <param name="document">The parsed document.</param>
    /// <returns>The views, by the name the document declared them under.</returns>
    private static Dictionary<string, SchemaView> ComponentSchemaViews(OpenApiDocument document)
    {
        var views = new Dictionary<string, SchemaView>(StringComparer.Ordinal);
        if (document.Components?.Schemas is not { } schemas) return views;

        foreach (var pair in schemas)
        {
            if (pair.Key is null) continue;
            views[pair.Key] = SchemaView.For(pair.Value);
        }

        return views;
    }

    private static ImmutableArray<MessageModel>.Builder MapComponentMessages(
        Dictionary<string, SchemaView> componentSchemas, SchemaMapper schemaMapper, CancellationToken ct)
    {
        var allMessages = ImmutableArray.CreateBuilder<MessageModel>();

        foreach (var pair in componentSchemas)
        {
            ct.ThrowIfCancellationRequested();
            if (SchemaMapper.IsEnum(pair.Value))
            {
                // Register with the SchemaMapper so GetAllEnums below reports it exactly once.
                schemaMapper.MapEnum(pair.Key, pair.Value);
            }
            else
            {
                var msg = schemaMapper.MapSchemaToMessage(pair.Key, pair.Value, isRequest: false, isResponse: false);
                if (msg is not null) allMessages.Add(msg);
            }
        }
        return allMessages;
    }

    private static ImmutableArray<RpcModel>.Builder MapPathOperations(
        OpenApiDocument document, OpenApiWorkItem item, SchemaMapper schemaMapper,
        ImmutableArray<MessageModel>.Builder messages, CancellationToken ct)
    {
        var rpcs = ImmutableArray.CreateBuilder<RpcModel>();
        var operIndex = 0;
        if (document.Paths is not { } paths) return rpcs;

        foreach (var kvp0 in paths)
        {
            var path = kvp0.Key;
            var pathItem = kvp0.Value;
            if (pathItem is null || pathItem.Operations is null) continue;
            foreach (var kvp1 in pathItem.Operations)
            {
                ct.ThrowIfCancellationRequested();
                var rpc = MapOperation(path, kvp1.Key, kvp1.Value, item, schemaMapper, messages, ref operIndex);
                if (rpc is not null) rpcs.Add(rpc);
            }
        }
        return rpcs;
    }

    private static RpcModel? MapOperation(
        string path,
        System.Net.Http.HttpMethod method,
        OpenApiOperation op,
        OpenApiWorkItem item,
        SchemaMapper schemaMapper,
        ImmutableArray<MessageModel>.Builder messages,
        ref int operIndex)
    {
        var httpMethod = method.Method;
        var opId = string.IsNullOrWhiteSpace(op.OperationId) ? "Op" + operIndex++ + "_" + httpMethod : op.OperationId;
        var methodName = SanitizePascal(opId);
        if (methodName.Length == 0) methodName = httpMethod + "Operation";

        // Streaming hint: x-grpc-streaming extension (values: unary|client|server|bidi)
        var streamingHint = GetStreamingHint(op);
        var kind = RpcKind.Unary;
        var requestStreams = false;
        var responseStreams = false;
        ApplyStreamingHint(item, streamingHint, ref kind, ref requestStreams, ref responseStreams);

        // Request message: parameters (path/query/header) + body
        var requestFields = ImmutableArray.CreateBuilder<FieldModel>();
        var paramIndex = 0;
        MapRequestParameters(op, item, schemaMapper, requestFields, ref paramIndex);
        var bodyField = MapRequestBodyField(op, schemaMapper, messages, paramIndex, methodName);
        if (bodyField is not null) requestFields.Add(bodyField);
        ApplyPayloadStreamingHint(op, item, httpMethod, streamingHint, ref kind, ref requestStreams);

        if (requestFields.Count == 0)
        {
            requestFields.Add(new FieldModel("_HasValue", "has_value", 1, FieldKind.Bool, "bool", null, false));
        }

        var requestMsgName = methodName + "Request";
        messages.Add(new MessageModel(requestMsgName, requestFields.ToImmutable(), IsRequest: true, IsResponse: false));

        // Response message
        var responseFields = ImmutableArray.CreateBuilder<FieldModel>();
        MapResponseFields(op, item, schemaMapper, messages, methodName, responseFields);

        if (responseFields.Count == 0)
        {
            responseFields.Add(new FieldModel("_HasValue", "has_value", 1, FieldKind.Bool, "bool", null, false));
        }

        var responseMsgName = methodName + "Response";
        messages.Add(new MessageModel(responseMsgName, responseFields.ToImmutable(), IsRequest: false, IsResponse: true));

        // Pagination detection: page/limit/cursor/next_page_token
        var hasPagination = DetectPagination(item, requestFields, ref kind, ref responseStreams, streamingHint);

        return new RpcModel(
            methodName,
            path,
            httpMethod,
            requestMsgName,
            responseMsgName,
            kind,
            hasPagination,
            requestStreams ? requestMsgName : null,
            responseStreams ? responseMsgName : null);
    }

    private static void ApplyStreamingHint(
        OpenApiWorkItem item, string? streamingHint,
        ref RpcKind kind, ref bool requestStreams, ref bool responseStreams)
    {
        if (!item.RespectStreamingHints || streamingHint is null) return;
        switch (streamingHint)
        {
            case "client": kind = RpcKind.ClientStreaming; requestStreams = true; break;
            case "server": kind = RpcKind.ServerStreaming; responseStreams = true; break;
            case "bidi": kind = RpcKind.BidiStreaming; requestStreams = true; responseStreams = true; break;
            default: kind = RpcKind.Unary; break;
        }
    }

    private static void MapRequestParameters(
        OpenApiOperation op, OpenApiWorkItem item, SchemaMapper schemaMapper,
        ImmutableArray<FieldModel>.Builder requestFields, ref int paramIndex)
    {
        if (op.Parameters is not { } parameters) return;
        foreach (var p in parameters)
        {
            if (p.Schema is not { } parameterSchema) continue;
            var (_, field) = SchemaMapper.MapParameter(
                schemaMapper, p.Name ?? string.Empty, SchemaView.For(parameterSchema), item, ref paramIndex);
            if (field is not null) requestFields.Add(field);
        }
    }

    private static FieldModel? MapRequestBodyField(
        OpenApiOperation op, SchemaMapper schemaMapper,
        ImmutableArray<MessageModel>.Builder messages, int paramIndex, string methodName)
    {
        // Request body: nested message or bytes for application/octet-stream
        if (op.RequestBody?.Content is not { Count: > 0 }) return null;

        var mediaTypes = op.RequestBody.Content;
        if (mediaTypes.ContainsKey("application/octet-stream"))
        {
            return new FieldModel("Body", "body", paramIndex + 1, FieldKind.Bytes, BytesTypeName, BytesTypeName, false);
        }

        var firstSchema = mediaTypes.Values.FirstOrDefault(static m => m.Schema is not null)?.Schema;
        if (firstSchema is not { } declaredBody) return null;
        var bodySchema = SchemaView.For(declaredBody);

        var refName = SchemaMapper.ResolveSchemaName(bodySchema);
        if (refName is not null)
        {
            return new FieldModel("Body", "body", paramIndex + 1, FieldKind.Message, refName, refName, false);
        }

        // A body the contract declares as "any JSON object" is protobuf's own answer for one, exactly as a property
        // of that shape maps to it.
        if (SchemaMapper.MapArbitraryJson("Body", paramIndex + 1, bodySchema) is { } arbitraryBody)
        {
            return arbitraryBody;
        }

        var nested = schemaMapper.MapSchemaToMessage(methodName + "Body", bodySchema, isRequest: false, isResponse: false);
        if (nested is null) return null;
        messages.Add(nested);
        return new FieldModel("Body", "body", paramIndex + 1, FieldKind.Message, nested.Name, nested.Name, false);
    }

    private static void ApplyPayloadStreamingHint(
        OpenApiOperation op, OpenApiWorkItem item, string httpMethod,
        string? streamingHint, ref RpcKind kind, ref bool requestStreams)
    {
        // Large payload + POST -> client-streaming option when hint absent
        if (item.RespectStreamingHints && streamingHint is null
            && httpMethod == "POST"
            && op.RequestBody is not null
            && EstimatePayloadSize(op.RequestBody) >= item.LargePayloadStreamingThresholdBytes)
        {
            kind = RpcKind.ClientStreaming;
            requestStreams = true;
        }
    }

    private static void MapResponseFields(
        OpenApiOperation op, OpenApiWorkItem item, SchemaMapper schemaMapper,
        ImmutableArray<MessageModel>.Builder messages, string methodName,
        ImmutableArray<FieldModel>.Builder responseFields)
    {
        var successResponse = ResolveSuccessResponse(op);
        if (successResponse?.Content is { Count: > 0 })
        {
            MapSuccessResponse(successResponse, schemaMapper, messages, methodName, responseFields);
        }
        else if (successResponse is null && item.EmitGoogleRpcStatusWrapper)
        {
            // No success response -> google.rpc.Status-shaped error wrapper
            var statusName = methodName + "Error";
            var statusFields = ImmutableArray.Create<FieldModel>(
                new FieldModel("Code", "code", 1, FieldKind.Int32, "int", null, false),
                new FieldModel("Message", "message", 2, FieldKind.String, "string", null, false));
            messages.Add(new MessageModel(statusName, statusFields, IsRequest: false, IsResponse: true));
            responseFields.Add(new FieldModel("Error", "error", 1, FieldKind.Message, statusName, statusName, false));
        }
    }

    private static void MapSuccessResponse(
        IOpenApiResponse successResponse, SchemaMapper schemaMapper,
        ImmutableArray<MessageModel>.Builder messages, string methodName,
        ImmutableArray<FieldModel>.Builder responseFields)
    {
        if (successResponse.Content?.ContainsKey("application/octet-stream") == true)
        {
            responseFields.Add(new FieldModel("Body", "body", 1, FieldKind.Bytes, BytesTypeName, BytesTypeName, false));
            return;
        }

        var declaredSchema = successResponse.Content is { } responseContent
            ? responseContent.Values.FirstOrDefault(static m => m.Schema is not null)?.Schema
            : null;
        if (declaredSchema is null) return;
        var schema = SchemaView.For(declaredSchema);

        if (schema.Type == "array")
        {
            MapArrayResponse(schema, schemaMapper, messages, methodName, responseFields);
            return;
        }

        // A response that declares "any JSON object" is protobuf's own answer for one, exactly as a property of that
        // shape is: the same question, asked of the same schema, answered in one place.
        if (SchemaMapper.MapArbitraryJson("Data", 1, schema) is { } arbitraryData)
        {
            responseFields.Add(arbitraryData);
            return;
        }

        var refName = SchemaMapper.ResolveSchemaName(schema);
        if (refName is not null)
        {
            responseFields.Add(new FieldModel("Data", "data", 1, FieldKind.Message, refName, refName, false));
            return;
        }

        // Inline object response -> nested message named <Method>Data so it
        // does not collide with the <Method>Response wrapper message.
        var nested = schemaMapper.MapSchemaToMessage(methodName + "Data", schema, isRequest: false, isResponse: true);
        if (nested is not null)
        {
            messages.Add(nested);
            responseFields.Add(new FieldModel("Data", "data", 1, FieldKind.Message, nested.Name, nested.Name, false));
        }
    }

    private static void MapArrayResponse(
        SchemaView responseSchema, SchemaMapper schemaMapper,
        ImmutableArray<MessageModel>.Builder messages, string methodName,
        ImmutableArray<FieldModel>.Builder responseFields)
    {
        // Array response -> repeated field on the response wrapper.
        // Element type: $ref name when available; otherwise an inline nested message.
        var items = responseSchema.Items;
        if (items?.Reference?.Id is { Length: > 0 } elemRefId)
        {
            var refElemName = SchemaMapper.SanitizePascal(elemRefId);
            var isEnum = SchemaMapper.IsEnum(items);
            responseFields.Add(new FieldModel(
                "Items", "items", 1, isEnum ? FieldKind.Enum : FieldKind.Message, refElemName, refElemName, IsRepeated: true));
            return;
        }
        if (items is null) return;

        // An element the contract declares as "any JSON object" repeats protobuf's own answer for one, exactly as a
        // property of that shape maps to it.
        if (SchemaMapper.MapArbitraryJson("Items", 1, items, repeated: true) is { } arbitraryItems)
        {
            responseFields.Add(arbitraryItems);
            return;
        }

        var elemName = SchemaMapper.InlineArrayElementName(responseSchema, methodName + "Item");
        var nested = schemaMapper.MapSchemaToMessage(elemName, items, isRequest: false, isResponse: true);
        if (nested is not null && !messages.Any(m => m.Name == nested.Name))
        {
            messages.Add(nested);
        }
        responseFields.Add(new FieldModel(
            "Items", "items", 1, FieldKind.Message, elemName, elemName, IsRepeated: true));
    }

    private static bool DetectPagination(
        OpenApiWorkItem item, ImmutableArray<FieldModel>.Builder requestFields,
        ref RpcKind kind, ref bool responseStreams, string? streamingHint)
    {
        if (!item.DetectPagination) return false;

        var paramNames = new HashSet<string>(
            requestFields.Select(static f => f.ProtoName).Where(static n => n is { Length: > 0 }),
            StringComparer.OrdinalIgnoreCase);

        var hasPagination = paramNames.Contains(item.PaginationPageParameter)
            || paramNames.Contains(item.PaginationLimitParameter)
            || paramNames.Contains(item.PaginationCursorParameter)
            || paramNames.Contains(item.PaginationNextPageTokenParameter);

        // cursor-style pagination -> server-streaming; otherwise keep the current RPC kind
        if (hasPagination && streamingHint is null
            && (paramNames.Contains(item.PaginationCursorParameter)
                || paramNames.Contains(item.PaginationNextPageTokenParameter)))
        {
            kind = RpcKind.ServerStreaming;
            responseStreams = true;
        }
        return hasPagination;
    }

    private static string? ResolveContentFromFiles(OpenApiWorkItem item, ImmutableArray<AdditionalFileRequest> files)
    {
        var target = NormalizePath(item.FilePath);
        var exact = files.FirstOrDefault(
            f => string.Equals(NormalizePath(f.Path), target, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Content;

        // Fallback: match by file name only (e.g. attribute says "users.yaml", file is "openapi/users.yaml")
        var name = System.IO.Path.GetFileName(target);
        var byName = files.FirstOrDefault(
            f => string.Equals(System.IO.Path.GetFileName(f.Path), name, StringComparison.OrdinalIgnoreCase));
        return byName?.Content;
    }

    private static string NormalizePath(string p)
        => p.Replace('\\', '/').TrimStart('.', '/');

    /// <summary>
    /// Finds a contract that cannot compile: one message name produced twice, a property that would generate a
    /// member named like its enclosing type, or a nullable property whose presence members the schema already uses.
    /// </summary>
    private static GeneratorDiagnostic? FindContractConflict(
        ImmutableArray<MessageModel>.Builder messages, OpenApiWorkItem item)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var message in messages)
        {
            if (!seen.Add(message.Name))
            {
                return new GeneratorDiagnostic(
                    Diagnostics.Diagnostics.DuplicateMessageName,
                    new object[] { item.FilePath, message.Name });
            }

            var clash = message.Fields.FirstOrDefault(
                field => string.Equals(field.Name, message.Name, StringComparison.Ordinal));

            if (clash is not null)
            {
                return new GeneratorDiagnostic(
                    Diagnostics.Diagnostics.MemberNameEqualsType,
                    new object[] { item.FilePath, clash.Name, message.Name });
            }

            if (FindPresenceClash(message) is { } presence)
            {
                return new GeneratorDiagnostic(
                    Diagnostics.Diagnostics.PresenceAccessorCollision,
                    new object[] { item.FilePath, presence.Field, message.Name, presence.Clash });
            }
        }

        return null;
    }

    /// <summary>
    /// Finds a nullable field whose <c>Has</c>/<c>Clear</c> member another member of the same message already uses.
    /// </summary>
    /// <remarks>
    /// A nullable scalar becomes an <c>optional</c> field with presence members, and those names are the schema's
    /// property names too: <c>hasMore</c> next to a nullable <c>more</c> would emit <c>HasMore</c> twice. Both are
    /// the contract's own words, so neither can be renamed for it, and the enclosing type's name is included
    /// because a member may not share its type's name either (CS0542).
    /// </remarks>
    /// <param name="message">The message whose fields to check.</param>
    /// <returns>The first collision, or <see langword="null"/>.</returns>
    private static (string Field, string Clash)? FindPresenceClash(MessageModel message)
    {
        foreach (var field in message.Fields)
        {
            if (!field.IsOptional) continue;

            var has = "Has" + field.Name;
            var clear = "Clear" + field.Name;

            var clash = message.Fields.FirstOrDefault(
                other => string.Equals(other.Name, has, StringComparison.Ordinal)
                    || string.Equals(other.Name, clear, StringComparison.Ordinal));

            if (clash is not null)
            {
                return (field.Name, clash.Name);
            }

            if (string.Equals(message.Name, has, StringComparison.Ordinal)
                || string.Equals(message.Name, clear, StringComparison.Ordinal))
            {
                return (field.Name, message.Name);
            }
        }

        return null;
    }

    private static string DeriveServiceName(OpenApiWorkItem item, OpenApiDocument document)
    {
        if (item.ServiceName is { } configuredName && !string.IsNullOrWhiteSpace(configuredName)) return configuredName;
        var stem = item.HintName;
        if (document.Info.Title is { } declaredTitle && !string.IsNullOrWhiteSpace(declaredTitle)
            && (stem == "Service" || string.IsNullOrEmpty(stem)))
        {
            stem = SanitizePascal(declaredTitle.Split(' ')[0]);
        }
        var baseName = SanitizePascal(stem);
        if (baseName.Length == 0) baseName = "Service";
        return baseName.EndsWith(item.ServiceNameSuffix, StringComparison.Ordinal)
            ? baseName
            : baseName + item.ServiceNameSuffix;
    }

    private static string SanitizePascal(string? input)
    {
        if (input is null || string.IsNullOrWhiteSpace(input)) return string.Empty;
        var chars = new char[input.Length];
        var n = 0;
        var upper = true;
        foreach (var c in input)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars[n++] = upper ? char.ToUpperInvariant(c) : c;
                upper = false;
            }
            else
            {
                upper = true;
            }
        }
        var result = new string(chars, 0, n);
        if (result.Length == 0 || char.IsDigit(result[0])) result = "N" + result;
        return result;
    }

    private static string? GetStreamingHint(OpenApiOperation op)
    {
        if (op.Extensions is null) return null;

        // An extension is whatever the document wrote, and 3.x models it as a JSON node: the hint is read from
        // the node instead of being cast to a typed string.
        if (op.Extensions.TryGetValue(StreamingHintExtension, out var ext)
            && ext is JsonNodeExtension { Node: JsonValue value }
            && value.TryGetValue<string>(out var hint))
        {
            return hint;
        }

        return null;
    }

    private static string ResolveBaseUrl(OpenApiDocument document)
        => document.Servers?.FirstOrDefault()?.Url ?? string.Empty;

    private static long EstimatePayloadSize(IOpenApiRequestBody body)
    {
        long total = 0;
        if (body.Content is null) return 0;
        foreach (var media in body.Content.Values)
        {
            // A schema the document describes costs what its members cost; anything else is estimated flat.
            var schema = media?.Schema is { } declared ? SchemaView.For(declared) : null;
            if (schema is { Type: "object", Properties: { } props })
            {
                total += props.Count * 64L;
            }
            else
            {
                total += 256;
            }
        }
        return total;
    }

    private static IOpenApiResponse? ResolveSuccessResponse(OpenApiOperation op)
    {
        if (op.Responses is null || op.Responses.Count == 0) return null;
        foreach (var code in new[] { "200", "201", "204" })
        {
            if (op.Responses.TryGetValue(code, out var r)) return r;
        }
        return op.Responses.TryGetValue("default", out var def) ? def : null;
    }

    private static ProxyConfigModel? BuildProxyConfig(OpenApiWorkItem item, OpenApiDocument document)
    {
        if (!item.EnableProxyGeneration) return null;
        var baseUrl = item.ProxyBaseUrl is { } configuredBaseUrl && !string.IsNullOrWhiteSpace(configuredBaseUrl)
            ? configuredBaseUrl
            : ResolveBaseUrl(document);
        return new ProxyConfigModel(
            Enabled: true,
            BaseUrl: baseUrl,
            ApiKeyHeaderName: item.ProxyApiKeyHeaderName,
            CacheTtlSeconds: item.ProxyCacheTtlSeconds,
            BypassCacheMetadataKey: item.ProxyBypassCacheMetadataKey,
            ClientKeyHeaderName: item.ProxyClientKeyHeaderName,
            ClientKeyMode: item.ProxyClientKeyMode,
            AuditEnabled: item.ProxyAuditEnabled);
    }

    private static ImmutableArray<AuthSchemeModel> MapAuthSchemes(OpenApiDocument document)
    {
        if (document.Components?.SecuritySchemes is not { Count: > 0 }) return ImmutableArray<AuthSchemeModel>.Empty;
        var builder = ImmutableArray.CreateBuilder<AuthSchemeModel>();
        foreach (var kvp3 in document.Components.SecuritySchemes)
        {
            var scheme = kvp3.Value;
            if (scheme is not null)
            {
                builder.Add(MapAuthScheme(kvp3.Key, scheme));
            }
        }
        return builder.ToImmutable();
    }

    private static AuthSchemeModel MapAuthScheme(string name, IOpenApiSecurityScheme scheme)
    {
        if (scheme.Type == SecuritySchemeType.Http && string.Equals(scheme.Scheme, "bearer", StringComparison.OrdinalIgnoreCase))
        {
            return new AuthSchemeModel(name, AuthKind.Bearer);
        }
        if (scheme.Type == SecuritySchemeType.ApiKey)
        {
            var inHeader = scheme.In == ParameterLocation.Header;
            var inQuery = scheme.In == ParameterLocation.Query;
            return new AuthSchemeModel(
                name,
                AuthKind.ApiKey,
                HeaderName: inHeader ? scheme.Name : null,
                QueryParameterName: inQuery ? scheme.Name : null);
        }
        if (scheme.Type == SecuritySchemeType.OAuth2 || scheme.Type == SecuritySchemeType.OpenIdConnect)
        {
            return new AuthSchemeModel(name, AuthKind.OAuth2);
        }
        return new AuthSchemeModel(name, AuthKind.Unknown);
    }
}
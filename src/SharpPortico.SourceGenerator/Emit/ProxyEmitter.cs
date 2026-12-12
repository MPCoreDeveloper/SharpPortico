using System.Linq;
using SharpPortico.Generator.Model;

namespace SharpPortico.Generator.Emit;

/// <summary>
/// Emits the gRPC-to-REST proxy ({Service}Proxy : ServiceBase) that forwards unary calls
/// to the legacy OpenAPI service using SharpPortico.Runtime.Proxy building blocks.
/// JSON payloads are handled by generated per-message readers/writers (no reflection; AOT-safe).
/// </summary>
internal static class ProxyEmitter
{
    private const string RequestPrefix = "request.";

    public static void Emit(CodeWriter w, GrpcModel model, OpenApiWorkItem item)
    {
        var svc = model.Services[0];

        w.Line(GeneratorVersion.GeneratedCodeAttribute);
        w.Block($"public sealed partial class {svc.Name}Proxy : {svc.Name}Base", () =>
        {
            EmitConstructor(w, svc);
            foreach (var rpc in svc.RpcMethods)
            {
                if (rpc.Kind == RpcKind.Unary) EmitUnary(w, model, rpc, svc);
            }
            EmitJsonHelpers(w, model);
        });
    }

    private static void EmitConstructor(CodeWriter w, ServiceModel svc)
    {
        w.Line("private readonly SharpPortico.Proxy.ProxyOptions _options;");
        w.Line("private readonly SharpPortico.Proxy.IRestClient _rest;");
        w.Line("private readonly SharpPortico.Proxy.IProxyCache? _cache;");
        w.Line("private readonly SharpPortico.Proxy.IKeyProvider? _keys;");
        w.Line("private readonly SharpPortico.Proxy.IClientKeyValidator? _validator;");
        w.Line("private readonly SharpPortico.Proxy.IProxyAuditLogger? _audit;");
        w.Line();
        w.Line($"public {svc.Name}Proxy(");
        w.Line("    SharpPortico.Proxy.ProxyOptions options,");
        w.Line("    SharpPortico.Proxy.IRestClient rest,");
        w.Line("    SharpPortico.Proxy.IProxyCache? cache = null,");
        w.Line("    SharpPortico.Proxy.IKeyProvider? keys = null,");
        w.Line("    SharpPortico.Proxy.IClientKeyValidator? validator = null,");
        w.Line("    SharpPortico.Proxy.IProxyAuditLogger? audit = null)");
        w.Line("{");
        w.Open();
        w.Line("_options = options ?? throw new global::System.ArgumentNullException(nameof(options));");
        w.Line("_rest = rest ?? throw new global::System.ArgumentNullException(nameof(rest));");
        w.Line("_cache = cache; _keys = keys; _validator = validator; _audit = audit;");
        w.Close();
        w.Line("}");
        w.Line();
    }

    private static void EmitUnary(CodeWriter w, GrpcModel model, RpcModel rpc, ServiceModel svc)
    {
        var reqMsg = model.Messages.First(m => m.Name == rpc.RequestType);
        var respMsg = model.Messages.First(m => m.Name == rpc.ResponseType);

        w.Line($"public override async global::System.Threading.Tasks.Task<{rpc.ResponseType}> {rpc.Name}Async({rpc.RequestType} request, global::Grpc.Core.ServerCallContext context)");
        w.Line("{");
        w.Open();

        w.Line($"var isRead = string.Equals(\"{rpc.HttpMethod}\", \"GET\", global::System.StringComparison.OrdinalIgnoreCase);");
        w.Line("var identity = SharpPortico.Proxy.ProxyContext.ReadIdentity(context, _options.ClientKeyHeaderName);");
        w.Line("var bypass = SharpPortico.Proxy.ProxyContext.ParseBypass(context.RequestHeaders, _options.BypassCacheMetadataKey) is not null;");
        w.Line("var outboundKey = default(string);");
        w.Line("if (_options.ClientKeyMode == global::SharpPortico.Proxy.ClientKeyMode.Forward)");
        w.Line("{ outboundKey = identity.KeyId; }");
        w.Line("else if (_options.ClientKeyMode == global::SharpPortico.Proxy.ClientKeyMode.Own)");
        w.Line("{");
        w.Open();
        w.Line("if (_validator is null || !_validator.IsValid(identity.KeyId))");
        w.Line($"    throw new global::Grpc.Core.RpcException(new global::Grpc.Core.Status(global::Grpc.Core.StatusCode.Unauthenticated, \"invalid client key\"));");
        w.Line("outboundKey = _keys is not null ? _keys.GetApiKey(_options.ApiKeyHeaderName) : null;");
        w.Close();
        w.Line("}");
        w.Line("else");
        w.Line("{ outboundKey = _keys is not null ? _keys.GetApiKey(_options.ApiKeyHeaderName) : null; }");
        w.Line();

        w.Line($"var path = \"{rpc.OriginalPath}\";");
        w.Line("var pathParams = new global::System.Collections.Generic.Dictionary<string, string>(global::System.StringComparer.Ordinal);");
        w.Line("var queryParams = new global::System.Collections.Generic.Dictionary<string, string>(global::System.StringComparer.Ordinal);");
        w.Line("var headers = new global::System.Collections.Generic.Dictionary<string, string>(global::System.StringComparer.Ordinal);");
        w.Line("if (outboundKey is not null) headers[_options.ApiKeyHeaderName] = outboundKey;");
        w.Line();

        foreach (var f in reqMsg.Fields)
        {
            if (f.Name[0] == '_' || f.Kind == FieldKind.Message) continue;
            // Every set scalar is registered both as a path param (case-insensitively
            // substituted by HttpRestClient) and as a query param; parameters absent
            // from the OpenAPI path template are ignored by the REST client.
            w.Line($"if ({IsSet(f)})");
            w.Line("{");
            w.Open();
            w.Line($"pathParams[\"{f.Name}\"] = {ToStringCall(f)};");
            w.Line($"queryParams[\"{f.Name}\"] = {ToStringCall(f)};");
            w.Close();
            w.Line("}");
        }

        var bodyField = reqMsg.Fields.FirstOrDefault(f => f.Name == "Body" && f.Kind == FieldKind.Message);
        w.Line("var body = default(byte[]);");
        if (bodyField is not null)
        {
            var bodyMsg = model.Messages.First(m => m.Name == bodyField.TypeName);
            w.Line($"if (request.Body is not null) body = global::System.Text.Encoding.UTF8.GetBytes(Serialize{camel(bodyMsg.Name)}(request.Body));");
        }
        w.Line();

        // Cache key: service/rpc + path (+ query string). Stable, reflection-free.
        w.Line($"var cacheKey = \"{svc.Name}/{rpc.Name}/\" + path;");
        w.Line("foreach (var kv in queryParams)");
        w.Line("{");
        w.Open();
        w.Line("cacheKey += \",\" + kv.Key + \"=\" + kv.Value;");
        w.Close();
        w.Line("}");
        w.Line("var cacheHit = false;");
        w.Line("var cached = !bypass && isRead && _cache is not null ? _cache.Get(cacheKey) : null;");
        w.Line("if (cached is not null)");
        w.Line("{");
        w.Open();
        w.Line("cacheHit = true;");
        w.Line($"var hit = new {rpc.ResponseType}();");
        w.Line($"Parse{camel(respMsg.Name)}(cached, hit);");
        w.Line("LogAudit(context, identity, \"" + rpc.Name + "\", cacheHit);");
        w.Line("return hit;");
        w.Close();
        w.Line("}");
        w.Line();

        w.Line("var restResponse = default(SharpPortico.Proxy.RestResponse);");
        w.Line("try");
        w.Line("{");
        w.Open();
        w.Line($"restResponse = _rest.Send(new global::SharpPortico.Proxy.RestRequest(\"{rpc.HttpMethod}\", path, pathParams, queryParams, headers, body, \"application/json\"));");
        w.Close();
        w.Line("}");
        w.Line("catch (global::System.Exception ex)");
        w.Line("{");
        w.Open();
        w.Line("throw new global::Grpc.Core.RpcException(new global::Grpc.Core.Status(global::Grpc.Core.StatusCode.Internal, ex.Message));");
        w.Close();
        w.Line("}");
        w.Line();

        w.Line("LogAudit(context, identity, \"" + rpc.Name + "\", cacheHit);");
        w.Line("if (restResponse.StatusCode < 200 || restResponse.StatusCode >= 300)");
        w.Line("{");
        w.Open();
        w.Line("var status = global::SharpPortico.Proxy.GrpcStatusMapper.ToGrpcStatusCode(restResponse.StatusCode);");
        w.Line($"throw new global::Grpc.Core.RpcException(new global::Grpc.Core.Status((global::Grpc.Core.StatusCode)status, global::System.Text.Encoding.UTF8.GetString(restResponse.Body)));");
        w.Close();
        w.Line("}");
        w.Line($"var result = new {rpc.ResponseType}();");
        w.Line($"Parse{camel(respMsg.Name)}(restResponse.Body, result);");
        w.Line("if (isRead && !bypass && _cache is not null) _cache.Set(cacheKey, restResponse.Body, _options.CacheTtl);");
        w.Line("return result;");
        w.Close();
        w.Line("}");
        w.Line();
    }

    private static void LogAuditHelper(CodeWriter w)
    {
        w.Line("private void LogAudit(global::Grpc.Core.ServerCallContext context, global::SharpPortico.Proxy.ClientIdentity identity, string rpcName, bool cacheHit)");
        w.Line("{");
        w.Open();
        w.Line("if (_audit is not null)");
        w.Line("    _audit.Log(new global::SharpPortico.Proxy.AuditEntry(context.Method, rpcName, identity.KeyId, identity.RemoteAddress, cacheHit, global::System.DateTime.UtcNow, null));");
        w.Close();
        w.Line("}");
    }

    private static void EmitJsonHelpers(CodeWriter w, GrpcModel model)
    {
        LogAuditHelper(w);

        foreach (var msg in model.Messages)
        {
            w.Line($"private static string Serialize{camel(msg.Name)}({msg.Name} msg)");
            w.Line("{");
            w.Open();
            w.Line("var sb = new global::System.Text.StringBuilder();");
            w.Line("sb.Append('{');");
            var first = true;
            foreach (var f in msg.Fields)
            {
                // The first field needs no separator, and that is a fact about the contract rather than a
                // runtime condition. Emitting `if (!true) ...` instead would put unreachable code - and a
                // CS0162 warning in every consumer's build, which is an error under TreatWarningsAsErrors.
                if (!first)
                {
                    w.Line("sb.Append(',');");
                }

                w.Line($"sb.Append(\"\\\"{f.ProtoName}\\\":\");");
                EmitFieldAppend(w, f);
                first = false;
            }
            w.Line("sb.Append('}');");
            w.Line("return sb.ToString();");
            w.Close();
            w.Line("}");

            w.Line($"private static void Parse{camel(msg.Name)}Element(global::System.Text.Json.JsonElement el, {msg.Name} msg)");
            w.Line("{");
            w.Open();
            w.Line("if (el.ValueKind == global::System.Text.Json.JsonValueKind.Null) return;");
            foreach (var f in msg.Fields)
            {
                w.Line($"if (el.ValueKind == global::System.Text.Json.JsonValueKind.Object && el.TryGetProperty(\"{f.ProtoName}\", out var _{f.Name.ToLowerInvariant()}))");
                w.Open();
                EmitFieldRead(w, f);
                w.Close();
            }
            EmitRootFallback(w, msg);
            w.Close();
            w.Line("}");

            w.Line($"private static void Parse{camel(msg.Name)}(byte[] body, {msg.Name} msg)");
            w.Line("{");
            w.Open();
            w.Line("if (body.Length == 0) return;");
            w.Line("using var doc = global::System.Text.Json.JsonDocument.Parse(body);");
            w.Line($"Parse{camel(msg.Name)}Element(doc.RootElement, msg);");
            w.Close();
            w.Line("}");
            w.Line();
        }
    }

    private static void EmitFieldAppend(CodeWriter w, FieldModel f)
    {
        if (f.IsRepeated)
        {
            w.Line("sb.Append('[');");
            var first = "first" + f.Name;
            w.Line($"var {first} = true;");
            if (f.Kind == FieldKind.Message)
            {
                w.Line($"foreach (var item in msg.{f.Name}) {{ if (!{first}) sb.Append(','); {first} = false; sb.Append(Serialize{camel(MessageType(f))}(item)); }}");
            }
            else
            {
                w.Line($"foreach (var item in msg.{f.Name}) {{ if (!{first}) sb.Append(','); {first} = false; {EmitRepeatedAppend(f)} }}");
            }
            w.Line("sb.Append(']');");
            return;
        }

        // A value nobody set is not the protobuf default: the contract said the field may be null, so the body
        // says null rather than inventing a 0 or an empty string the caller never sent.
        if (f.IsOptional)
        {
            w.Line($"if (msg.{MessageEmitter.PresenceName(f)})");
            w.Open();
            EmitValueAppend(w, f);
            w.Close();
            w.Line("else sb.Append(\"null\");");
            return;
        }

        EmitValueAppend(w, f);
    }

    private static void EmitValueAppend(CodeWriter w, FieldModel f)
    {
        switch (f.Kind)
        {
            case FieldKind.String:
                w.Line($"sb.Append('\\\"').Append(msg.{f.Name}).Append('\\\"');");
                break;
            case FieldKind.Bool:
                w.Line("sb.Append(msg." + f.Name + " ? \"true\" : \"false\");");
                break;
            case FieldKind.Enum:
                w.Line($"sb.Append((int)msg.{f.Name});");
                break;
            case FieldKind.Bytes:
                // JSON carries bytes as base64 in a string, which is exactly what the reader expects back.
                w.Line($"sb.Append('\\\"').Append(global::System.Convert.ToBase64String(msg.{f.Name}.ToByteArray())).Append('\\\"');");
                break;
            case FieldKind.Message:
                w.Line($"if (msg.{f.Name} is not null) sb.Append(Serialize{camel(MessageType(f))}(msg.{f.Name})); else sb.Append(\"null\");");
                break;
            default:
                w.Line($"sb.Append(global::System.Globalization.CultureInfo.InvariantCulture, $\"{{msg.{f.Name}}}\");");
                break;
        }
    }

    private static string EmitRepeatedAppend(FieldModel f) => f.Kind switch
    {
        FieldKind.String => "sb.Append('\\\"').Append(item).Append('\\\"');",
        FieldKind.Bool => "sb.Append(item ? \"true\" : \"false\");",
        FieldKind.Enum => "sb.Append((int)item);",
        FieldKind.Bytes => "sb.Append('\\\"').Append(global::System.Convert.ToBase64String(item.ToByteArray())).Append('\\\"');",
        _ => "sb.Append(global::System.Globalization.CultureInfo.InvariantCulture, $\"{item}\");"
    };

    private static void EmitRootFallback(CodeWriter w, MessageModel msg)
    {
        var nonSentinel = msg.Fields.Where(f => f.Name.Length > 0 && f.Name[0] != '_').ToList();

        var singleMsg = nonSentinel.Count == 1 && nonSentinel[0].Kind == FieldKind.Message && !nonSentinel[0].IsRepeated
            ? nonSentinel[0]
            : null;
        if (singleMsg is not null)
        {
            w.Line($"if (el.ValueKind == global::System.Text.Json.JsonValueKind.Object && msg.{singleMsg.Name} is null)");
            w.Open();
            w.Line($"{{ var n = new {MessageType(singleMsg)}(); Parse{camel(MessageType(singleMsg))}Element(el, n); msg.{singleMsg.Name} = n; }}");
            w.Close();
            return;
        }

        var singleRepeatedMsg = nonSentinel.Count == 1 && nonSentinel[0].IsRepeated && nonSentinel[0].Kind == FieldKind.Message
            ? nonSentinel[0]
            : null;
        if (singleRepeatedMsg is not null)
        {
            w.Line($"if (el.ValueKind == global::System.Text.Json.JsonValueKind.Array)");
            w.Open();
            w.Line($"foreach (var itemEl in el.EnumerateArray()) {{ var n = new {MessageType(singleRepeatedMsg)}(); Parse{camel(MessageType(singleRepeatedMsg))}Element(itemEl, n); msg.{singleRepeatedMsg.Name}.Add(n); }}");
            w.Close();
        }
    }

    private static void EmitFieldRead(CodeWriter w, FieldModel f)
    {
        var prop = "msg." + f.Name;
        var e = "_" + f.Name.ToLowerInvariant();

        if (f.IsRepeated)
        {
            w.Line($"if ({e}.ValueKind == global::System.Text.Json.JsonValueKind.Array)");
            w.Open();
            if (f.Kind == FieldKind.Message)
            {
                w.Line($"foreach (var itemEl in {e}.EnumerateArray()) {{ var item = new {MessageType(f)}(); Parse{camel(MessageType(f))}Element(itemEl, item); {prop}.Add(item); }}");
            }
            else
            {
                w.Line($"foreach (var itemEl in {e}.EnumerateArray()) {{ {prop}.Add({ScalarFromElement(f, "itemEl")}); }}");
            }
            w.Close();
            return;
        }

        // JSON null is the absence the field was given presence for: it is not a value to read, it is the
        // statement that there is no value. Reading it as 0 or "" is exactly the collapse this mapping removes.
        if (f.IsOptional)
        {
            w.Line($"if ({e}.ValueKind != global::System.Text.Json.JsonValueKind.Null)");
            w.Open();
            w.Line($"{prop} = {ScalarFromElement(f, e, nullChecked: true)};");
            w.Close();
            return;
        }

        switch (f.Kind)
        {
            case FieldKind.String:
                w.Line($"{prop} = {e}.ValueKind == global::System.Text.Json.JsonValueKind.Null ? string.Empty : {e}.GetString() ?? string.Empty;");
                break;
            case FieldKind.Message:
                w.Line($"if ({e}.ValueKind != global::System.Text.Json.JsonValueKind.Null) {{ var nested = new {MessageType(f)}(); Parse{camel(MessageType(f))}Element({e}, nested); {prop} = nested; }}");
                break;
            case FieldKind.Int32:
                w.Line($"{prop} = {e}.GetInt32();");
                break;
            case FieldKind.Int64:
                w.Line($"{prop} = {e}.GetInt64();");
                break;
            case FieldKind.UInt32:
                w.Line($"{prop} = {e}.GetUInt32();");
                break;
            case FieldKind.UInt64:
                w.Line($"{prop} = {e}.GetUInt64();");
                break;
            case FieldKind.Float:
                w.Line($"{prop} = {e}.GetSingle();");
                break;
            case FieldKind.Double:
                w.Line($"{prop} = {e}.GetDouble();");
                break;
            case FieldKind.Bool:
                w.Line($"{prop} = {e}.GetBoolean();");
                break;
            case FieldKind.Enum:
                w.Line($"{prop} = ({f.TypeName}){e}.GetInt32();");
                break;
            case FieldKind.Bytes:
                w.Line($"{prop} = global::Google.Protobuf.ByteString.CopyFrom({e}.GetBytesFromBase64());");
                break;
        }
    }

    /// <summary>
    /// The expression that reads one JSON value of a field's kind out of a <c>JsonElement</c>.
    /// </summary>
    /// <param name="f">The field.</param>
    /// <param name="el">The variable holding the element.</param>
    /// <param name="nullChecked">Whether the caller has already established that the element is not null.</param>
    /// <returns>The expression.</returns>
    private static string ScalarFromElement(FieldModel f, string el, bool nullChecked = false) => f.Kind switch
    {
        // A null string reads as the empty one, which is the protobuf default - unless the caller has already
        // ruled null out, and then there is nothing left to decide here.
        FieldKind.String => nullChecked
            ? $"{el}.GetString() ?? string.Empty"
            : $"{el}.ValueKind == global::System.Text.Json.JsonValueKind.Null ? string.Empty : {el}.GetString() ?? string.Empty",
        FieldKind.Int32 => $"{el}.GetInt32()",
        FieldKind.Int64 => $"{el}.GetInt64()",
        FieldKind.UInt32 => $"{el}.GetUInt32()",
        FieldKind.UInt64 => $"{el}.GetUInt64()",
        FieldKind.Float => $"{el}.GetSingle()",
        FieldKind.Double => $"{el}.GetDouble()",
        FieldKind.Bool => $"{el}.GetBoolean()",
        FieldKind.Enum => $"({f.TypeName}){el}.GetInt32()",
        // Base64 is how JSON carries bytes, and the repeated path reads every element through here - it used to
        // fall to the default arm and read a byte string as a string.
        FieldKind.Bytes => $"global::Google.Protobuf.ByteString.CopyFrom({el}.GetBytesFromBase64())",
        _ => $"{el}.GetString() ?? string.Empty"
    };

    private static string IsSet(FieldModel f)
    {
        // An optional field answers this question itself, and its own answer is the only correct one: an explicit
        // empty string or an explicit 0 is a value the caller sent, which comparing against the default cannot
        // tell from a field that was never set.
        if (f.IsOptional) return RequestPrefix + MessageEmitter.PresenceName(f);

        return f.Kind switch
        {
            FieldKind.String => RequestPrefix + f.Name + ".Length != 0",
            FieldKind.Bool => RequestPrefix + f.Name,
            _ => RequestPrefix + f.Name + " != 0"
        };
    }

    private static string ToStringCall(FieldModel f) => f.Kind switch
    {
        FieldKind.String => RequestPrefix + f.Name,
        _ => "global::System.Convert.ToString(" + RequestPrefix + f.Name + ", global::System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty"
    };

    private static string camel(string s) => char.ToLowerInvariant(s[0]) + s.Substring(1);

    /// <summary>
    /// The C# type name a message-kind field holds.
    /// </summary>
    /// <remarks>
    /// The mapper sets <see cref="FieldModel.TypeName"/> on every message field, but the model carries it as
    /// nullable because scalar fields have none. Interpolating that null would emit <c>new ()</c> and a
    /// <c>ParseElement</c> with no argument — a consumer's file that does not compile, which is the failure this
    /// generator exists to prevent. Failing here names the field instead, so the invariant being broken is
    /// reported rather than emitted.
    /// </remarks>
    private static string MessageType(FieldModel f) =>
        f.TypeName ?? throw new InvalidOperationException(
            $"field '{f.Name}' is a message field and has no C# type name");
}
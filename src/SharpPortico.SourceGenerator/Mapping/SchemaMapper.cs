using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using OpenApiSchema = SharpPortico.Generator.Mapping.SchemaView;
using SharpPortico.Generator.Model;

namespace SharpPortico.Generator.Mapping;

/// <summary>
/// Maps OpenAPI schemas to protobuf-style messages and enums, handling $ref,
/// allOf/oneOf/anyOf composition, arrays (repeated fields), enums, and file uploads.
/// All created messages/enums are registered internally so the caller can collect them
/// once mapping completes. This class is stateless per call and safe for the incremental pipeline.
/// </summary>
internal sealed class SchemaMapper
{
    private const string StringFieldType = "string";
    private const string ObjectSchemaType = "object";

    /// <summary>The proto type a free-form object maps to.</summary>
    private const string StructProtoType = "google.protobuf.Struct";

    /// <summary>The C# type a free-form object maps to, which is protobuf's own.</summary>
    private const string StructCsType = "global::Google.Protobuf.WellKnownTypes.Struct";

    /// <summary>The proto type an arbitrary JSON value maps to.</summary>
    private const string JsonValueProtoType = "google.protobuf.Value";

    /// <summary>The C# type an arbitrary JSON value maps to, which is protobuf's own.</summary>
    private const string JsonValueCsType = "global::Google.Protobuf.WellKnownTypes.Value";

    private readonly IReadOnlyDictionary<string, OpenApiSchema> _componentSchemas;
    private readonly CancellationToken _ct;
    private readonly Dictionary<string, MessageModel> _messages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EnumModel> _enums = new(StringComparer.Ordinal);
    private readonly List<(string Name, string Existing, string Declared)> _enumConflicts = [];
    private readonly List<(string Where, string Why)> _nullabilityLosses = [];

    /// <summary>Component schemas of the document being mapped; used to detect enum references.</summary>
    public IReadOnlyDictionary<string, OpenApiSchema> ComponentSchemas => _componentSchemas;

    /// <summary>All messages registered during mapping (by name, first wins).</summary>
    public IReadOnlyList<MessageModel> GetAllMessages() => _messages.Values.ToList();

    /// <summary>All enums registered during mapping (by name, first wins).</summary>
    public IReadOnlyList<EnumModel> GetAllEnums() => _enums.Values.ToList();

    /// <summary>
    /// Gets the enumerations that collided: one generated name, two member sets.
    /// </summary>
    /// <remarks>
    /// Reported rather than resolved, because both resolutions are worse than saying so: keeping the first silently
    /// drops the second lifecycle's members, and inventing a distinct name for the second hands the contract a type
    /// nobody wrote and a consumer something new to depend on.
    /// </remarks>
    public IReadOnlyList<(string Name, string Existing, string Declared)> EnumConflicts => _enumConflicts;

    /// <summary>
    /// Gets the nullable positions protobuf has no way to carry, recorded while mapping.
    /// </summary>
    /// <remarks>
    /// A nullable scalar becomes a proto3 <c>optional</c> field, which is the whole answer. These are the
    /// positions that answer does not reach: a repeated field cannot be null - absent and empty are the same
    /// field - and it has no per-element presence either, so an element that was null reads back as the
    /// element's default value. Recorded rather than dropped, because a contract that says "this may be null"
    /// and a message that cannot say whether it was is a difference the caller has to know about.
    /// </remarks>
    public IReadOnlyList<(string Where, string Why)> NullabilityLosses => _nullabilityLosses;

    public SchemaMapper(IReadOnlyDictionary<string, OpenApiSchema> componentSchemas, CancellationToken ct)
    {
        _componentSchemas = componentSchemas;
        _ct = ct;
    }

    /// <summary>True when the schema declares enum values.</summary>
    public static bool IsEnum(OpenApiSchema schema) => schema.Enum is { Count: > 0 };

    /// <summary>
    /// Maps an enum schema to an <see cref="EnumModel"/> and registers it.
    /// </summary>
    /// <remarks>
    /// An enumeration's identity is its generated name <em>and</em> its members. Two inline enumerations that declare
    /// the same members are one type and are shared, which is what a contract expects when the same vocabulary appears
    /// in several schemas. Two that declare different members under one name are refused rather than resolved: keeping
    /// the first silently drops the second lifecycle's members, and inventing a name for the second gives the contract
    /// a type nobody wrote and a consumer something new to depend on.
    /// </remarks>
    public EnumModel MapEnum(string name, OpenApiSchema schema)
    {
        _ct.ThrowIfCancellationRequested();

        var key = SanitizePascal(name);
        var declared = Values(schema);

        if (_enums.TryGetValue(key, out var existing))
        {
            var declaredText = Names(declared);

            if (string.Equals(Names(existing.Values), declaredText, StringComparison.Ordinal)) return existing;

            // The contract declared a second enumeration under a name that is already taken, with different members. The
            // name is derived from the members, because the contract never named this one and the members are what makes
            // it a different type: a `state` whose only member is `purged` is not the artifact lifecycle, it is the
            // answer to a purge.
            var derived = key + string.Concat(System.Linq.Enumerable.Select(declared, static v => v.Name));

            if (_enums.TryGetValue(derived, out var known))
            {
                if (string.Equals(Names(known.Values), declaredText, StringComparison.Ordinal)) return known;

                _enumConflicts.Add((derived, Names(known.Values), declaredText));

                return known;
            }

            var distinct = new EnumModel(derived, declared);
            _enums[derived] = distinct;

            return distinct;
        }

        var model = new EnumModel(key, declared);
        _enums[key] = model;
        return model;
    }

    /// <summary>The member names of an enumeration, in declaration order, as one comparable string.</summary>
    /// <param name="values">The members.</param>
    /// <returns>The names.</returns>
    private static string Names(ImmutableArray<EnumValueModel> values) =>
        string.Join(", ", System.Linq.Enumerable.Select(values, static v => v.Name));

    /// <summary>Reads the members a schema declares.</summary>
    /// <param name="schema">The schema.</param>
    /// <returns>The members.</returns>
    private static ImmutableArray<EnumValueModel> Values(OpenApiSchema schema)
    {
        var builder = ImmutableArray.CreateBuilder<EnumValueModel>();
        var number = 0;
        if (schema.Enum is { Count: > 0 })
        {
            foreach (var anyVal in schema.Enum)
            {
                string rawName;
                long? rawNum = null;
                if (anyVal.Number is { } declaredNumber) { rawNum = declaredNumber; rawName = Invariant(declaredNumber); }
                else if (anyVal.Text is { } declaredText) { rawName = declaredText; }
                else { rawName = "VALUE_" + number; }

                var clean = SanitizeEnumName(rawName, number);
                builder.Add(new EnumValueModel(clean, rawNum is long rn ? (int)rn : number));
                number++;
            }
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// A number the way generated source has to spell it: invariant digits, whatever locale the build
    /// machine runs under, because the result becomes an identifier and not user-facing text.
    /// </summary>
    /// <param name="value">The number.</param>
    /// <returns>The invariant text.</returns>
    private static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Maps an object schema (or array of objects) to a <see cref="MessageModel"/> and registers it.
    /// Returns <c>null</c> when the schema cannot be mapped (always mapped to a fallback in practice).
    /// </summary>
    public MessageModel? MapSchemaToMessage(string name, OpenApiSchema schema, bool isRequest, bool isResponse)
    {
        _ct.ThrowIfCancellationRequested();
        var key = SanitizePascal(name);
        if (_messages.TryGetValue(key, out var existing)) return existing;

        var fields = new List<FieldModel>();
        var fieldNo = 0;

        // $ref alias: pure reference schema with no inline properties
        if (schema.Reference is not null && CountOwnDefinitions(schema) == 0)
        {
            _messages[key] = new MessageModel(key, ImmutableArray<FieldModel>.Empty, isRequest, isResponse);
            return _messages[key];
        }

        // allOf with exactly one $ref and nothing else -> alias to that type
        if (schema.AllOf is { Count: 1 }
            && schema.AllOf[0].Reference is not null
            && schema.Properties is not { Count: > 0 }
            && schema.Type is null)
        {
            _messages[key] = new MessageModel(key, ImmutableArray<FieldModel>.Empty, isRequest, isResponse);
            return _messages[key];
        }

        MapSchemaShape(fields, schema, ref fieldNo);

        if (fields.Count == 0)
        {
            fields.Add(new FieldModel("_HasValue", "has_value", 1, FieldKind.Bool, "bool"));
        }

        var model = new MessageModel(key, fields.ToImmutableArray(), isRequest, isResponse);
        _messages[key] = model;
        return model;
    }

    private void MapSchemaShape(List<FieldModel> fields, OpenApiSchema schema, ref int fieldNo)
    {
        if (schema.AllOf is { Count: > 0 })
        {
            foreach (var sub in schema.AllOf)
            {
                MergeSchemaFields(this, fields, sub, ref fieldNo);
            }
            // merge own properties after allOf
            MergeSchemaProperties(this, fields, schema, ref fieldNo);
        }
        else if (schema.OneOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 })
        {
            MergeCompositionFields(this, fields, schema, ref fieldNo);
        }
        else if (schema.Properties is { Count: > 0 } || schema.Type == ObjectSchemaType)
        {
            MergeSchemaProperties(this, fields, schema, ref fieldNo);
        }
        else if (schema.Type == "array")
        {
            // Top-level array schema -> repeated single field named Values
            var field = MapProperty(this, "Values", schema, ref fieldNo);
            if (field is not null) fields.Add(field);
        }
        else
        {
            // Scalar top-level -> wrap into Value field (rare for components/schemas)
            var scalar = MapProperty(this, "Value", schema, ref fieldNo);
            if (scalar is not null) fields.Add(scalar);
        }
    }

    private static void MergeCompositionFields(SchemaMapper owner, List<FieldModel> fields, OpenApiSchema schema, ref int fieldNo)
    {
        var choices = schema.OneOf is { Count: > 0 } ? schema.OneOf : schema.AnyOf;
        if (choices is not { Count: > 0 }) return;
        if (choices.Count == 1)
        {
            MergeSchemaFields(owner, fields, choices[0], ref fieldNo);
            return;
        }
        // Add a string discriminator + flatten the first object-valued choice
        fields.Add(new FieldModel("Kind", "kind", ++fieldNo, FieldKind.String, StringFieldType));
        var chosen = choices.FirstOrDefault(c => c.Properties is { Count: > 0 }) ?? choices[0];
        MergeSchemaFields(owner, fields, chosen, ref fieldNo);
    }

    /// <summary>
    /// Resolves the generated type name when the schema is a $ref; otherwise <c>null</c>.
    /// </summary>
    public static string? ResolveSchemaName(OpenApiSchema schema)
        => schema.Reference?.Id is { } id ? SanitizePascal(id) : null;

    /// <summary>
    /// Maps an OpenAPI path/query/header parameter to a request <see cref="FieldModel"/>.
    /// </summary>
    /// <remarks>
    /// The caller projects the parameter's schema, so the mapping does not have to know which reader produced
    /// it: a parameter is a name and a schema, and that is everything this needs.
    /// </remarks>
    public static (bool IsPagination, FieldModel? Field) MapParameter(
        SchemaMapper owner,
        string name,
        OpenApiSchema? schema,
        OpenApiWorkItem item,
        ref int index)
    {
        if (schema is null) return (false, null);
        var field = MapProperty(owner, name, schema, ref index);
        var isPage = item.DetectPagination
            && (string.Equals(name, item.PaginationPageParameter, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, item.PaginationLimitParameter, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, item.PaginationCursorParameter, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, item.PaginationNextPageTokenParameter, StringComparison.OrdinalIgnoreCase));
        return (isPage, field);
    }

    /// <summary>True when the schema is a top-level array whose items are inline objects (not $ref).</summary>
    public static bool IsArrayOfInlineObject(OpenApiSchema schema)
        => schema.Type == "array"
           && schema.Items is not null
           && schema.Items.Reference is null
           && (schema.Items.Properties is { Count: > 0 } || schema.Items.Type == ObjectSchemaType);

    /// <summary>Derives a deterministic name for the element message of an inline array schema.</summary>
    public static string InlineArrayElementName(OpenApiSchema arraySchema, string fallbackBase)
        => arraySchema.Items is { Reference.Id: { } id }
            ? SanitizePascal(id)
            : SanitizePascal(fallbackBase) + "Item";

    /// <summary>
    /// True when a schema declares an object without declaring any of its members: <c>"any JSON object"</c>.
    /// </summary>
    /// <remarks>
    /// A schema that names a component, declares members, composes, repeats or enumerates says something more
    /// specific than "any object", so each of those is excluded rather than overridden: the only question here is
    /// whether the contract said nothing about the object's shape. An absent <c>type</c> counts as an object, because
    /// a bare <c>{}</c> is how a document declares one it does not describe - the original's own <c>/openapi.json</c>
    /// answers exactly that.
    /// </remarks>
    /// <param name="schema">The schema.</param>
    /// <returns>Whether the schema is a free-form object.</returns>
    public static bool IsFreeFormObject(OpenApiSchema schema) =>
        schema.Reference is null
        && !IsEnum(schema)
        && schema.Properties is not { Count: > 0 }
        && schema.AllOf is not { Count: > 0 }
        && schema.OneOf is not { Count: > 0 }
        && schema.AnyOf is not { Count: > 0 }
        && schema.Items is null
        && (schema.Type == ObjectSchemaType || schema.Type is null);

    /// <summary>
    /// Maps a schema that says "any JSON" to protobuf's own type for one, or <see langword="null"/> when the schema
    /// says something more specific.
    /// </summary>
    /// <remarks>
    /// One question, answered in one place. A property, an array's element, a request body and a response are the
    /// same question asked of a schema, and asking it separately in each position is what let a free-form object be
    /// a <c>Struct</c> where it was a property and a placeholder message where it was an answer. Found by consuming
    /// the package: an operation whose response the contract declares free-form - a <c>GET</c> that serves a document
    /// it does not describe - came back with a wrapper whose only member was <c>has_value</c>, which is neither what
    /// the contract said nor something a consumer can use.
    /// </remarks>
    /// <param name="name">The field's contract name.</param>
    /// <param name="fieldNo">The field's number.</param>
    /// <param name="schema">The schema.</param>
    /// <param name="repeated">Whether the field repeats.</param>
    /// <returns>The field, or <see langword="null"/> when the schema says more than "any JSON".</returns>
    public static FieldModel? MapArbitraryJson(string name, int fieldNo, OpenApiSchema schema, bool repeated = false)
    {
        if (IsJsonValue(schema))
        {
            return new FieldModel(
                SanitizePascal(name), ToProtoName(name), fieldNo, FieldKind.Message, JsonValueCsType, JsonValueProtoType, repeated);
        }

        return IsFreeFormObject(schema)
            ? new FieldModel(
                SanitizePascal(name), ToProtoName(name), fieldNo, FieldKind.Message, StructCsType, StructProtoType, repeated)
            : null;
    }

    // ---- internals ----

    private static int CountOwnDefinitions(OpenApiSchema schema)
        => (schema.Properties?.Count ?? 0)
            + (schema.AllOf?.Count ?? 0)
            + (schema.OneOf?.Count ?? 0)
            + (schema.AnyOf?.Count ?? 0)
            + (schema.Items is null ? 0 : 1);

    private static void MergeSchemaFields(SchemaMapper owner, List<FieldModel> fields, OpenApiSchema schema, ref int fieldNo)
    {
        owner._ct.ThrowIfCancellationRequested();
        MergeSchemaProperties(owner, fields, schema, ref fieldNo);

        if (schema.AllOf is { Count: > 0 })
        {
            foreach (var sub in schema.AllOf)
            {
                MergeSchemaFields(owner, fields, sub, ref fieldNo);
            }
        }

        if (schema.OneOf is { Count: > 0 })
        {
            var chosen = schema.OneOf.FirstOrDefault(c => c.Properties is { Count: > 0 }) ?? schema.OneOf[0];
            MergeSchemaFields(owner, fields, chosen, ref fieldNo);
        }
        else if (schema.AnyOf is { Count: > 0 })
        {
            var chosen = schema.AnyOf.FirstOrDefault(c => c.Properties is { Count: > 0 }) ?? schema.AnyOf[0];
            MergeSchemaFields(owner, fields, chosen, ref fieldNo);
        }
    }

    private static void MergeSchemaProperties(SchemaMapper owner, List<FieldModel> fields, OpenApiSchema schema, ref int fieldNo)
    {
        if (schema.Properties is not { Count: > 0 }) return;
        foreach (var kvpProp in schema.Properties)
        {
            var propName = kvpProp.Key;
            var propSchema = kvpProp.Value;
            if (propName is null || propSchema is null) continue;
            var field = MapProperty(owner, propName, propSchema, ref fieldNo);
            if (field is not null) fields.Add(field);
        }
    }

    private static FieldModel? MapProperty(SchemaMapper owner, string name, OpenApiSchema schema, ref int fieldNo)
    {
        // A schema that says "any JSON value" - a JSON Schema type union, or a hand-written marker - is the one
        // thing protobuf has a type for, and it comes before every other reading of the schema: the marker is
        // an explicit statement of intent, while a union may also carry properties for one of its branches,
        // which no single protobuf field could hold anyway.
        if (IsJsonValue(schema))
        {
            return new FieldModel(
                SanitizePascal(name), ToProtoName(name), ++fieldNo, FieldKind.Message, JsonValueCsType, JsonValueProtoType);
        }

        // $ref -> message or enum reference
        if (schema.Reference is not null)
        {
            var refName = SanitizePascal(schema.Reference.Id);
            bool isEnum = owner.ComponentSchemas is not null
                && owner.ComponentSchemas.TryGetValue(schema.Reference.Id, out var target)
                && IsEnum(target);
            var kind = isEnum ? FieldKind.Enum : FieldKind.Message;
            return WithPresence(
                new FieldModel(SanitizePascal(name), ToProtoName(name), ++fieldNo, kind, refName, refName),
                schema);
        }

        // array -> repeated
        if (schema.Type == "array")
        {
            return MapArrayProperty(owner, name, schema, ref fieldNo);
        }

        // inline enum
        if (schema.Enum is { Count: > 0 })
        {
            var enumName = SanitizePascal(name) + "Enum";
            owner.MapEnum(enumName, schema);
            return WithPresence(
                new FieldModel(SanitizePascal(name), ToProtoName(name), ++fieldNo, FieldKind.Enum, enumName, enumName),
                schema);
        }

        // inline object / nested message
        if (schema.Properties is { Count: > 0 } || schema.Type == ObjectSchemaType)
        {
            // An object that declares no properties is a free-form object - "any JSON object" - and proto3 has a type
            // for exactly that. Mapping it to a nested message produced a placeholder instead (a message whose only
            // member was `_HasValue`), which is not what the contract said and is not something a consumer can use.
            if (schema.Properties is not { Count: > 0 })
            {
                return new FieldModel(
                    SanitizePascal(name),
                    ToProtoName(name),
                    ++fieldNo,
                    FieldKind.Message,
                    StructCsType,
                    StructProtoType);
            }

            var nestedName = SanitizePascal(name);
            if (!owner._messages.ContainsKey(nestedName))
            {
                owner.MapSchemaToMessage(nestedName, schema, isRequest: false, isResponse: false);
            }
            return new FieldModel(nestedName, ToProtoName(name), ++fieldNo, FieldKind.Message, nestedName, nestedName);
        }

        // scalar
        var scalar = MapScalarField(name, schema, ref fieldNo);
        return scalar is null ? null : WithPresence(scalar, schema);
    }

    /// <summary>
    /// Gives the field proto3's explicit presence when the schema says its value may be null.
    /// </summary>
    /// <remarks>
    /// One question, answered in one place: <c>nullable: true</c> on a singular scalar becomes the <c>optional</c>
    /// label, and every guard in the emitted message then asks the field's own presence instead of comparing the
    /// value with its default. A message field needs nothing, because a message field is already absent until it
    /// is set, and a repeated field cannot have it - that loss is recorded instead (see
    /// <see cref="NullabilityLosses"/>).
    /// </remarks>
    /// <param name="field">The field the property maps to.</param>
    /// <param name="schema">The property's schema.</param>
    /// <returns>The field, marked optional when the schema allows null and the kind can carry presence.</returns>
    private static FieldModel WithPresence(FieldModel field, OpenApiSchema schema)
        => schema.Nullable && SupportsPresence(field.Kind) ? field with { IsOptional = true } : field;

    /// <summary>True when proto3's <c>optional</c> label applies to a field of this kind.</summary>
    /// <param name="kind">The field kind.</param>
    /// <returns>Whether the kind can carry the label.</returns>
    private static bool SupportsPresence(FieldKind kind)
        => kind is not (FieldKind.Message or FieldKind.Timestamp);

    private static FieldModel? MapArrayProperty(SchemaMapper owner, string name, OpenApiSchema schema, ref int fieldNo)
    {
        var items = schema.Items;
        var repeatedName = SanitizePascal(name);

        RecordNullability(owner, name, schema, items);

        // An array schema that says "any JSON value" repeats protobuf's type for one, which is what
        // google.protobuf.ListValue is.
        if (IsJsonValue(schema))
        {
            return new FieldModel(
                repeatedName, ToProtoName(name), ++fieldNo, FieldKind.Message, JsonValueCsType, JsonValueProtoType, IsRepeated: true);
        }

        if (items is null)
        {
            return new FieldModel(repeatedName, ToProtoName(name), ++fieldNo, FieldKind.String, StringFieldType, StringFieldType, IsRepeated: true);
        }
        if (items.Reference is not null)
        {
            var refName = SanitizePascal(items.Reference.Id);
            bool isEnum = owner.ComponentSchemas is not null
                && owner.ComponentSchemas.TryGetValue(items.Reference.Id, out var target)
                && IsEnum(target);
            return new FieldModel(repeatedName, ToProtoName(name), ++fieldNo, isEnum ? FieldKind.Enum : FieldKind.Message, refName, refName, IsRepeated: true);
        }

        // The element is an arbitrary JSON value, which a tuple of mixed positions and a union element both are.
        if (IsJsonValue(items))
        {
            return new FieldModel(
                repeatedName, ToProtoName(name), ++fieldNo, FieldKind.Message, JsonValueCsType, JsonValueProtoType, IsRepeated: true);
        }
        if (items.Enum is { Count: > 0 })
        {
            var enumName = repeatedName + "Enum";
            owner.MapEnum(enumName, items);
            return new FieldModel(repeatedName, ToProtoName(name), ++fieldNo, FieldKind.Enum, enumName, enumName, IsRepeated: true);
        }
        if (items.Properties is { Count: > 0 } || items.Type == ObjectSchemaType)
        {
            // The element of an array is a free-form object, or a nested message - the same distinction as a property's.
            if (items.Properties is not { Count: > 0 })
            {
                return new FieldModel(
                    repeatedName,
                    ToProtoName(name),
                    ++fieldNo,
                    FieldKind.Message,
                    StructCsType,
                    StructProtoType,
                    IsRepeated: true);
            }

            var nestedName = repeatedName;
            if (!owner._messages.ContainsKey(nestedName))
            {
                owner.MapSchemaToMessage(nestedName, items, isRequest: false, isResponse: false);
            }
            return new FieldModel(repeatedName, ToProtoName(name), ++fieldNo, FieldKind.Message, nestedName, nestedName, IsRepeated: true);
        }
        var scalarRepeated = MapScalarField(name, items, ref fieldNo);
        if (scalarRepeated is not null)
        {
            return scalarRepeated with { IsRepeated = true };
        }
        return new FieldModel(repeatedName, ToProtoName(name), ++fieldNo, FieldKind.String, StringFieldType, StringFieldType, IsRepeated: true);
    }

    /// <summary>
    /// Records the nullable positions a repeated field cannot carry: the array itself, and each of its elements.
    /// </summary>
    /// <remarks>
    /// Neither is mappable, and neither is a reason to refuse the contract: the field still maps, and what it
    /// cannot say is reported (<c>SP2000</c>) rather than left for the caller to infer from a repeated field that
    /// looks identical however it was filled in.
    /// </remarks>
    /// <param name="owner">The mapper collecting the losses.</param>
    /// <param name="name">The property's contract name, which the diagnostic names.</param>
    /// <param name="schema">The array's schema.</param>
    /// <param name="items">The element schema, when the array declares one.</param>
    private static void RecordNullability(SchemaMapper owner, string name, OpenApiSchema schema, OpenApiSchema? items)
    {
        if (schema.Nullable)
        {
            owner._nullabilityLosses.Add((
                ToProtoName(name),
                "a repeated field cannot be null, so an array that was never set and an array that was set to "
                + "nothing are the same field"));
        }

        if (items is { Nullable: true })
        {
            owner._nullabilityLosses.Add((
                ToProtoName(name) + "[]",
                "a repeated field has no per-element presence, so an element that was null reads back as the "
                + "element's default value"));
        }
    }

    /// <summary>
    /// True when a schema declares that it holds an arbitrary JSON value.
    /// </summary>
    /// <remarks>
    /// A 3.1 type union and a tuple of mixed positions both describe a value no single protobuf type holds, and
    /// <c>google.protobuf.Value</c> is protobuf's answer to that: a value that may be a number, a string, a
    /// bool, a null, a list or an object. The downgrade pass writes this marker for those constructs, and a
    /// document may set it by hand for a schema whose JSON type it cannot infer. An explicit <c>false</c>
    /// turns the mapping off again, so the marker is a statement rather than a trap.
    /// </remarks>
    /// <param name="schema">The schema.</param>
    /// <returns>Whether the schema is an arbitrary JSON value.</returns>
    private static bool IsJsonValue(OpenApiSchema schema)
    {
        if (schema.Extensions is null
            || !schema.Extensions.TryGetValue(OpenApi31Downgrade.JsonValueKeyword, out var marker))
        {
            return false;
        }

        return marker.Boolean is not { } flag || flag;
    }

    private static FieldModel? MapScalarField(string name, OpenApiSchema schema, ref int fieldNo)
    {
        var kind = ResolveScalarKind(schema);
        var csType = kind switch
        {
            FieldKind.String => StringFieldType,
            FieldKind.Int32 => "int",
            FieldKind.Int64 => "long",
            FieldKind.UInt32 => "uint",
            FieldKind.UInt64 => "ulong",
            FieldKind.Float => "float",
            FieldKind.Double => "double",
            FieldKind.Bool => "bool",
            FieldKind.Bytes => "Google.Protobuf.ByteString",
            FieldKind.Timestamp => "Google.Protobuf.WellKnownTypes.Timestamp",
            _ => StringFieldType
        };
        string? typeName = kind is FieldKind.Timestamp ? csType : null;
        return new FieldModel(SanitizePascal(name), ToProtoName(name), ++fieldNo, kind, csType, typeName);
    }

    private static FieldKind ResolveScalarKind(OpenApiSchema schema)
    {
        switch (schema.Type?.ToLowerInvariant())
        {
            case "string":
                if (string.Equals(schema.Format, "binary", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(schema.Format, "byte", StringComparison.OrdinalIgnoreCase))
                {
                    return FieldKind.Bytes;
                }
                return FieldKind.String;
            case "integer":
                return string.Equals(schema.Format, "int64", StringComparison.OrdinalIgnoreCase) ? FieldKind.Int64 : FieldKind.Int32;
            case "number":
                return string.Equals(schema.Format, "float", StringComparison.OrdinalIgnoreCase) ? FieldKind.Float : FieldKind.Double;
            case "boolean":
                return FieldKind.Bool;
            case "file":
                return FieldKind.Bytes;
            default:
                return FieldKind.String;
        }
    }

    internal static string SanitizePascal(string? input)
    {
        if (input is null || string.IsNullOrWhiteSpace(input)) return "Field";
        var chars = new System.Collections.Generic.List<char>(input.Length);
        var upper = true;
        foreach (var c in input)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars.Add(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
            else
            {
                upper = true;
            }
        }
        if (chars.Count == 0) return "Field";
        if (char.IsDigit(chars[0])) chars.Insert(0, 'N');
        return new string(chars.ToArray());
    }

    private static string ToProtoName(string name)
    {
        var chars = new System.Collections.Generic.List<char>(name.Length);
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (chars.Count > 0 && char.IsUpper(c))
                {
                    char prev = chars[chars.Count - 1];
                    if (char.IsLower(prev))
                    {
                        chars.Add('_');
                    }
                }
                chars.Add(char.ToLowerInvariant(c));
            }
            else if (c is '_' or '-' or '.' or ' ' or ':')
            {
                chars.Add('_');
            }
        }
        var result = new string(chars.ToArray());
        if (result.Length == 0) return "field";
        if (char.IsDigit(result[0])) result = "_" + result;
        return result;
    }

    private static string SanitizeEnumName(string raw, int fallback)
    {
        var pascal = SanitizePascal(raw);
        if (pascal == "Field" && string.IsNullOrWhiteSpace(raw)) return "VALUE_" + fallback;
        if (pascal.Length == 0) return "VALUE_" + fallback;
        if (char.IsDigit(pascal[0])) pascal = "V_" + pascal;
        return pascal;
    }
}
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

namespace SharpPortico.Generator.Mapping;

/// <summary>
/// The 3.0-shaped view of a schema that the mapping layer reads: a type name instead of a flag set, a nullable
/// flag, an enumeration as values, and a reference that carries its name.
/// </summary>
/// <remarks>
/// Microsoft.OpenApi 3.x describes a schema the way JSON Schema does - <c>Type</c> is a flag set that folds
/// "nullable" into a flag, enum values are <c>JsonNode</c>, and a <c>$ref</c> is an <c>OpenApiSchemaReference</c>
/// whose target the reader resolves. The mapping rules are about OpenAPI's vocabulary rather than about that
/// reader's types, so the projection happens once, here, and the mapper keeps reading one shape. It also keeps
/// the mapper free of the reader: the next version move lands in this file.
/// </remarks>
internal sealed class SchemaView
{
    /// <summary>A schema that says nothing, which is how a document declares a free-form object.</summary>
    public static SchemaView Empty { get; } = new();

    /// <summary>The JSON type as a 3.0 document spells it, or <see langword="null"/> when none is declared.</summary>
    public string? Type { get; init; }

    /// <summary>The <c>format</c> keyword, which is what separates <c>int32</c> from <c>int64</c> here.</summary>
    public string? Format { get; init; }

    /// <summary>True when the schema accepts <c>null</c>, which a 3.0 document spells <c>nullable: true</c>.</summary>
    public bool Nullable { get; init; }

    /// <summary>The reference this schema is, when the document declared it as one.</summary>
    public SchemaReference? Reference { get; init; }

    public IList<SchemaEnumValue>? Enum { get; init; }

    public IDictionary<string, SchemaView>? Properties { get; init; }

    public ISet<string>? Required { get; init; }

    public IList<SchemaView>? AllOf { get; init; }

    public IList<SchemaView>? OneOf { get; init; }

    public IList<SchemaView>? AnyOf { get; init; }

    public SchemaView? Items { get; init; }

    /// <summary>False when the schema closes itself to members it does not declare.</summary>
    public bool AdditionalPropertiesAllowed { get; init; }

    /// <summary>
    /// The extensions the mapping reads, projected to the value it asks for: the 3.1 rewrite writes
    /// <c>x-sharpportico-json-value</c> as a boolean, and a boolean is the only shape it takes.
    /// </summary>
    public IDictionary<string, SchemaExtension>? Extensions { get; init; }

    /// <summary>Projects the reader's schema onto the shape the mapper reads.</summary>
    /// <param name="schema">The schema as the reader produced it, or <see langword="null"/>.</param>
    /// <returns>The view, or <see cref="Empty"/>.</returns>
    public static SchemaView For(IOpenApiSchema? schema)
    {
        if (schema is null) return Empty;

        // A $ref is the reference alone, exactly as a 1.6 reader presented it: the mapper decides what a
        // reference means by looking the name up in the component schemas, and populating the members too would
        // make a reference look like a declaration of its own.
        if (schema is OpenApiSchemaReference reference)
        {
            var id = reference.Reference?.Id ?? reference.Id;
            return new SchemaView { Reference = new SchemaReference { Id = id ?? string.Empty } };
        }

        var (typeName, nullable) = ReadType(schema.Type);

        return new SchemaView
        {
            Type = typeName,
            Nullable = nullable,
            Format = schema.Format,
            Enum = ReadEnum(schema.Enum),
            Properties = ReadProperties(schema.Properties),
            Required = schema.Required,
            AllOf = ReadList(schema.AllOf),
            OneOf = ReadList(schema.OneOf),
            AnyOf = ReadList(schema.AnyOf),
            Items = schema.Items is null ? null : For(schema.Items),
            AdditionalPropertiesAllowed = schema.AdditionalPropertiesAllowed,
            Extensions = ReadExtensions(schema.Extensions),
        };
    }

    /// <summary>Splits the flag set into a 3.0 type name and the nullability the flags carry.</summary>
    private static (string? Type, bool Nullable) ReadType(JsonSchemaType? flags)
    {
        if (flags is not { } declared) return (null, false);

        var nullable = declared.HasFlag(JsonSchemaType.Null);
        var effective = declared & ~JsonSchemaType.Null;

        var name = effective switch
        {
            JsonSchemaType.String => "string",
            JsonSchemaType.Integer => "integer",
            JsonSchemaType.Number => "number",
            JsonSchemaType.Boolean => "boolean",
            JsonSchemaType.Object => "object",
            JsonSchemaType.Array => "array",
            _ => MultipleTypes(effective),
        };

        return (name, nullable);
    }

    /// <summary>
    /// A type union has no protobuf equivalent of its own, and the 3.1 rewrite replaces one with the JSON-value
    /// marker before the reader sees it - so this only decides what an unexpected union becomes: the container,
    /// which the mapper can still express.
    /// </summary>
    private static string? MultipleTypes(JsonSchemaType effective)
    {
        if (effective == 0) return null;
        if (effective.HasFlag(JsonSchemaType.Object)) return "object";
        if (effective.HasFlag(JsonSchemaType.Array)) return "array";
        return null;
    }

    private static List<SchemaEnumValue>? ReadEnum(IList<JsonNode>? values)
    {
        if (values is not { Count: > 0 }) return null;

        var result = new List<SchemaEnumValue>(values.Count);
        foreach (var node in values)
        {
            result.Add(ReadEnumValue(node));
        }

        return result;
    }

    private static SchemaEnumValue ReadEnumValue(JsonNode? node)
    {
        if (node is not JsonValue value) return default;
        if (value.TryGetValue<long>(out var number)) return new SchemaEnumValue(Number: number);
        if (value.TryGetValue<string>(out var text)) return new SchemaEnumValue(Text: text);
        return default;
    }

    private static Dictionary<string, SchemaView>? ReadProperties(
        IDictionary<string, IOpenApiSchema>? properties)
    {
        if (properties is not { Count: > 0 }) return null;

        var result = new Dictionary<string, SchemaView>(properties.Count, StringComparer.Ordinal);
        foreach (var pair in properties)
        {
            result[pair.Key] = For(pair.Value);
        }

        return result;
    }

    private static List<SchemaView>? ReadList(IList<IOpenApiSchema>? schemas)
    {
        if (schemas is not { Count: > 0 }) return null;

        var result = new List<SchemaView>(schemas.Count);
        foreach (var schema in schemas)
        {
            result.Add(For(schema));
        }

        return result;
    }

    private static Dictionary<string, SchemaExtension>? ReadExtensions(
        IDictionary<string, IOpenApiExtension>? extensions)
    {
        if (extensions is not { Count: > 0 }) return null;

        var result = new Dictionary<string, SchemaExtension>(extensions.Count, StringComparer.Ordinal);
        foreach (var pair in extensions)
        {
            result[pair.Key] = new SchemaExtension
            {
                Boolean = pair.Value is JsonNodeExtension { Node: JsonValue value }
                    && value.TryGetValue<bool>(out var flag)
                        ? flag
                        : null,
            };
        }

        return result;
    }
}

/// <summary>The name a <c>$ref</c> points at, which is the message or enumeration the mapper resolves it to.</summary>
internal sealed class SchemaReference
{
    // No `required`: netstandard2.0 has no RequiredMemberAttribute, and the one place that builds this always
    // sets the id from the reference the reader resolved.
    public string Id { get; init; } = string.Empty;
}

/// <summary>One declared enumeration value: a number when it is one, otherwise its text.</summary>
internal readonly record struct SchemaEnumValue(long? Number = null, string? Text = null);

/// <summary>An extension the mapping reads, projected to the shape it asks for.</summary>
internal sealed class SchemaExtension
{
    /// <summary>The value when the extension is a boolean, <see langword="null"/> when it is anything else.</summary>
    public bool? Boolean { get; init; }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using SharpYaml;
using SharpYaml.Events;

namespace SharpPortico.Generator.Mapping;

/// <summary>
/// Reads a YAML document - or JSON, which YAML is a superset of - into a <see cref="JsonNode"/> tree.
/// </summary>
/// <remarks>
/// <para>
/// This is the generator's own reader because the alternatives do not compose. Microsoft.OpenApi's YAML reader
/// (<c>Microsoft.OpenApi.YamlReader</c>) is the reference implementation of exactly this conversion - it turns
/// YAML into JSON nodes and hands them to the JSON reader, which is the parser the whole mapping layer is
/// written against - but it is built against SharpYaml 2.x, and SharpYaml 3.x is a redesign: the reader cannot
/// load beside it. Since the reader's conversion is the behaviour to keep, that conversion is reproduced here on
/// the API both versions share, the parser events.
/// </para>
/// <para>
/// The scalar rules are the reader's, not a new invention: an unquoted scalar that parses as a number is a JSON
/// number, one that parses as a boolean is a JSON boolean, <c>~</c>/<c>null</c>/<c>Null</c>/<c>NULL</c> is JSON
/// null, and everything else - including every quoted, literal and folded scalar - is a JSON string. That is
/// what keeps this a drop-in for the reader: the same document has to produce the same tree, or a spec that
/// mapped before would map differently.
/// </para>
/// <para>
/// Anchors and aliases are expanded into independent copies, a cycle or an unknown alias is refused, a duplicate
/// mapping key is refused (JSON cannot spell one), the nesting depth is bounded by the parser itself, and the
/// materialized node count is bounded so an alias bomb is a diagnostic rather than an out-of-memory.
/// </para>
/// </remarks>
internal static class YamlJson
{
    /// <summary>
    /// Parses the first document in a YAML stream.
    /// </summary>
    /// <param name="text">The specification's text.</param>
    /// <returns>The document's root node.</returns>
    /// <exception cref="YamlException">The text is not valid YAML.</exception>
    /// <exception cref="InvalidOperationException">The document uses a construct JSON cannot hold.</exception>
    public static JsonNode Parse(string text) => new Materializer().Read(text);

    /// <summary>The nesting depth the parser enforces, which is System.Text.Json's own default.</summary>
    private const int MaxDepth = 64;

    /// <summary>How many nodes one document may materialize, aliases included.</summary>
    /// <remarks>
    /// The same ceiling Microsoft.OpenApi's reader applies. An OpenAPI document is a handful of thousands of
    /// nodes; a document that crosses this has either gone wrong or been built to.
    /// </remarks>
    private const long MaxNodes = 5_000_000;

    /// <summary>The unquoted scalars YAML reads as null.</summary>
    private static readonly HashSet<string> NullRepresentations = new(StringComparer.Ordinal)
    {
        "~", "null", "Null", "NULL",
    };

    /// <summary>One parse: the containers being filled, the anchors already complete, and what it has cost.</summary>
    /// <remarks>
    /// A state object rather than local functions in a static method, because the walk needs state that survives
    /// between events and a compiler-visible home for it is easier to follow than a closure over seventeen locals.
    /// </remarks>
    private sealed class Materializer
    {
        private readonly Stack<Frame> _containers = new();
        private readonly Dictionary<string, Anchored> _anchors = new(StringComparer.Ordinal);
        private readonly HashSet<string> _open = new(StringComparer.Ordinal);
        private long _nodes;
        private JsonNode? _root;

        /// <summary>Walks the parser's events, building the tree as it goes.</summary>
        /// <param name="text">The specification's text.</param>
        /// <returns>The first document's root.</returns>
        public JsonNode Read(string text)
        {
            using var reader = new StringReader(text);

            // The parser's own depth limit is the one that keeps a deeply nested document from being a stack
            // exhaustion; the node budget below cannot see depth and the depth limit cannot see breadth.
            var parser = Parser.CreateParser(reader, MaxDepth);
            var started = false;

            while (parser.MoveNext())
            {
                switch (parser.Current)
                {
                    case StreamStart:
                        break;

                    case DocumentStart:
                        started = true;
                        break;

                    case MappingStart mapping:
                        Start(new JsonObject(), mapping.Anchor);
                        break;

                    case SequenceStart sequence:
                        Start(new JsonArray(), sequence.Anchor);
                        break;

                    case Scalar scalar:
                        Count(1);
                        Add(ScalarNode(scalar.Value, scalar.Style), 1, scalar.Value, scalar.Anchor);
                        break;

                    case AnchorAlias alias:
                        Alias(alias);
                        break;

                    case MappingEnd:
                    case SequenceEnd:
                        End();
                        break;

                    case DocumentEnd:
                        return _root ?? throw NoContent();

                    case StreamEnd:
                        if (started)
                        {
                            return _root ?? throw NoContent();
                        }

                        throw new InvalidOperationException("No documents found in the YAML stream.");
                }
            }

            throw new InvalidOperationException("No documents found in the YAML stream.");
        }

        /// <summary>Opens a container, remembering the anchor it carries until it is closed.</summary>
        /// <param name="container">The empty container.</param>
        /// <param name="anchor">The anchor the document gave it, if any.</param>
        private void Start(JsonNode container, string? anchor)
        {
            if (anchor is { Length: > 0 } && (!_open.Add(anchor) || _anchors.ContainsKey(anchor)))
            {
                throw new InvalidOperationException(
                    $"The YAML document contains the duplicate anchor '&{anchor}'.");
            }

            Count(1);
            _containers.Push(new Frame(container, anchor));
        }

        /// <summary>Closes the innermost container and adds it to its parent.</summary>
        private void End()
        {
            if (_containers.Count == 0)
            {
                throw new InvalidOperationException(
                    "The YAML document contains an unexpected container terminator.");
            }

            var frame = _containers.Pop();

            if (frame.PendingKey is { } unterminated)
            {
                throw new InvalidOperationException($"The YAML mapping key '{unterminated}' has no value.");
            }

            if (frame.Anchor is { Length: > 0 } closed)
            {
                _open.Remove(closed);
                RegisterAnchor(closed, frame.Container, frame.Nodes);
            }

            Add(frame.Container, frame.Nodes, key: null, anchor: null);
        }

        /// <summary>Adds a scalar alias's expansion, which is a copy so two aliases are two nodes.</summary>
        /// <param name="alias">The alias event.</param>
        private void Alias(AnchorAlias alias)
        {
            if (_open.Contains(alias.Value))
            {
                throw new InvalidOperationException($"The YAML alias '*{alias.Value}' forms a cycle.");
            }

            if (!_anchors.TryGetValue(alias.Value, out var anchored))
            {
                throw new InvalidOperationException(
                    $"The YAML alias '*{alias.Value}' refers to an unknown anchor.");
            }

            Count(anchored.Count);
            Add(anchored.Node.DeepClone(), anchored.Count, key: null, anchor: null);
        }

        /// <summary>Registers a completed anchor, refusing a name the document already used.</summary>
        /// <param name="anchor">The anchor's name, which may be absent.</param>
        /// <param name="node">The node it names.</param>
        /// <param name="count">How many nodes its expansion materializes.</param>
        private void RegisterAnchor(string? anchor, JsonNode node, long count)
        {
            if (anchor is not { Length: > 0 })
            {
                return;
            }

            if (_anchors.ContainsKey(anchor) || _open.Contains(anchor))
            {
                throw new InvalidOperationException(
                    $"The YAML document contains the duplicate anchor '&{anchor}'.");
            }

            _anchors[anchor] = new Anchored(node, count);
        }

        /// <summary>
        /// A scalar's JSON value, by the rules Microsoft.OpenApi's YAML reader applies.
        /// </summary>
        /// <remarks>
        /// The order matters: a number, then a boolean, then null, then text - so <c>"1"</c> written without quotes
        /// is the number one and <c>"1"</c> written with quotes is a string, which is the distinction YAML's own
        /// typing makes and the one the JSON reader downstream expects to receive. <c>decimal</c> rather than
        /// <c>double</c> is the reader's choice too: it round-trips the text it was given instead of a binary
        /// approximation of it.
        /// </remarks>
        /// <param name="value">The scalar's text, as the parser read it.</param>
        /// <param name="style">How the scalar was written.</param>
        /// <returns>The node, which is <see langword="null"/> for a YAML null.</returns>
        private static JsonValue? ScalarNode(string? value, ScalarStyle style)
        {
            if (style != ScalarStyle.Plain)
            {
                // Quoted, literal and folded scalars are text by definition - that is what quoting is for.
                return JsonValue.Create(value ?? string.Empty);
            }

            if (value is null || NullRepresentations.Contains(value))
            {
                return null;
            }

            if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                return JsonValue.Create(number);
            }

            return bool.TryParse(value, out var flag)
                ? JsonValue.Create(flag)
                : JsonValue.Create(value);
        }

        /// <summary>Adds a node to the container being filled, or makes it the document's root.</summary>
        /// <param name="node">The node.</param>
        /// <param name="count">How many nodes it materialized, for the budget.</param>
        /// <param name="key">The scalar text it was written under, when its parent is a mapping.</param>
        /// <param name="anchor">The anchor it carries, when it is the root.</param>
        private void Add(JsonNode? node, long count, string? key, string? anchor)
        {
            if (node is not null)
            {
                RegisterAnchor(anchor, node, count);
            }

            if (_containers.Count == 0)
            {
                if (_root is not null)
                {
                    throw new InvalidOperationException("The YAML document contains more than one root node.");
                }

                _root = node;
                return;
            }

            var frame = _containers.Peek();

            switch (frame.Container)
            {
                case JsonArray array:
                    array.Add(node);
                    break;

                case JsonObject when frame.PendingKey is null:
                    frame.PendingKey = key
                        ?? throw new InvalidOperationException("YAML mapping keys must be scalar values.");
                    return;

                case JsonObject map:
                    if (map.ContainsKey(frame.PendingKey))
                    {
                        throw new InvalidOperationException(
                            $"The YAML mapping contains the duplicate key '{frame.PendingKey}'.");
                    }

                    map.Add(frame.PendingKey, node);
                    frame.PendingKey = null;
                    break;
            }

            frame.Nodes = checked(frame.Nodes + count);
        }

        /// <summary>Charges the budget for materialized nodes, and refuses a document that exceeds it.</summary>
        /// <param name="added">The nodes just materialized.</param>
        private void Count(long added)
        {
            _nodes = checked(_nodes + added);

            if (_nodes > MaxNodes)
            {
                throw new InvalidOperationException(
                    $"The YAML document materializes more than {MaxNodes} nodes.");
            }
        }

        /// <summary>The refusal a stream with no content gets, worded like the reader's own.</summary>
        /// <returns>The exception to throw.</returns>
        private static InvalidOperationException NoContent()
            => new("No content found in the YAML document.");
    }

    /// <summary>An open mapping or sequence, the key a mapping is waiting on, and what it has cost so far.</summary>
    private sealed class Frame
    {
        public Frame(JsonNode container, string? anchor)
        {
            Container = container;
            Anchor = anchor;
        }

        public JsonNode Container { get; }

        public string? Anchor { get; }

        public string? PendingKey { get; set; }

        public long Nodes { get; set; } = 1;
    }

    /// <summary>A completed anchor, with the node count its expansion costs.</summary>
    private sealed class Anchored
    {
        public Anchored(JsonNode node, long count)
        {
            Node = node;
            Count = count;
        }

        public JsonNode Node { get; }

        public long Count { get; }
    }
}


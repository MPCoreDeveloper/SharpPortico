using System;
using System.Linq;
using SharpPortico.Tests.Infrastructure;
using Xunit;

namespace SharpPortico.Tests;

/// <summary>
/// The YAML features a specification may use that are not plain nested mappings: anchors and aliases, and the
/// constructs JSON cannot represent, which are refused rather than guessed at.
/// </summary>
/// <remarks>
/// These are here because the YAML reading is this repository's own since SharpYaml 3.x (see
/// <c>Mapping/YamlJson.cs</c>): before that it was a package, and a package's behaviour is not something this suite
/// has to hold. An anchor that stopped expanding would surface as a field of a message nobody declared, so the
/// expansion is checked where the consumer would feel it - in the descriptor.
/// </remarks>
public class YamlReadingTests
{
    /// <summary>The service the documents in this file generate.</summary>
    private const string ServiceName = "ThingService";

    /// <summary>An anchor is expanded into every place its alias appears, not shared as one node.</summary>
    /// <remarks>
    /// Sharing would be a tree with two parents, which JSON cannot hold; copying is what the reader did and what a
    /// document expects, since editing one copy must not edit the other. The proof is the descriptor: the alias
    /// form and the written-out form have to produce the same one, byte for byte.
    /// </remarks>
    [Fact]
    public void An_Anchor_Is_Expanded_Wherever_It_Is_Aliased()
    {
        const string header = "openapi: 3.0.3\ninfo: { title: Aliases, version: 1.0.0 }";
        const string body = "      responses:\n        '204': { description: accepted }";
        const string operation =
            "paths:\n  /things:\n    post:\n      operationId: CreateThing\n      requestBody:\n        required: true\n" +
            "        content:\n          application/json:\n            schema:\n              type: object\n" +
            "              properties:\n";

        var anchored = GeneratorTestDriver.Proto(
            header + "\n" + operation +
            "                first: &shared\n                  type: object\n                  properties:\n" +
            "                    label: { type: string }\n                second: *shared\n" + body,
            serviceName: ServiceName);

        var written = GeneratorTestDriver.Proto(
            header + "\n" + operation +
            "                first:\n                  type: object\n                  properties:\n" +
            "                    label: { type: string }\n" +
            "                second:\n                  type: object\n                  properties:\n" +
            "                    label: { type: string }\n" + body,
            serviceName: ServiceName);

        Assert.Equal(written, anchored);
        Assert.Contains("First first = 1;", anchored, StringComparison.Ordinal);
        Assert.Contains("Second second = 2;", anchored, StringComparison.Ordinal);
    }

    /// <summary>A mapping with two keys of one name is refused, because JSON cannot spell one.</summary>
    [Fact]
    public void A_Duplicate_Key_Is_Refused()
    {
        var result = GeneratorTestDriver.TryRun(
            Spec(
                SpecLines.OpenApi30,
                "info: { title: Duplicate, version: 1.0.0 }",
                SpecLines.Paths,
                "  /things:",
                SpecLines.Get,
                "      operationId: GetThings",
                SpecLines.Responses,
                "        '200': { description: ok }",
                "        '200': { description: also ok }"),
            serviceName: ServiceName);

        Assert.Contains(result.Diagnostics, d => d.StartsWith("SP1000", StringComparison.Ordinal));
    }

    /// <summary>An alias that names no anchor is refused, naming the alias.</summary>
    [Fact]
    public void An_Alias_That_Names_Nothing_Is_Refused()
    {
        var result = GeneratorTestDriver.TryRun(
            Spec(
                SpecLines.OpenApi30,
                "info: { title: Dangling, version: 1.0.0 }",
                "paths: {}",
                SpecLines.Components,
                SpecLines.Schemas,
                "    Thing: *nowhere"),
            serviceName: ServiceName);

        var refusal = result.Diagnostics.FirstOrDefault(d => d.StartsWith("SP1000", StringComparison.Ordinal));

        Assert.NotNull(refusal);
        Assert.Contains("nowhere", refusal, StringComparison.Ordinal);
    }

    private static string Spec(params string[] lines) => string.Join('\n', lines);
}

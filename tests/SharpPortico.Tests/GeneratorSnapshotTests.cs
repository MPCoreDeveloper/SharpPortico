using System;
using System.IO;
using SharpPortico.Tests.Infrastructure;
using Xunit;

namespace SharpPortico.Tests;

public class GeneratorSnapshotTests
{
    private static readonly string SpecPath = Path.Combine(
        Path.GetDirectoryName(typeof(GeneratorSnapshotTests).Assembly.Location)!,
        "openapi", "petstore.yaml");

    [Fact]
    public void Petstore_Generates_Service_With_Clean_Diagnostics()
    {
        var spec = File.ReadAllText(SpecPath);
        var result = GeneratorTestDriver.Run(spec, serviceName: "PetService", namespaceName: "SharpPortico.Samples.Generated");

        // No mapping diagnostics from the generated code.
        Assert.Empty(result.Diagnostics);
        // Exactly two source files emitted: C# (.g.cs) + proto descriptor (.proto.cs).
        Assert.Equal(2, result.Sources.Count);
        // The generated code includes the gRPC service contract.
        Assert.Contains("public static partial class PetService", result.GeneratedSource);
        Assert.Contains("public sealed partial class PetServiceClient", result.GeneratedSource);
        Assert.Contains("public abstract partial class PetServiceBase", result.GeneratedSource);
        // Messages + enum.
        Assert.Contains("public sealed partial class Pet :", result.GeneratedSource);
        Assert.Contains("public enum StatusEnum", result.GeneratedSource);

        // A string property is field-backed - C# 14's `field` keyword - so the emitted type declares no
        // `_field_Name` member for it, while the getter still answers the protobuf default. The compilation
        // tests prove the shape is accepted at C# 14 and C# 15; this is what proves the shape is emitted.
        Assert.Contains("get => field ?? string.Empty;", result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("_field_Name", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Petstore_Generated_Code_Compiles_With_Real_References()
    {
        var spec = File.ReadAllText(SpecPath);
        var result = GeneratorTestDriver.Run(spec, serviceName: "PetService", namespaceName: "SharpPortico.Samples.Generated");

        Assert.Empty(result.Diagnostics);
        Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values));
    }
}

using System;
using System.IO;
using Microsoft.CodeAnalysis.CSharp;
using SharpPortico.Tests.Infrastructure;
using Xunit;

namespace SharpPortico.Tests;

/// <summary>
/// The generated contract is compiled, not just inspected.
/// </summary>
/// <remarks>
/// A specification can map cleanly and still emit code that does not compile - and that is the failure a
/// consumer cannot work around, because the error is inside a generated file. Every case here compiles the
/// emission for real.
/// </remarks>
public class GeneratedCodeCompilationTests
{
    private static string Spec(params string[] lines) => string.Join('\n', lines);

    private static readonly string PetstorePath = Path.Combine(
        Path.GetDirectoryName(typeof(GeneratedCodeCompilationTests).Assembly.Location)!,
        "openapi", "petstore.yaml");

    [Fact]
    public void The_Petstore_Contract_Compiles()
    {
        var result = GeneratorTestDriver.Run(
            File.ReadAllText(PetstorePath),
            serviceName: "PetService",
            namespaceName: "SharpPortico.Samples.Generated");

        Assert.Empty(result.Diagnostics);
        Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values));
    }

    /// <summary>
    /// The emission compiles at every language version a consumer may pin, which is what this package promises:
    /// the runtime is net11.0, but a project may still pin `LangVersion`, and the generated file has to compile in
    /// both worlds.
    /// </summary>
    /// <remarks>
    /// C# 14 is the floor - it is the language the emission is written in, and the `field` keyword it uses for a
    /// string property's backing field is a C# 14 feature. C# 15 is what a net11.0 project gets by default, so the
    /// two are the ends of the range: a construct only the newer compiler accepts would break the older half
    /// unnoticed, and one the newer compiler rejects was never noticed while only the older one was checked.
    /// </remarks>
    /// <param name="languageVersion">The version to compile the emission at.</param>
    [Theory]
    [InlineData(LanguageVersion.CSharp14)]
    [InlineData(LanguageVersion.CSharp15)]
    public void The_Contract_Compiles_At_Every_Language_Version_A_Consumer_May_Pin(LanguageVersion languageVersion)
    {
        var result = GeneratorTestDriver.Run(
            File.ReadAllText(PetstorePath),
            serviceName: "PetService",
            namespaceName: "SharpPortico.Samples.Generated");

        Assert.Empty(result.Diagnostics);
        Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values, languageVersion));
    }

    [Fact]
    public void A_Free_Form_Response_Compiles()
    {
        // A free-form answer is where the message declaration, the descriptor's import and the client's convenience
        // overload all meet - and each of the three has named the proto type at some point, which is a type that
        // exists in the descriptor and not in C#.
        var result = GeneratorTestDriver.Run(
            Spec(
                "openapi: 3.0.3",
                "info: { title: FreeForm, version: 1.0.0 }",
                "paths:",
                "  /things:",
                "    get:",
                "      operationId: GetThings",
                "      responses:",
                "        '200':",
                "          description: ok",
                "          content:",
                "            application/json:",
                "              schema: { type: object, additionalProperties: true }"),
            serviceName: "FreeFormService");

        Assert.Empty(result.Diagnostics);
        Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values));
    }

    [Fact]
    public void A_Message_With_Two_Enum_Fields_Compiles()
    {
        // The deserialiser declares a local per enum field, so two enums in one message used to emit "var v"
        // twice into the same switch scope - CS0128, in generated code, for a contract that maps cleanly.
        // Each case body now has its own scope, which is also what protoc emits.
        var spec = Spec(
            "openapi: 3.0.3",
            "info: { title: Tickets, version: 1.0.0 }",
            "paths:",
            "  /tickets:",
            "    post:",
            "      operationId: CreateTicket",
            "      requestBody:",
            "        required: true",
            "        content:",
            "          application/json:",
            "            schema: { $ref: '#/components/schemas/Ticket' }",
            "      responses:",
            "        '200':",
            "          description: ok",
            "          content:",
            "            application/json:",
            "              schema: { $ref: '#/components/schemas/Ticket' }",
            "components:",
            "  schemas:",
            "    Ticket:",
            "      type: object",
            "      properties:",
            "        severity: { $ref: '#/components/schemas/Severity' }",
            "        state: { $ref: '#/components/schemas/State' }",
            "    Severity:",
            "      type: string",
            "      enum: [unspecified, low, high]",
            "    State:",
            "      type: string",
            "      enum: [unspecified, open, closed]");

        var result = GeneratorTestDriver.Run(spec, serviceName: "TicketService");

        Assert.Empty(result.Diagnostics);
        Assert.Empty(GeneratedCodeCompiler.Errors(result.Sources.Values));
    }
}

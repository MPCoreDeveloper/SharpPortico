namespace SharpPortico.Tests.Infrastructure;

/// <summary>
/// The YAML lines the OpenAPI documents in this suite are assembled from.
/// </summary>
/// <remarks>
/// A document is written one line per argument, at the indentation it has in the file, so the same structural line -
/// <c>responses:</c>, a <c>'200':</c> with a description, an <c>application/json</c> content - appears in document
/// after document. Naming them once keeps a reviewer's eye on the line that differs between two documents, and it
/// keeps a literal from being repeated often enough that Sonar's S1192 asks for exactly this. The names say where
/// the line sits: <see cref="Get"/>, <see cref="Responses"/> and <see cref="OkResponse"/> are the four-, six- and
/// eight-space steps of one operation, and the <c>Body</c>/<c>Response</c> pairs are the same construct in the two
/// places a document carries one, which have different indentations and therefore different strings.
/// </remarks>
internal static class SpecLines
{
    /// <summary>The version line of a 3.0 document.</summary>
    internal const string OpenApi30 = "openapi: 3.0.3";

    /// <summary>The info block of a document about pets, which is what most of these tests are about.</summary>
    internal const string Info = "info: { title: Pets, version: 1.0.0 }";

    /// <summary>The paths mapping, at the root.</summary>
    internal const string Paths = "paths:";

    /// <summary>A GET operation of a path item.</summary>
    internal const string Get = "    get:";

    /// <summary>A POST operation of a path item.</summary>
    internal const string Post = "    post:";

    /// <summary>The responses mapping of an operation.</summary>
    internal const string Responses = "      responses:";

    /// <summary>The 200 response of an operation.</summary>
    internal const string OkResponse = "        '200':";

    /// <summary>The description of that response.</summary>
    internal const string OkDescription = "          description: ok";

    /// <summary>The content mapping of a response.</summary>
    internal const string ResponseContent = "          content:";

    /// <summary>The JSON media type of a response.</summary>
    internal const string JsonResponse = "            application/json:";

    /// <summary>The schema of a response body.</summary>
    internal const string ResponseSchema = "              schema:";

    /// <summary>A response body the schema describes as an array.</summary>
    internal const string ArrayResponseSchema = "                type: array";

    /// <summary>The components mapping, at the root.</summary>
    internal const string Components = "components:";

    /// <summary>The schemas mapping below <see cref="Components"/>.</summary>
    internal const string Schemas = "  schemas:";

    /// <summary>A schema declaration, three levels below the root.</summary>
    internal const string Pet = "    Pet:";

    /// <summary>A schema that is an object.</summary>
    internal const string ObjectSchema = "      type: object";

    /// <summary>The properties of such a schema.</summary>
    internal const string Properties = "      properties:";

    /// <summary>The request body of an operation.</summary>
    internal const string RequestBody = "      requestBody:";

    /// <summary>The line that makes a request body required.</summary>
    internal const string RequiredBody = "        required: true";

    /// <summary>The content mapping of a request body.</summary>
    internal const string BodyContent = "        content:";

    /// <summary>The JSON media type of a request body.</summary>
    internal const string JsonBody = "          application/json:";

    /// <summary>A request body whose schema is the <c>Pet</c> component.</summary>
    internal const string PetBodySchema = "            schema: { $ref: '#/components/schemas/Pet' }";

    /// <summary>One position of a tuple whose positions are integers.</summary>
    internal const string IntegerItem = "            - { type: integer }";
}

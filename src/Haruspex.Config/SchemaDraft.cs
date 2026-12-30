namespace Haruspex.Config;

/// <summary>
/// The rules haruspex reads a schema by, oldest first (<see cref="SchemaDialects"/>): a draft of JSON Schema, or an OpenAPI version before 3.1,
/// whose schemas have keywords of draft 4's alone, with a few of their own.
/// </summary>
internal enum SchemaDraft
{
    /// <summary>Swagger 2.0, which has no <c>anyOf</c>, <c>oneOf</c> or <c>not</c>.</summary>
    Swagger20,

    /// <summary>OpenAPI 3.0, which has <c>nullable</c>.</summary>
    OpenApi30,
    Draft4,
    Draft6,
    Draft7,
    Draft201909,
    Draft202012,
}

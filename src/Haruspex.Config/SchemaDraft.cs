namespace Haruspex.Config;

/// <summary>A draft of JSON Schema haruspex reads a schema by, oldest first (<see cref="SchemaDialects"/>).</summary>
internal enum SchemaDraft
{
    Draft4,
    Draft6,
    Draft7,
    Draft201909,
    Draft202012,
}

namespace Haruspex.Config;

/// <summary>A document an OpenAPI document reads: its key (a full path or a URL), its root, and whether it is read as OpenAPI 3.0.</summary>
internal sealed record OpenApiDocument(string Key, JsonValue Root, bool Is30);

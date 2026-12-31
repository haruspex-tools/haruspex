namespace Haruspex.Config;

/// <summary>A document an OpenAPI document reads: its key (a full path or a URL), its root, and whether it is read as OpenAPI 3.0.</summary>
internal sealed record OpenApiDocument(string Key, JsonValue Root, bool Is30)
{
    /// <summary>
    /// The dialects of JSON Schema haruspex reads a document's schemas in: 2020-12, and OpenAPI 3.1's own, which adds to it only
    /// annotations. In another, a keyword may mean something else: before 2019-09, what stands beside a <c>$ref</c> doesn't apply. An empty fragment, a
    /// <c>#</c> at the end, names the same dialect.
    /// </summary>
    private static readonly string[] Dialects = ["https://json-schema.org/draft/2020-12/schema", "https://spec.openapis.org/oas/3.1/dialect/base"];

    /// <summary>How it was reached; null for one the config file names.</summary>
    public SchemaWay? Reached { get; init; }

    /// <summary>How it was reached.</summary>
    public SchemaWay Way => Reached ?? SchemaWay.To(Key, Root);

    /// <summary>Why its schemas can't be read; null when they can. An OpenAPI 3.1 document names its dialect in <c>jsonSchemaDialect</c>, a schema file in <c>$schema</c>.</summary>
    public string? DialectProblem { get; init; }

    /// <summary>Whether it is the schema file the config file names, or one that file refers to, whose schemas are read by the draft each names (<see cref="SchemaDialects"/>).</summary>
    public bool IsSchemaFile { get; init; }

    /// <summary>Why a schema whose dialect <paramref name="keyword"/> names, at <paramref name="place"/>, can't be read; null when it can, or no dialect is named.</summary>
    public static string? Problem(JsonMember? keyword, string place) =>
        keyword is null || (keyword.Value is JsonStringValue { Value: var named } && Dialects.Contains(named.EndsWith('#') ? named[..^1] : named))
            ? null
            : $"\"{keyword.Name}\" at {place} names a dialect haruspex doesn't read: it reads {string.Join(" and ", Dialects)}";
}

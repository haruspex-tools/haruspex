using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// The response the config file declares an external REST endpoint to send (0.36): the type of the body a call of
/// <c>sys.sp_invoke_external_rest_endpoint</c> reads into its envelope's <c>result</c> when it calls that endpoint. Recorded so that
/// a reader can tell what was declared from what was inferred, and so that a change to a schema file is a change to the document.
/// Why: docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md.
/// </summary>
/// <param name="Method">The HTTP method, one of <see cref="Methods"/>.</param>
/// <param name="Address">
/// The URL as the declaration writes it (<c>url</c>), each <c>{name}</c> standing for one segment or one value of the query: a
/// template, not a URL that can be parsed.
/// </param>
/// <param name="Schema">
/// The file the response's schema is in, relative to the folder of the config file that declares it and <c>/</c>-separated, so the
/// same on every machine: a schema file, or for an operation of a service (<paramref name="Document"/>) its OpenAPI document as the
/// config file names it, which may be a URL.
/// </param>
/// <param name="Pointer">
/// The JSON Pointer into the file of the schema used (<c>/$defs/plan</c>), or null for the whole file; for an operation, its
/// responses (<c>/paths/~1plans~1{id}/get/responses</c>).
/// </param>
/// <param name="Files">
/// The SHA-256 of every schema file the declaration read, by path, as <see cref="IrColumnDeclaration.Files"/> gives them; for an
/// operation, every document it read, a URL by the URL.
/// </param>
/// <param name="Document">
/// The service it is an operation of (0.42), or null for an endpoint the config file declares (<c>endpoints</c>).
/// </param>
public sealed record IrEndpointDeclaration(string Method, string Address, string Schema, string? Pointer, EquatableMap<string, string> Files, IrServiceDocument? Document = null)
{
    /// <summary>The methods an endpoint may be declared for: those SQL Server sends that may have a body in reply.</summary>
    public static IReadOnlyList<string> Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    /// <summary>The endpoint as a claim names it (<see cref="IrOverride.Via"/>): its method, a space and its URL.</summary>
    public string Endpoint => $"{Method} {Address}";
}

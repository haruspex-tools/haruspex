namespace Haruspex.Ir;

/// <summary>
/// The service an endpoint is an operation of (0.42): the URL the config file names it at and its OpenAPI document, as the config
/// file names them, so that a reader can tell an operation of a document from an endpoint the config file declares, and a change of
/// either is a change to the document.
/// Why: docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md.
/// </summary>
/// <param name="Address">The service's URL, as the SQL calls it, its gateway's prefix included: each of the document's paths follows it.</param>
/// <param name="OpenApi">
/// The OpenAPI document as the config file names it: a file relative to the config file's folder, <c>/</c>-separated, or a URL.
/// </param>
public sealed record IrServiceDocument(string Address, string OpenApi);

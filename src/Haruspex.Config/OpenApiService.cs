using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Config;

/// <summary>
/// A service the config file names an OpenAPI document for (<c>services[]</c>), read into the endpoints it declares: one for each
/// operation of the document, its URL the service's followed by the operation's path, and its response the union of what every
/// status the document lists may hold as JSON. A status the document doesn't list, without a <c>default</c>, may hold any body (a
/// gateway's 401 or 429, a platform's 500), so the operation's response is then unknown unless the service declares what such a
/// status holds (<c>unlisted</c>). The document's <c>servers</c> are never read: the URL is the service's, as the SQL calls it
/// (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
/// </summary>
/// <param name="documents">The documents read, each once.</param>
/// <param name="files">The schema files read, which <see cref="DeclaredSchema"/> needs, though nothing it reads refers to one.</param>
/// <param name="problems">Where a problem with the document is reported.</param>
internal sealed class OpenApiService(OpenApiDocuments documents, SchemaFiles files, List<Diagnostic> problems)
{
    /// <summary>The methods an operation is read for, as the document writes them: those an endpoint may be declared for.</summary>
    private static readonly string[] Methods = ["get", "put", "post", "delete", "patch"];

    private readonly Dictionary<string, OpenApiDocument?> opened = new(StringComparer.Ordinal);

    /// <summary>The endpoints a service declares, each operation's; none when its document can't be read (reported).</summary>
    /// <param name="url">The service's URL, as the SQL calls it, without a <c>/</c> at its end.</param>
    /// <param name="documentKey">Its OpenAPI document: a full path or a URL.</param>
    /// <param name="unlisted">The JSON Schema of the body of a status the document doesn't list (a full path, then a pointer), or null.</param>
    /// <param name="at">Where the service is declared.</param>
    /// <param name="documentAt">Where its document is named.</param>
    /// <param name="urlAt">Where its URL is written.</param>
    public List<EndpointDeclaration> Read(string url, string documentKey, (string File, string Pointer, JsonLocation At)? unlisted, JsonLocation at, JsonLocation documentAt, JsonLocation urlAt)
    {
        var endpoints = new List<EndpointDeclaration>();
        if (Open(documentKey, documentAt, top: true) is not { } document)
            return endpoints;
        var root = (JsonObjectValue)document.Root;
        var dialect = Member(root, "jsonSchemaDialect") is { } d && !document.Is30 && d.Value is not JsonStringValue { Value: "https://json-schema.org/draft/2020-12/schema" }
            ? $"the document's jsonSchemaDialect is not JSON Schema 2020-12, which is the only one haruspex reads"
            : null;
        if (Member(root, "paths")?.Value is not JsonObjectValue paths)
            return endpoints;

        var warnings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths.Members)
        {
            if (!path.Name.StartsWith('/'))
                continue;
            var pathPointer = "/paths/" + Escape(path.Name);
            var pathUnknown = dialect ?? PathProblem(path.Name);
            var item = path.Value as JsonObjectValue;
            var itemDocument = document;
            if (item is not null && Member(item, "$ref")?.Value is JsonStringValue itemRef)
            {
                try
                {
                    var (target, targetDocument, _) = Schemas().Resolve(itemRef, document, pathPointer);
                    (item, itemDocument) = (target as JsonObjectValue, targetDocument);
                }
                catch (UntranslatableSchemaException e)
                {
                    pathUnknown ??= e.Message;
                }
            }

            if (item is null)
                continue;
            if (Member(item, "servers") is not null)
                pathUnknown ??= $"the path {path.Name} names servers of its own, so it may not be under {url}";
            foreach (var method in Methods)
            {
                if (Member(item, method)?.Value is not JsonObjectValue operation)
                    continue;
                var upper = method.ToUpperInvariant();
                var address = url + Named(path.Name);
                var pointer = pathPointer + "/" + method;
                var unknown = pathUnknown
                    ?? (Member(operation, "servers") is not null ? $"the operation names servers of its own, so it may not be under {url}" : null);
                var schemas = Schemas();

                // The path item may be another document's, which this operation reads too.
                schemas.Files.Add(itemDocument.Key);
                IrType content = new IrAnyJson();
                EquatableMap<string, IrObjectType> types = [];
                if (unknown is null)
                {
                    try
                    {
                        (content, types) = Response(operation, itemDocument, pointer + "/responses", schemas, unlisted, upper + " " + address, warnings);
                    }
                    catch (UntranslatableSchemaException e)
                    {
                        unknown = e.Message;
                    }
                }

                schemas.Files.Add(document.Key);
                var hashes = schemas.Files.ToEquatableMap(documents.Shown, documents.Sha256);
                var shown = documents.Shown(document.Key);
                var record = new IrEndpointDeclaration(upper, address, shown, pointer + "/responses", hashes, new IrServiceDocument(url, shown));
                endpoints.Add(new EndpointDeclaration(content, types, record, at, urlAt) { Unknown = unknown, Operation = true });
            }
        }

        foreach (var warning in warnings.Order(StringComparer.Ordinal))
            problems.Add(ConfigCodes.UncheckedKeyword.At(documentAt, warning));
        return endpoints;
    }

    /// <summary>
    /// The type of the body of every reply to an operation: the union of the JSON each status it lists may hold, with what
    /// <paramref name="unlisted"/> declares for any other status. Without <c>default</c> or <paramref name="unlisted"/>, a status it
    /// doesn't list may hold any body, so the response is unknown.
    /// </summary>
    private (IrType, EquatableMap<string, IrObjectType>) Response(JsonObjectValue operation, OpenApiDocument document, string pointer, OpenApiSchemas schemas, (string File, string Pointer, JsonLocation At)? unlisted, string key, HashSet<string> warnings)
    {
        if (Member(operation, "responses")?.Value is not JsonObjectValue responses || responses.Members.Count == 0)
            throw new UntranslatableSchemaException("the operation lists no responses");
        var bodies = new List<JsonValue>();
        var listed = new List<string>();
        var unsaid = new List<string>();
        foreach (var status in responses.Members)
        {
            if (status.Name.StartsWith("x-", StringComparison.Ordinal))
                continue;
            if (!IsStatus(status.Name))
                throw new UntranslatableSchemaException($"the operation lists a response for \"{status.Name}\", which is not a status, a range such as 4XX, or default");
            listed.Add(status.Name);
            var at = pointer + "/" + Escape(status.Name);
            var (response, responseDocument, responsePointer) = (status.Value, document, at);
            if (response is JsonObjectValue withRef && Member(withRef, "$ref")?.Value is JsonStringValue reference)
                (response, responseDocument, responsePointer) = schemas.Resolve(reference, document, at);
            if (response is not JsonObjectValue body)
                throw new UntranslatableSchemaException($"the response for {status.Name} is not an object");

            // A response without content says nothing of the body, unless HTTP says it has none: 1xx, 204, 205 and 304. Any other
            // is a status whose body only unlisted speaks for, as one the document doesn't list.
            if (Member(body, "content")?.Value is not JsonObjectValue { Members.Count: > 0 } content)
            {
                if (!HasNoBody(status.Name))
                    unsaid.Add(status.Name);
                continue;
            }

            // The server parses a JSON object or array whatever the Content-Type, so every media type's schema joins the union, and
            // the inference keeps only its objects and arrays; one without a schema may be any JSON.
            foreach (var media in content.Members)
            {
                var mediaAt = responsePointer + "/content/" + Escape(media.Name);
                var schema = media.Value is JsonObjectValue mediaObject ? Member(mediaObject, "schema") : null;
                var rewritten = schema is null
                    ? new JsonObjectValue([], media.Value.Line, media.Value.Column)
                    : schemas.Rewrite(schema.Value, responseDocument, mediaAt + "/schema");
                if (!bodies.Any(b => OpenApiSchemas.Same(b, rewritten)))
                    bodies.Add(rewritten);
            }
        }

        if (!listed.Contains("default") || unsaid.Count > 0)
        {
            if (unlisted is not var (file, filePointer, unlistedAt))
            {
                throw new UntranslatableSchemaException(unsaid.Count > 0
                    ? $"the document gives no content for {string.Join(", ", unsaid)}, which says nothing of the body a reply of {(unsaid.Count == 1 ? "that status" : "those statuses")} holds: give {(unsaid.Count == 1 ? "it" : "each")} content, or the service \"unlisted\", the JSON Schema of such a body"
                    : $"the document lists responses for {string.Join(", ", listed)} only and no default, so a reply of another status (a gateway's 401 or 429, a platform's 500) may hold any body: give the operation a default response, or the service \"unlisted\", the JSON Schema of such a body");
            }

            if (Open(file, unlistedAt, top: false, schemaFile: true) is not { } schemaDocument)
                throw new UntranslatableSchemaException($"the schema \"unlisted\" names can't be read");
            if (JsonPointer.Resolve(schemaDocument.Root, "", filePointer) is not var (unlistedSchema, _))
                throw new UntranslatableSchemaException($"\"unlisted\" points at \"{filePointer}\" in {documents.Shown(file)}, which names nothing");
            var rewritten = schemas.Rewrite(unlistedSchema, schemaDocument, filePointer);
            if (!bodies.Any(b => OpenApiSchemas.Same(b, rewritten)))
                bodies.Add(rewritten);
        }

        if (bodies.Count == 0)
            throw new UntranslatableSchemaException("the document gives no body for any status the operation lists");
        var union = bodies.Count == 1
            ? bodies[0]
            : new JsonObjectValue([new JsonMember("anyOf", new JsonArrayValue([.. bodies], operation.Line, operation.Column), operation.Line, operation.Column)], operation.Line, operation.Column);

        var found = new List<Diagnostic>();
        var objectTypes = new Dictionary<string, IrObjectType>(StringComparer.Ordinal);
        var translated = DeclaredSchema.ForColumn(new SchemaDocument(document.Key, union, ""), (union, ""), found, files, key, objectTypes).Response();
        if (found.FirstOrDefault(p => p.IsError) is { } error || translated is null)
            throw new UntranslatableSchemaException(found.FirstOrDefault(p => p.IsError)?.Message ?? "its schema can't be read");

        // Each warning once for the document: the place it is written is in the document, which may be long.
        foreach (var warning in found)
            warnings.Add($"{documents.Shown(document.Key)}: \"{Keyword(warning)}\" {warning.Message}");
        return (translated, objectTypes.ToEquatableMap(t => t.Key, t => t.Value));
    }

    /// <summary>The keyword a warning of <see cref="DeclaredSchema"/> is about: the last key of the place it names.</summary>
    private static string Keyword(Diagnostic warning) =>
        warning.At is JsonLocation { Path: var path } && path.LastIndexOf('.') is var dot and >= 0 ? path[(dot + 1)..] : (warning.At as JsonLocation)?.Path ?? "";

    private OpenApiSchemas Schemas() => new(documents, (key, at, is30) => Open(key, at, top: false, inherits30: is30));

    /// <summary>
    /// A document, read once: the service's (<paramref name="top"/>), which must be OpenAPI 3.0 or 3.1, or one a reference reaches,
    /// read in the version it declares, or else in the version of the document that refers to it, as OpenAPI reads a schema it
    /// refers to; a schema file <c>unlisted</c> names is JSON Schema 2020-12.
    /// </summary>
    private OpenApiDocument? Open(string key, DiagnosticLocation at, bool top, bool schemaFile = false, bool inherits30 = false)
    {
        var cacheKey = (inherits30 ? "3.0 " : "") + key;
        if (opened.TryGetValue(cacheKey, out var known))
            return known;
        OpenApiDocument? document = null;
        if (documents.Load(key, at, mayBeYaml: !schemaFile) is { } root)
        {
            var version = root is JsonObjectValue obj ? Member(obj, "openapi")?.Value as JsonStringValue : null;
            var swagger = root is JsonObjectValue o2 && Member(o2, "swagger") is not null;
            if (version is { Value: var v } && (v.StartsWith("3.0.", StringComparison.Ordinal) || v.StartsWith("3.1.", StringComparison.Ordinal)) && !schemaFile)
                document = new OpenApiDocument(key, root, v.StartsWith("3.0.", StringComparison.Ordinal));
            else if (top && swagger)
                problems.Add(ConfigCodes.NotOpenApi.At(at, $"{documents.Shown(key)} is Swagger 2.0, which haruspex doesn't read: convert it to OpenAPI 3.0 or 3.1, which the tools that write Swagger also write."));
            else if (top)
                problems.Add(ConfigCodes.NotOpenApi.At(at, $"{documents.Shown(key)} is not an OpenAPI 3.0 or 3.1 document: its \"openapi\" must be 3.0.x or 3.1.x."));
            else
                document = new OpenApiDocument(key, root, Is30: inherits30 && !schemaFile);
        }

        opened[cacheKey] = document;
        return document;
    }

    /// <summary>Why an operation's path can't be matched; null when it can: no query, no fragment, and each <c>{name}</c> whole.</summary>
    private static string? PathProblem(string path) =>
        path.IndexOfAny(['?', '#']) >= 0 ? $"the path {path} holds a query or a fragment, which an OpenAPI path never does"
        : path.Count(c => c == '{') != path.Count(c => c == '}') ? $"the path {path} has a {{ without its }}"
        : null;

    /// <summary>A path whose names are written as <c>endpoints</c> writes one: letters, digits and underscores, any other character an underscore.</summary>
    private static string Named(string path)
    {
        var text = new System.Text.StringBuilder(path.Length);
        var inside = false;
        foreach (var c in path)
        {
            inside = c == '{' || (inside && c != '}');
            text.Append(inside && c != '{' && !char.IsAsciiLetterOrDigit(c) && c != '_' ? '_' : c);
        }

        return text.ToString();
    }

    /// <summary>Whether a response's key is a status: three digits, a range (<c>2XX</c>), or <c>default</c>.</summary>
    private static bool IsStatus(string key) =>
        key == "default"
        || (key.Length == 3 && key[0] is >= '1' and <= '5'
            && ((char.IsAsciiDigit(key[1]) && char.IsAsciiDigit(key[2])) || (key[1] is 'X' or 'x' && key[2] is 'X' or 'x')));

    /// <summary>Whether HTTP gives a reply of a status no body: 1xx, 204, 205 and 304.</summary>
    private static bool HasNoBody(string status) =>
        status is "204" or "205" or "304" || (status.Length == 3 && status[0] == '1');

    private static JsonMember? Member(JsonObjectValue value, string name) => value.Members.LastOrDefault(m => m.Name == name);

    private static string Escape(string token) =>
        token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}

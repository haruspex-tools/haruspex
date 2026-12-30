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

    /// <summary>Every method OpenAPI gives a path item an operation for.</summary>
    private static readonly string[] AllMethods = [.. Methods, "options", "head", "trace"];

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
        if (Member(root, "paths")?.Value is not JsonObjectValue paths)
            return endpoints;

        var warnings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths.Members)
        {
            if (path.Name.StartsWith("x-", StringComparison.Ordinal))
                continue;
            var pathPointer = "/paths/" + Escape(path.Name);
            var pathUnread = PathProblem(path.Name);
            var address = url + (pathUnread is null ? Named(path.Name) : path.Name.StartsWith('/') ? path.Name : "/" + path.Name);
            var (items, itemUnknown) = IsAnyPath(path.Name) ? ([], pathUnread) : PathItems(path.Value, document, pathPointer, path.Name);
            var pathUnknown = pathUnread ?? itemUnknown
                ?? (items.Any(i => Member(i.Item, "servers") is not null) ? $"the path {path.Name} names servers of its own, so it may not be under {url}" : null);
            foreach (var method in Methods)
            {
                // An operation the document may have, and haruspex can't read, is kept as unknown: left out, a call of it would take
                // the response of another path that matches.
                var given = items.Where(i => Member(i.Item, method) is not null).ToList();
                var miswritten = items.SelectMany(i => i.Item.Members).Select(m => m.Name).FirstOrDefault(n => n != method && string.Equals(n, method, StringComparison.OrdinalIgnoreCase));
                if (given.Count == 0 && itemUnknown is null && miswritten is null)
                    continue;
                var upper = method.ToUpperInvariant();
                var pointer = pathPointer + "/" + method;
                var schemas = Schemas();

                // The path item may be another document's, which this operation reads too.
                foreach (var (_, itemDocument) in items)
                    schemas.Files.Add(itemDocument.Key);
                IrType content = new IrAnyJson();
                EquatableMap<string, IrObjectType> types = [];
                var unknown = pathUnknown ?? (miswritten is null ? null : $"the path {path.Name} gives {miswritten}, which OpenAPI writes {method}");
                if (unknown is null && given.Count > 1)
                    unknown = $"the path {path.Name} gives {method} beside its $ref and in what that names, and OpenAPI doesn't say which of the two holds";
                if (unknown is null)
                {
                    var (item, itemDocument) = given[0];
                    try
                    {
                        if (Member(item, method) is not { Value: JsonObjectValue operation })
                            throw new UntranslatableSchemaException($"the path {path.Name} gives {method} a value that is no operation");
                        if (Member(operation, "servers") is not null)
                            throw new UntranslatableSchemaException($"the operation names servers of its own, so it may not be under {url}");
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
                endpoints.Add(new EndpointDeclaration(content, types, record, at, urlAt) { Unknown = unknown, Operation = true, PathUnread = pathUnread is not null, AnyPath = IsAnyPath(path.Name) });
            }
        }

        foreach (var warning in warnings.Order(StringComparer.Ordinal))
            problems.Add(ConfigCodes.UncheckedKeyword.At(documentAt, warning));
        return endpoints;
    }

    /// <summary>
    /// A path's item and each one its <c>$ref</c>s lead to, with the document each is in, since OpenAPI lets an item hold a <c>$ref</c> and operations
    /// beside it; or none, and why the path may have any operation: an item that is no object, a reference that can't be followed, or items
    /// that give no operation, which OpenAPI has an item do where its operations are withheld from the reader.
    /// </summary>
    private (List<(JsonObjectValue Item, OpenApiDocument Document)> Items, string? Unknown) PathItems(JsonValue value, OpenApiDocument document, string pointer, string path)
    {
        var items = new List<(JsonObjectValue Item, OpenApiDocument Document)>();
        var seen = new HashSet<(string, string)>();
        while (true)
        {
            if (!seen.Add((document.Key, pointer)))
                return ([], $"the path {path} refers to an item that refers to itself");
            if (value is not JsonObjectValue item)
                return ([], $"the path {path} has an item that is not an object");
            items.Add((item, document));
            if (Member(item, "$ref") is not { } reference)
                break;
            if (reference.Value is not JsonStringValue text)
                return ([], $"the path {path} has a $ref that is not a reference");
            try
            {
                (value, document, pointer) = Schemas().Resolve(text, document, pointer);
            }
            catch (UntranslatableSchemaException e)
            {
                return ([], e.Message);
            }
        }

        return items.Any(i => AllMethods.Any(m => Member(i.Item, m) is not null))
            ? (items, null)
            : ([], $"the path {path} gives no operation, which OpenAPI has it do where its operations are withheld");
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
            var seen = new HashSet<(string, string)>();
            while (response is JsonObjectValue withRef && Member(withRef, "$ref") is { } reference)
            {
                if (!seen.Add((responseDocument.Key, responsePointer)))
                    throw new UntranslatableSchemaException($"the response for {status.Name} refers to one that refers to itself");
                if (reference.Value is not JsonStringValue text)
                    throw new UntranslatableSchemaException($"the response for {status.Name} has a $ref that is not a reference");
                (response, responseDocument, responsePointer) = schemas.Resolve(text, responseDocument, responsePointer);
            }

            if (response is not JsonObjectValue body)
                throw new UntranslatableSchemaException($"the response for {status.Name} is not an object");

            // A response without content says nothing of the body, unless HTTP says it has none: 1xx, 204, 205 and 304. Any other
            // is a status whose body only unlisted speaks for, as one the document doesn't list.
            var given = Member(body, "content")?.Value;
            if (given is not (null or JsonObjectValue))
                throw new UntranslatableSchemaException($"the response for {status.Name} has a content that is not an object");
            if (given is not JsonObjectValue { Members.Count: > 0 } content)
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
            var rewritten = schemas.Rewrite(unlistedSchema, schemaDocument, Uri.UnescapeDataString(filePointer));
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

    private OpenApiSchemas Schemas() => new(documents, (key, at, from) => Open(key, at, top: false, from: from));

    /// <summary>
    /// A document, read once: the service's (<paramref name="top"/>), which must be OpenAPI 3.0 or 3.1, or one a reference reaches,
    /// read in the version it declares, or else in the version of the document that refers to it, as OpenAPI reads a schema it
    /// refers to; a schema file <c>unlisted</c> names is read by the draft its <c>$schema</c> names.
    /// </summary>
    private OpenApiDocument? Open(string key, DiagnosticLocation at, bool top, bool schemaFile = false, OpenApiDocument? from = null)
    {
        var inherits30 = from is { Is30: true };
        var isSchemaFile = schemaFile || from is { IsSchemaFile: true };
        var cacheKey = (inherits30 ? "3.0 " : isSchemaFile ? "schema " : "") + key;
        if (opened.TryGetValue(cacheKey, out var known))
            return known;
        OpenApiDocument? document = null;
        if (documents.Load(key, at, mayBeYaml: !schemaFile) is { } root)
        {
            var version = root is JsonObjectValue obj ? Member(obj, "openapi")?.Value as JsonStringValue : null;
            var swagger = root is JsonObjectValue o2 && Member(o2, "swagger") is not null;
            if (version is { Value: var v } && (v.StartsWith("3.0.", StringComparison.Ordinal) || v.StartsWith("3.1.", StringComparison.Ordinal)) && !schemaFile)
            {
                document = new OpenApiDocument(key, root, v.StartsWith("3.0.", StringComparison.Ordinal)) { DialectProblem = OpenApiDocument.Problem(Member((JsonObjectValue)root, "jsonSchemaDialect"), documents.Shown(key)) };
            }
            else if (top && swagger)
            {
                problems.Add(ConfigCodes.NotOpenApi.At(at, $"{documents.Shown(key)} is Swagger 2.0, which haruspex doesn't read: convert it to OpenAPI 3.0 or 3.1, which the tools that write Swagger also write."));
            }
            else if (top)
            {
                problems.Add(ConfigCodes.NotOpenApi.At(at, $"{documents.Shown(key)} is not an OpenAPI 3.0 or 3.1 document: its \"openapi\" must be 3.0.x or 3.1.x."));
            }
            else
            {
                document = new OpenApiDocument(key, root, Is30: inherits30 && !schemaFile)
                {
                    DialectProblem = root is JsonObjectValue schema && !isSchemaFile ? OpenApiDocument.Problem(Member(schema, "$schema"), documents.Shown(key)) : null,
                    IsSchemaFile = isSchemaFile,
                };
            }
        }

        opened[cacheKey] = document;
        return document;
    }

    /// <summary>
    /// Why it isn't known which URLs a path stands for; null when it is: it starts with <c>/</c>, holds no query and no fragment, and
    /// each <c>{name}</c> is whole and stands apart from the next. The inference matches any URL such a path may stand for.
    /// </summary>
    private static string? PathProblem(string path)
    {
        if (path == "$ref")
            return "the document's paths have a $ref, which OpenAPI doesn't give them, so there may be any path in what it names";
        if (IsWholeUrl(path))
            return $"the path {path} is a whole URL, where OpenAPI has what follows the service's";
        if (HoldsDotSegment(path))
            return $"the path {path} holds a . or .. segment, which is resolved before a request is sent";
        if (!path.StartsWith('/'))
            return $"the path {path} doesn't start with a /, as OpenAPI has every path do";
        if (path.AsSpan().IndexOfAny('?', '#') >= 0)
            return $"the path {path} holds a query or a fragment, which an OpenAPI path never does";
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '}')
                return $"the path {path} has a }} without its {{";
            if (path[i] != '{')
                continue;
            var end = path.AsSpan(i + 1).IndexOfAny('{', '}', '/') is var length and >= 0 ? i + 1 + length : path.Length;
            if (end == path.Length || path[end] != '}')
                return $"the path {path} has a {{ without its }}";
            if (end == i + 1)
                return $"the path {path} has a {{}} without a name";
            if (end + 1 < path.Length && path[end + 1] == '{')
                return $"the path {path} has two names side by side, so where one ends is not said";
            i = end;
        }

        return null;
    }

    /// <summary>Whether a path that <see cref="PathProblem"/> gives a problem of may stand for any path of the service.</summary>
    private static bool IsAnyPath(string path) => path == "$ref" || IsWholeUrl(path) || HoldsDotSegment(path);

    private static bool IsWholeUrl(string path) => !path.StartsWith('/') && path.Contains("://", StringComparison.Ordinal);

    private static bool HoldsDotSegment(string path) => path.Split('/', '?', '#').Any(s => s is "." or "..");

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

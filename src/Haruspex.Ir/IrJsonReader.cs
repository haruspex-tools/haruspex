using System.Globalization;
using System.Text.Json;
using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// Reads an IR file into an <see cref="IrDocument"/>: the inverse of <see cref="IrJsonWriter"/>, so that what a consumer of
/// the file gets is what haruspex inferred. Reading what the writer wrote and writing it again gives the same bytes, and the
/// document read equals the one written; the tests hold every fixture and both public corpora to that round trip.
/// </summary>
/// <remarks>
/// <para>
/// The reader is as strict as the format is closed. It refuses, with an <see cref="IrFormatException"/> that names the path
/// in the document: text that is not JSON; a version other than those in <see cref="IrDocument.ReadableVersions"/>; a property missing,
/// of the wrong type, unknown or given twice; a name outside its vocabulary; a negative count; a flag that disagrees with
/// its reasons (<c>nullable</c> without <c>nullableBecause</c>); and a reference that names no type. It supplies no default: a
/// property is either in the file or, where the format lets the writer leave it out, absent with the meaning the format gives
/// that.
/// </para>
/// <para>
/// A version it doesn't read is refused before anything else, rather than read with its differences guessed at: a file from
/// another version is written again from its source, not migrated. It reads <see cref="IrDocument.ResetVersion"/> and
/// <see cref="IrDocument.CurrentVersion"/> (<see cref="IrDocument.ReadableVersions"/>), and holds a document's label to what it
/// holds (<see cref="IrDocument.Version"/>); every other rule here holds of every document it reads, whatever its label.
/// Why: docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md, docs/decisions/0166-a-side-may-say-optional.md.
/// </para>
/// </remarks>
public static class IrJsonReader
{
    /// <summary>The deepest nesting read, as deep as the writer's own limit, so that every file the writer writes is read.</summary>
    private const int MaxDepth = 1000;

    /// <summary>The document an IR file holds.</summary>
    /// <param name="json">The file's text.</param>
    /// <exception cref="IrFormatException">The text is not an IR document of this version; the message says where and why.</exception>
    public static IrDocument Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
        }
        catch (JsonException e)
        {
            // The parser counts lines and bytes from 0; a person counts from 1.
            var where = e.LineNumber is { } line && e.BytePositionInLine is { } position
                ? $" at line {(line + 1).ToString(CultureInfo.InvariantCulture)}, byte {(position + 1).ToString(CultureInfo.InvariantCulture)}"
                : "";
            throw new IrFormatException(e.Path ?? "$", $"is not JSON{where}: {e.Message}", e);
        }

        using (parsed)
        {
            var document = Document(IrJsonObject.At(parsed.RootElement, "$"), out var folds);
            RequireNamedOnce(document);
            RequireReferencesResolve(document);
            RequireUnnamedInRows(document);
            RequireTableTypesResolve(document);
            RequireUserTypesResolve(document);
            RequireFoldsNamed(document, folds);
            return document;
        }
    }

    /// <summary>
    /// What is looked up by its name is named once: an object by its id, a type's field and an object's parameter by their names.
    /// Every program that compares, fits or combines documents finds an object by its id and a field by its name, so a document
    /// that gave two would be read as whichever it found, and haruspex's own would stop with an error of its own rather than the
    /// file's. JSON Schema can't say this: it can't compare one item's property with another's.
    /// </summary>
    /// <summary>
    /// A column without a name (0.44) is a column of a rowset's row and of nothing else: the row type a rowset result's array, or
    /// each array of its union, holds. SQL Server refuses one wherever a name is needed (a JSON key, a derived table's column), so
    /// it is never anywhere else. Why: docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
    /// </summary>
    private static void RequireUnnamedInRows(IrDocument document)
    {
        var rows = document.Objects
            .SelectMany(o => o.Results ?? [])
            .Where(r => r.Encoding == IrEncoding.Rowset)
            .SelectMany(r => r.Type is IrUnion union ? union.Variants : [r.Type])
            .Select(t => t is IrArray { Items: IrRef row } ? row.Name : null)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (name, type) in IrDocumentOrder.Types(document))
        {
            var unnamed = type.Fields.Select((f, i) => (f, i)).FirstOrDefault(p => p.f.Unnamed);
            if (unnamed.f is not null && !rows.Contains(name))
                throw new IrFormatException($"$.types{IrPath.Key(name)}.fields[{unnamed.i}].unnamed", "is given in a type that is no rowset's row: only a result column may have no name.");
        }
    }

    private static void RequireNamedOnce(IrDocument document)
    {
        if (Twice(document.Objects, o => o.Id) is { } obj)
            throw new IrFormatException($"$.objects[{obj}].id", $"is \"{document.Objects[obj].Id}\", an id an earlier object has: each object's id is its own.");
        foreach (var (o, i) in document.Objects.Select((o, i) => (o, i)))
        {
            if (Twice(o.Parameters, p => p.Name) is { } parameter)
                throw new IrFormatException($"$.objects[{i}].parameters[{parameter}].name", $"is \"{o.Parameters[parameter].Name}\", the name of an earlier parameter: each parameter's name is its own.");
        }

        foreach (var (name, type) in document.Types)
        {
            if (Twice(type.Fields, f => f.Name) is { } field)
                throw new IrFormatException($"$.types{IrPath.Key(name)}.fields[{field}].name", $"is \"{type.Fields[field].Name}\", the name of an earlier field: a type's fields are named apart.");
        }

        // The position of the first item whose key an earlier item has, or null.
        // A column without a name has no key, and is found by its place (IrPathColumn).
        static int? Twice<T>(IReadOnlyList<T> items, Func<T, string?> key)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < items.Count; i++)
            {
                if (key(items[i]) is { } named && !seen.Add(named))
                    return i;
            }

            return null;
        }
    }

    /// <summary>
    /// Every reference names a type in <c>types</c>: a dangling one would leave a reader with a value of no type at all. JSON
    /// Schema can't say this (it can't compare a value with a key elsewhere in the document), so the reader does. The references
    /// are found in the document read, not by searching the file for a key named <c>ref</c>: a map keyed by data, such as a
    /// declaration's <c>files</c>, may have a key of that name.
    /// </summary>
    private static void RequireReferencesResolve(IrDocument document)
    {
        foreach (var (path, reference) in IrDocumentScalars.References(document))
        {
            if (!document.Types.ContainsKey(reference.Name))
                throw new IrFormatException(path + ".ref", $"is \"{reference.Name}\", which names no type in $.types.");
        }
    }

    /// <summary>
    /// The version a file says it is (<c>irVersion</c>), read without the rest of it, so that a program can tell a file of another
    /// version from one that is broken before it reads either. Null when the text isn't JSON, its root isn't an object, or it has
    /// no <c>irVersion</c> that is a string of text.
    /// </summary>
    /// <param name="json">The file's text.</param>
    public static string? VersionOf(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
            return parsed.RootElement.ValueKind == JsonValueKind.Object
                && parsed.RootElement.TryGetProperty("irVersion", out var version)
                && version.ValueKind == JsonValueKind.String
                    ? version.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            // A key or the version that escapes half of a surrogate pair alone: not text, so no version; Read says where.
            return null;
        }
    }

    private static IrDocument Document(IrJsonObject json, out EquatableMap<string, IrFold> folds)
    {
        // The version first: a file of another version may differ anywhere, so nothing else in it is read.
        var version = json.Optional("irVersion") is { } found
            ? IrJsonObject.AsString(found, json.PathOf("irVersion"))
            : throw new IrFormatException(json.PathOf("irVersion"), "is missing, so this is not a haruspex IR file.");
        if (!IrDocument.ReadableVersions.Contains(version, StringComparer.Ordinal))
        {
            throw new IrFormatException(
                json.PathOf("irVersion"),
                $"is \"{version}\", and this reader reads IR {IrDocument.ResetVersion}, {IrDocument.OptionalSideVersion}, {IrDocument.UserTypesVersion} and {IrDocument.CurrentVersion} only. Write the file again from its source with haruspex generate, which writes one of them.");
        }

        var source = json.Object("source");
        var baseline = source.OptionalObject("baseline");
        var tableTypes = OptionalDefinitions(json, "tableTypes");
        var collections = OptionalDefinitions(json, "xmlSchemaCollections");
        var clrTypes = OptionalDefinitions(json, "clrTypes");
        var assemblies = OptionalDefinitions(json, "assemblies");

        // The folds before the types, since a canonical value set holds its fold, found by the name the set gives.
        folds = Folds(json.Object("folds"));

        // A copy, since a lambda can't use an out parameter.
        var table = folds;
        var document = new IrDocument(
            DocumentSource(source) with { Baseline = baseline is null ? null : Baseline(baseline) },
            [.. json.Array("objects").Select(o => Object(IrJsonObject.At(o.Item, o.Path), table))],
            Types(json.Object("types"), table),
            [.. json.Array("unknowns").Select(u => Unknown(IrJsonObject.At(u.Item, u.Path)))])
        {
            Overrides = [.. json.Array("overrides").Select(o => Override(IrJsonObject.At(o.Item, o.Path)))],
            TableTypes = tableTypes is null ? [] : TableTypes(tableTypes, table),
            XmlSchemaCollections = collections is null ? [] : Definitions(collections, XmlSchemaCollection),
            ClrTypes = clrTypes is null ? [] : Definitions(clrTypes, ClrType),
            Assemblies = assemblies is null ? [] : Definitions(assemblies, Assembly),
            Declarations = Declarations(json),
        };
        source.End();
        json.End();
        if (baseline is null)
            OneDatabase(document);
        RequireDeclarationsNamed(document);

        // A document that names its baseline's writer names its own: a reader told whose claims one side holds and not the
        // other's couldn't tell which build to trust (IrJsonWriter refuses to write one).
        if (document.Source.WrittenBy is null && document.Source.Baseline?.WrittenBy is not null)
            throw new IrFormatException("$.source.writtenBy", "is missing, but the baseline names the build that wrote it: a document that names its baseline's writer names its own.");
        if (IrDocumentReasons.Of(document).FirstOrDefault(r => r.Reason.Rule == IrNullRule.NullAccepted) is { Path: { } elsewhere })
            throw new IrFormatException(elsewhere + ".rule", $"is \"{IrWireNames.Of(IrNullRule.NullAccepted)}\", a reason only a parameter is given.");
        AsLabelled(document, version);
        return document;
    }

    /// <summary>
    /// Every fold in the file's table is one a canonical value set names: the writer writes exactly those
    /// (<see cref="IrDocumentFolds"/>), so a file with another wouldn't be written back as it was read.
    /// </summary>
    private static void RequireFoldsNamed(IrDocument document, EquatableMap<string, IrFold> folds)
    {
        var named = IrDocumentFolds.Of(document);
        foreach (var name in folds.Keys.Order(StringComparer.Ordinal).Where(n => !named.ContainsKey(n)))
            throw new IrFormatException("$.folds" + IrPath.Key(name), "is named by no canonical value set: folds holds exactly the folds the sets name.");
    }

    /// <summary>
    /// A map of definitions the format leaves out when it holds none; null when it is left out. An empty one is refused: the writer
    /// leaves it out, so there is one way to say "none".
    /// </summary>
    private static IrJsonObject? OptionalDefinitions(IrJsonObject json, string map)
    {
        var found = json.OptionalObject(map);
        return found is null || found.Names.Any() ? found : throw new IrFormatException(json.PathOf(map), "is empty: a document that holds no such definition leaves it out.");
    }

    /// <summary>
    /// Refuses a label that says more or less than the document (decisions 0024 and 0162: labelled by content): a parameter's inferred
    /// content, or why it isn't inferred, a whole number or a reason a key may not be usable, in a document labelled before 0.49, by
    /// its path, and a document labelled 0.49 that holds none, by its label's; the definition of a user's type in a document labelled 0.46 or 0.47, by its map's path, and a document
    /// labelled 0.48 that holds none, by its label's; a side that says <c>optional</c> in a document labelled 0.46, by the side's path,
    /// and a document labelled 0.47 in which no side does, by its label's. Why: docs/decisions/0166-a-side-may-say-optional.md,
    /// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md and
    /// docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md and
    /// docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md and
    /// docs/decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md.
    /// </summary>
    private static void AsLabelled(IrDocument document, string version)
    {
        if (version == document.Version)
            return;

        // What 0.49 added first: a document holding it is labelled 0.49 whatever else it holds. A reason of a rule it added is
        // refused by its rule's path, and an unknown whose SQL the database refuses by its reason's.
        if (IrDocument.FirstNewNullRule(document) is var (path, rule) && version != IrDocument.CurrentVersion)
            throw new IrFormatException(path, $"is \"{IrWireNames.Of(rule)}\", which a document holds only labelled {IrDocument.CurrentVersion}, and this one is labelled {version}.");
        if (IrDocument.FirstRefused(document) is { } refused && version != IrDocument.CurrentVersion)
            throw new IrFormatException(refused, $"is \"{IrWireNames.Of(IrUnknownReason.Refused)}\", which a document holds only labelled {IrDocument.CurrentVersion}, and this one is labelled {version}.");
        if (IrDocument.FirstInferredContent(document) is { } inferred)
            throw new IrFormatException(inferred, $"is given, which a document holds only labelled {IrDocument.CurrentVersion}, and this one is labelled {version}.");
        if (version == IrDocument.CurrentVersion)
        {
            throw new IrFormatException(
                "$.irVersion",
                $"is \"{version}\", which labels a document in which a parameter has inferred content or says why it hasn't, a number is whole or has a step, a table type's column is JSON text, a value may be null for a key it can't use, a value or a result is unknown because the database refuses its SQL, or a source's compatibility level is declared, its collation is given or something is assumed of it, and in this one none does. One in which none does is labelled {document.Version}.");
        }

        if (document.HoldsUserTypeDefinitions)
        {
            var map = document.XmlSchemaCollections.Count > 0 ? "xmlSchemaCollections" : document.ClrTypes.Count > 0 ? "clrTypes" : "assemblies";
            throw new IrFormatException("$." + map, $"is given, which a document holds only labelled {IrDocument.UserTypesVersion} or later, and this one is labelled {version}.");
        }

        if (version == IrDocument.UserTypesVersion)
        {
            throw new IrFormatException(
                "$.irVersion",
                $"is \"{version}\", which labels a document holding the definition of an xml schema collection, a CLR type or an assembly, and this one holds none. One that holds none is labelled {document.Version}.");
        }

        if (IrDocument.FirstOptionalSide(document) is { } side)
            throw new IrFormatException(side, $"is \"optional\", which a side says only in a document labelled {IrDocument.OptionalSideVersion} or later, and this one is labelled {version}.");
        throw new IrFormatException(
            "$.irVersion",
            $"is \"{version}\", which labels a document in which a field's side says \"optional\", and in this one none does. One in which none does is labelled {IrDocument.ResetVersion}.");
    }

    /// <summary>
    /// What the document declares JSON to be, under <c>declarations</c>; nothing when the file leaves it out. An empty object is
    /// refused, as each empty list in it is: the writer leaves them out, so there is one way to say "none".
    /// </summary>
    private static IrDeclarations Declarations(IrJsonObject json)
    {
        if (json.OptionalObject("declarations") is not { } found)
            return new();
        var declarations = new IrDeclarations
        {
            Columns = Columns(found),
            Endpoints = Endpoints(found),
            Parameters = Parameters(found),
            Functions = Functions(found),
        };
        found.End();
        return declarations.IsEmpty ? throw new IrFormatException(json.PathOf("declarations"), "is empty: a document that declares nothing leaves it out.") : declarations;
    }

    /// <summary>
    /// The columns declared to hold JSON of a schema (0.28); none when the file leaves <c>columns</c> out. An empty array is
    /// refused: the writer leaves it out, so there is one way to say "none". Each column is declared once.
    /// </summary>
    private static EquatableArray<IrColumnDeclaration> Columns(IrJsonObject json)
    {
        if (json.Optional("columns") is null)
            return [];
        var columns = new List<IrColumnDeclaration>();
        foreach (var (item, path) in json.Array("columns"))
        {
            var entry = IrJsonObject.At(item, path);
            var files = entry.Object("files");
            var column = new IrColumnDeclaration(entry.String("column"), entry.String("schema"), entry.OptionalString("pointer"), files.Names.ToList().ToEquatableMap(name => name, files.Sha256));
            files.End();
            entry.End();
            if (!column.Files.ContainsKey(column.Schema))
                throw new IrFormatException(entry.PathOf("files"), $"has no hash of \"{column.Schema}\", the schema file itself: it lists every file the declaration read.");
            if (columns.Any(c => c.Column == column.Column))
                throw new IrFormatException(entry.PathOf("column"), $"is \"{column.Column}\", declared twice: a column is declared once.");
            columns.Add(column);
        }

        return columns.Count > 0 ? [.. columns] : throw new IrFormatException(json.PathOf("columns"), "is empty: a document that declares no column leaves it out.");
    }

    /// <summary>An endpoint's HTTP method, one of those the format lists (<see cref="IrEndpointDeclaration.Methods"/>).</summary>
    private static string Method(IrJsonObject json)
    {
        var method = json.String("method");
        return IrEndpointDeclaration.Methods.Contains(method, StringComparer.Ordinal)
            ? method
            : throw new IrFormatException(json.PathOf("method"), $"is \"{method}\", which is not a method an endpoint is declared for: {string.Join(", ", IrEndpointDeclaration.Methods)}.");
    }

    /// <summary>
    /// The external REST endpoints declared to send a response of a schema (0.36); none when the file leaves <c>endpoints</c> out. An
    /// empty array is refused: the writer leaves it out, so there is one way to say "none". Each endpoint is declared once.
    /// </summary>
    private static EquatableArray<IrEndpointDeclaration> Endpoints(IrJsonObject json)
    {
        if (json.Optional("endpoints") is null)
            return [];
        var endpoints = new List<IrEndpointDeclaration>();
        foreach (var (item, path) in json.Array("endpoints"))
        {
            var entry = IrJsonObject.At(item, path);
            var files = entry.Object("files");
            var endpoint = new IrEndpointDeclaration(Method(entry), entry.String("url"), entry.String("schema"), entry.OptionalString("pointer"), files.Names.ToList().ToEquatableMap(name => name, files.Sha256));
            files.End();
            if (entry.Optional("document") is not null)
            {
                var service = entry.Object("document");
                var named = new IrServiceDocument(service.String("url"), service.String("openapi"));
                service.End();
                if (named.OpenApi != endpoint.Schema)
                    throw new IrFormatException(entry.PathOf("schema"), $"is \"{endpoint.Schema}\", but an operation's schema is its document, \"{named.OpenApi}\".");
                endpoint = endpoint with { Document = named };
            }

            entry.End();
            if (!endpoint.Files.ContainsKey(endpoint.Schema))
                throw new IrFormatException(entry.PathOf("files"), $"has no hash of \"{endpoint.Schema}\", the schema file itself: it lists every file the declaration read.");
            if (endpoints.Any(e => e.Endpoint == endpoint.Endpoint))
                throw new IrFormatException(entry.PathOf("url"), $"declares {endpoint.Endpoint} twice: an endpoint is declared once.");
            endpoints.Add(endpoint);
        }

        return endpoints.Count > 0 ? [.. endpoints] : throw new IrFormatException(json.PathOf("endpoints"), "is empty: a document that declares no endpoint leaves it out.");
    }

    /// <summary>
    /// The procedures' and functions' parameters declared to hold JSON of a schema (0.37); none when the file leaves
    /// <c>parameters</c> out. An empty array is refused: the writer leaves it out, so there is one way to say "none". Each parameter
    /// is declared once.
    /// </summary>
    private static EquatableArray<IrParameterDeclaration> Parameters(IrJsonObject json)
    {
        if (json.Optional("parameters") is null)
            return [];
        var parameters = new List<IrParameterDeclaration>();
        foreach (var (item, path) in json.Array("parameters"))
        {
            var entry = IrJsonObject.At(item, path);
            var files = entry.Object("files");
            var parameter = new IrParameterDeclaration(entry.String("parameter"), entry.String("schema"), entry.OptionalString("pointer"), files.Names.ToList().ToEquatableMap(name => name, files.Sha256));
            files.End();
            entry.End();
            if (!parameter.Files.ContainsKey(parameter.Schema))
                throw new IrFormatException(entry.PathOf("files"), $"has no hash of \"{parameter.Schema}\", the schema file itself: it lists every file the declaration read.");
            if (parameters.Any(p => p.Parameter == parameter.Parameter))
                throw new IrFormatException(entry.PathOf("parameter"), $"declares {parameter.Parameter} twice: a parameter is declared once.");
            parameters.Add(parameter);
        }

        return parameters.Count > 0 ? [.. parameters] : throw new IrFormatException(json.PathOf("parameters"), "is empty: a document that declares no parameter leaves it out.");
    }

    /// <summary>
    /// The CLR functions' values and table functions' columns declared to return JSON of a schema (0.40); none when the file leaves
    /// <c>functions</c> out. An empty array is refused: the writer leaves it out, so there is one way to say "none". Each is
    /// declared once.
    /// </summary>
    private static EquatableArray<IrFunctionDeclaration> Functions(IrJsonObject json)
    {
        if (json.Optional("functions") is null)
            return [];
        var functions = new List<IrFunctionDeclaration>();
        foreach (var (item, path) in json.Array("functions"))
        {
            var entry = IrJsonObject.At(item, path);
            var files = entry.Object("files");
            var function = new IrFunctionDeclaration(entry.String("function"), entry.OptionalString("column"), entry.String("schema"), entry.OptionalString("pointer"), files.Names.ToList().ToEquatableMap(name => name, files.Sha256));
            files.End();
            entry.End();
            if (!function.Files.ContainsKey(function.Schema))
                throw new IrFormatException(entry.PathOf("files"), $"has no hash of \"{function.Schema}\", the schema file itself: it lists every file the declaration read.");
            if (functions.Any(f => f.Function == function.Function && f.Column == function.Column))
                throw new IrFormatException(entry.PathOf("function"), $"declares {function.Declared} twice: a function's value or column is declared once.");
            functions.Add(function);
        }

        return functions.Count > 0 ? [.. functions] : throw new IrFormatException(json.PathOf("functions"), "is empty: a document that declares no function leaves it out.");
    }

    /// <summary>
    /// Each claim that an object reads a declared column, endpoint, parameter or function (<c>column-json</c>, <c>endpoint-json</c>,
    /// <c>parameter-json</c>, <c>function-json</c>) names, in its <c>via</c>, a declaration the document lists; and a document that
    /// gives a parameter's declared content lists the parameters it declares. A claim resting on a declaration the document doesn't
    /// hold couldn't be checked against its files.
    /// </summary>
    private static void RequireDeclarationsNamed(IrDocument document)
    {
        if (document.Declarations.Endpoints.Count == 0 && document.DeclaresEndpoints)
            throw new IrFormatException("$.declarations.endpoints", "is missing: a document that claims an object reads an endpoint's response lists the endpoints it declares.");
        if (document.Declarations.Parameters.Count == 0 && document.DeclaresParameters)
            throw new IrFormatException("$.declarations.parameters", "is missing: a document that gives a parameter's declared content, or claims an object reads a declared parameter, lists the parameters it declares.");
        if (document.Declarations.Functions.Count == 0 && document.DeclaresFunctions)
            throw new IrFormatException("$.declarations.functions", "is missing: a document that claims an object reads JSON a function is declared to return lists the functions it declares.");
        foreach (var (claim, i) in IrDocumentOrder.Overrides(document).Select((o, i) => (o, i)))
        {
            var (declared, what) = claim.Setting switch
            {
                IrOverrideSetting.ColumnJson => (document.Declarations.Columns.Any(c => c.Column == claim.Via), "a \"column-json\" claim names a column the document declares in $.declarations.columns"),
                IrOverrideSetting.EndpointJson => (document.Declarations.Endpoints.Any(e => e.Endpoint == claim.Via), "an \"endpoint-json\" claim names an endpoint the document declares in $.declarations.endpoints"),
                IrOverrideSetting.ParameterJson => (document.Declarations.Parameters.Any(p => p.Parameter == claim.Via), "a \"parameter-json\" claim names a parameter the document declares in $.declarations.parameters"),
                IrOverrideSetting.FunctionJson => (document.Declarations.Functions.Any(f => f.Declared == claim.Via), "a \"function-json\" claim names a function or a function's column the document declares in $.declarations.functions"),
                _ => (true, ""),
            };
            if (!declared)
                throw new IrFormatException($"$.overrides[{i}].via", $"is {(claim.Via is null ? "missing" : $"\"{claim.Via}\"")}, but {what}.");
        }
    }

    /// <summary>
    /// Every table type a parameter or a type's identity names is defined in <c>tableTypes</c>, and none is defined that nothing
    /// names, as for <c>types</c>: a parameter whose definition is missing can't be sent or compared.
    /// </summary>
    private static void RequireTableTypesResolve(IrDocument document)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (obj, i) in document.Objects.Select((o, i) => (o, i)))
        {
            foreach (var (parameter, j) in obj.Parameters.Select((p, j) => (p, j)))
            {
                var at = $"$.objects[{i}].parameters[{j}]";
                if (parameter.TableType is { } key && !document.TableTypes.ContainsKey(key))
                    throw new IrFormatException(at + ".tableType", $"is \"{key}\", which names no table type in $.tableTypes.");
                if (parameter.TableType is not null)
                    named.Add(parameter.TableType);

                // A parameter refers to a named type only as a table-valued one does, to its type's rows.
                var rows = parameter.Type is IrArray { Items: IrRef row } && document.Types.TryGetValue(row.Name, out var type) && type.Identity is { Owner: IrTypeOwner.TableType } identity
                    && identity.Object == parameter.TableType;
                if (IrTypeTree.References(parameter.Type).Any() && !rows)
                    throw new IrFormatException(at + ".type", $"refers to a named type, which only a table-valued parameter does: an array of the rows of the table type its tableType names.");
            }
        }

        foreach (var (name, type) in document.Types)
        {
            if (type.Identity is not { Owner: IrTypeOwner.TableType, Object: var key })
                continue;
            if (!document.TableTypes.ContainsKey(key))
                throw new IrFormatException($"$.types{IrPath.Key(name)}.identity.tableType", $"is \"{key}\", which names no table type in $.tableTypes.");
            // A row's field is its column's type: a scalar, or JSON text for a json or vector column (0.49).
            if (type.Fields.Select((f, i) => (f, i)).FirstOrDefault(p => p.f.Type is not (IrScalar or IrJsonText)) is ({ } field, var i))
                throw new IrFormatException($"$.types{IrPath.Key(name)}.fields[{i}].type", $"is neither a scalar nor JSON text, but {field.Name} is a column of a table type's row, which is one of the two.");
        }

        if (document.TableTypes.Keys.FirstOrDefault(k => !named.Contains(k)) is { } unused)
            throw new IrFormatException("$.tableTypes" + IrPath.Key(unused), "is a table type no parameter takes; a document defines only those its parameters take.");
    }

    /// <summary>
    /// Every xml schema collection and CLR type a parameter or a table type's column names is defined, each where its type says it
    /// is (an <c>xml</c> typed by that collection, a type not modelled), and none is defined that nothing names; every assembly held
    /// is one a CLR type's class is in, or one such an assembly references, followed as far as the document holds them (0.48). As for
    /// <c>tableTypes</c>: a definition no parameter takes says nothing of the document's objects.
    /// </summary>
    private static void RequireUserTypesResolve(IrDocument document)
    {
        var collections = new HashSet<string>(StringComparer.Ordinal);
        var clrTypes = new HashSet<string>(StringComparer.Ordinal);
        void Names(string at, IrType? type, string? sql, string? collection, string? clrType)
        {
            if (collection is not null)
            {
                if (!document.XmlSchemaCollections.TryGetValue(collection, out var definition))
                    throw new IrFormatException(at + ".xmlSchemaCollection", $"is \"{collection}\", which names no collection in $.xmlSchemaCollections.");
                if (type is not IrScalar { Kind: IrScalarKind.Xml, Sql: { } typed } || !string.Equals(IrXmlTypes.Collection(typed), $"{definition.Schema}.{definition.Name}", StringComparison.OrdinalIgnoreCase))
                    throw new IrFormatException(at + ".xmlSchemaCollection", $"is \"{collection}\", but the type isn't xml typed by that collection.");
                collections.Add(collection);
            }

            if (clrType is not null)
            {
                if (!document.ClrTypes.ContainsKey(clrType))
                    throw new IrFormatException(at + ".clrType", $"is \"{clrType}\", which names no type in $.clrTypes.");
                if (type is not (null or IrUnknownType) || collection is not null || sql is null)
                    throw new IrFormatException(at + ".clrType", $"is \"{clrType}\", but the type is one haruspex models, which a CLR type isn't.");
                clrTypes.Add(clrType);
            }
        }

        foreach (var (obj, i) in document.Objects.Select((o, i) => (o, i)))
        {
            foreach (var (parameter, j) in obj.Parameters.Select((p, j) => (p, j)))
            {
                if (parameter.ClrType is not null && parameter.TableType is not null)
                    throw new IrFormatException($"$.objects[{i}].parameters[{j}].clrType", "is given for a table-valued parameter, whose type is its table type.");
                Names($"$.objects[{i}].parameters[{j}]", parameter.Type, "", parameter.XmlSchemaCollection, parameter.ClrType);
            }
        }

        foreach (var (key, type) in document.TableTypes)
        {
            foreach (var (column, i) in type.Columns.Select((c, i) => (c, i)))
                Names($"$.tableTypes{IrPath.Key(key)}.columns[{i}]", column.Type, column.Sql, column.XmlSchemaCollection, column.ClrType);
        }

        if (document.XmlSchemaCollections.Keys.FirstOrDefault(k => !collections.Contains(k)) is { } unusedCollection)
            throw new IrFormatException("$.xmlSchemaCollections" + IrPath.Key(unusedCollection), "is a collection nothing is typed by; a document defines only those its parameters take.");
        if (document.ClrTypes.Keys.FirstOrDefault(k => !clrTypes.Contains(k)) is { } unusedType)
            throw new IrFormatException("$.clrTypes" + IrPath.Key(unusedType), "is a type nothing is of; a document defines only those its parameters take.");

        // Each assembly named is held, so that what a CLR type's values come from is known whole: inference writes the definition of no
        // type whose assemblies the source doesn't all hold with their bytes, and lists no library the server provides itself.
        foreach (var (key, type) in document.ClrTypes.OrderBy(t => t.Key, StringComparer.Ordinal))
            Held($"$.clrTypes{IrPath.Key(key)}.assembly", type.Assembly);
        foreach (var (key, assembly) in document.Assemblies.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            foreach (var (reference, i) in assembly.References.Select((r, i) => (r, i)))
                Held($"$.assemblies{IrPath.Key(key)}.references[{i}]", reference);
        }

        void Held(string at, string name)
        {
            if (!document.Assemblies.ContainsKey(name))
                throw new IrFormatException(at, $"is \"{name}\", which names no assembly in $.assemblies: a document that holds a CLR type holds every assembly its values come from.");
        }

        var reached = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(document.ClrTypes.Values.Select(t => t.Assembly));
        while (queue.TryDequeue(out var name))
        {
            if (!reached.Add(name))
                continue;
            foreach (var reference in document.Assemblies[name].References)
                queue.Enqueue(reference);
        }

        if (document.Assemblies.Keys.FirstOrDefault(k => !reached.Contains(k)) is { } unusedAssembly)
            throw new IrFormatException("$.assemblies" + IrPath.Key(unusedAssembly), "is an assembly no CLR type's class is in or depends on; a document holds only those.");
    }

    /// <summary>A map of definitions by key, each read by <paramref name="read"/>.</summary>
    private static EquatableMap<string, T> Definitions<T>(IrJsonObject json, Func<IrJsonObject, T> read)
    {
        var definitions = json.Names.ToList().ToEquatableMap(name => name, name => read(json.Object(name)));
        json.End();
        return definitions;
    }

    private static IrXmlSchemaCollection XmlSchemaCollection(IrJsonObject json)
    {
        var collection = new IrXmlSchemaCollection(
            json.String("schema"),
            json.String("name"),
            [.. json.Array("schemas").Select(s => XmlSchema(IrJsonObject.At(s.Item, s.Path)))],
            json.String("at"));
        if (collection.Schemas.Count == 0)
            throw new IrFormatException(json.PathOf("schemas"), "is empty, but a collection holds at least one schema.");
        json.End();
        return collection;
    }

    private static IrXmlSchema XmlSchema(IrJsonObject json)
    {
        var schema = new IrXmlSchema(json.String("targetNamespace"), json.Sha256("sha256"));
        json.End();
        return schema;
    }

    private static IrClrType ClrType(IrJsonObject json)
    {
        var type = new IrClrType(json.String("schema"), json.String("name"), json.String("assembly"), json.String("class"), json.String("at"));
        json.End();
        return type;
    }

    private static IrAssembly Assembly(IrJsonObject json)
    {
        var assembly = new IrAssembly(
            json.String("version"),
            json.Sha256("sha256"),
            json.Name<IrPermissionSet>("permissionSet", IrWireNames.TryParse, "a permission set"),
            [.. json.Array("references").Select(r => IrJsonObject.AsString(r.Item, r.Path))],
            json.String("at"));
        if (assembly.References.Distinct(StringComparer.OrdinalIgnoreCase).Count() != assembly.References.Count)
            throw new IrFormatException(json.PathOf("references"), "names an assembly twice; an assembly's references are each listed once, its names compared ignoring case as the server compares them.");
        json.End();
        return assembly;
    }

    private static EquatableMap<string, IrTableType> TableTypes(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var types = json.Names.ToList().ToEquatableMap(name => name, name => TableType(json.Object(name), folds));
        json.End();
        return types;
    }

    private static IrTableType TableType(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var type = new IrTableType(
            json.String("schema"),
            json.String("name"),
            [.. json.Array("columns").Select(c => TableColumn(IrJsonObject.At(c.Item, c.Path), folds))],
            json.String("at"))
        {
            Keys = [.. json.Array("keys").Select(k => TableKey(IrJsonObject.At(k.Item, k.Path)))],
            Checks = [.. json.Array("checks").Select(c => IrJsonObject.AsString(c.Item, c.Path))],
        };
        if (type.Columns.Count == 0)
            throw new IrFormatException(json.PathOf("columns"), "is empty, but a table type has at least one column.");
        var names = type.Columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count != type.Columns.Count)
            throw new IrFormatException(json.PathOf("columns"), "names a column twice; a table type's columns are named apart, ignoring case.");
        foreach (var (key, i) in type.Keys.Select((k, i) => (k, i)))
        {
            if (key.Columns.Count == 0 || key.Columns.Any(c => !names.Contains(c)))
                throw new IrFormatException($"{json.PathOf("keys")}[{i}].columns", "names no column, or a column the type doesn't have.");
        }

        json.End();
        return type;
    }

    private static IrTableColumn TableColumn(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var column = new IrTableColumn(json.String("name"), json.OptionalString("sql"), json.Boolean("nullable"))
        {
            // A scalar, or JSON text (0.49): a json or vector column is typed as a parameter of its type is.
            Type = json.OptionalObject("type") is { } type
                ? Type(type, folds) switch
                {
                    IrScalar scalar => scalar,
                    IrJsonText text => text,
                    _ => throw new IrFormatException(type.Path, "is neither a scalar nor JSON text; a table type's column is one of the two, or leaves its type out."),
                }
                : null,
            Generated = json.OptionalName<IrColumnGeneration>("generated", IrWireNames.TryParse, "how a column is filled"),
            Collation = json.OptionalString("collation"),
            XmlSchemaCollection = json.OptionalString("xmlSchemaCollection"),
            ClrType = json.OptionalString("clrType"),
        };
        if (column.Sql is null && column.Generated != IrColumnGeneration.Computed)
            throw new IrFormatException(json.PathOf("sql"), "is missing: only a computed column declares no type.");
        json.End();
        return column;
    }

    private static IrTableKey TableKey(IrJsonObject json)
    {
        var key = new IrTableKey([.. json.Array("columns").Select(c => IrJsonObject.AsString(c.Item, c.Path))])
        {
            IgnoresDuplicates = json.OptionalBoolean("ignoresDuplicates") ?? false,
        };
        json.End();
        return key;
    }

    /// <summary>A source's own properties: its dialect, its package and references, the packages declared builds, the compatibility level declared, the database's collation, what is assumed and the callers' session.</summary>
    private static IrSource DocumentSource(IrJsonObject json)
    {
        var source = new IrSource(json.String("dialect"))
        {
            WrittenBy = json.OptionalObject("writtenBy") is { } build ? Build(build) : null,
            Path = json.OptionalString("path"),
            Paths = Paths(json),
            CompatibilityLevel = CompatibilityLevel(json),
            Collation = SourceCollation(json),
            Assumptions = Assumptions(json),
            Session = Session(json.OptionalObject("session")),
            Files = Files(json.OptionalObject("files")),
            Package = Package(json),
            References = References(json),
        };
        return source with { Builds = Builds(json, source) };
    }

    /// <summary>The database's declared compatibility level (0.49), left out when none is declared, and never 0.</summary>
    private static int? CompatibilityLevel(IrJsonObject json) => json.OptionalCount("compatibilityLevel") switch
    {
        0 => throw new IrFormatException(json.PathOf("compatibilityLevel"), "is 0, which is no compatibility level: one that isn't declared is left out."),
        var level => level,
    };

    /// <summary>The database's collation (0.49), left out when it isn't known or not needed, and never empty.</summary>
    private static string? SourceCollation(IrJsonObject json) => json.OptionalString("collation") switch
    {
        "" => throw new IrFormatException(json.PathOf("collation"), "is empty: a collation that isn't known is left out."),
        var collation => collation,
    };

    /// <summary>What the config file has the tool assume (0.49), each named once; left out when nothing is, and never empty.</summary>
    private static EquatableArray<string> Assumptions(IrJsonObject json)
    {
        if (json.Optional("assumptions") is null)
            return [];
        var names = new List<string>();
        foreach (var (item, path) in json.Array("assumptions"))
        {
            var name = IrJsonObject.AsString(item, path);
            if (name.Length == 0)
                throw new IrFormatException(path, "is empty, which names no assumption.");
            if (names.Contains(name, StringComparer.Ordinal))
                throw new IrFormatException(path, $"is \"{name}\", which is listed already.");
            names.Add(name);
        }

        if (names.Count == 0)
            throw new IrFormatException(json.PathOf("assumptions"), "is empty: leave it out when nothing is assumed.");
        return [.. names];
    }

    /// <summary>The build that wrote a source's claims (0.30): its version, never empty, and its commit when it knew it.</summary>
    private static IrBuild Build(IrJsonObject json)
    {
        var build = new IrBuild(json.NonEmptyString("version")) { Commit = json.OptionalCommit("commit") };
        json.End();
        return build;
    }

    /// <summary>A description (0.33): left out when there is none, and never empty.</summary>
    private static string? Description(IrJsonObject json) => json.OptionalString("description") switch
    {
        { Length: 0 } => throw new IrFormatException(json.PathOf("description"), "is empty: a thing with no description leaves it out."),
        var text => text,
    };

    /// <summary>The source of the other database a combined document describes, which has nothing more.</summary>
    private static IrSource Baseline(IrJsonObject json)
    {
        var source = DocumentSource(json);
        json.End();
        return source;
    }

    /// <summary>
    /// Refuses, by its path, what only a document combining two databases says in one of one database: a field's <c>sides</c>, and a
    /// value or result missing because only one database returns it (<c>not-in-both</c>). A key that may be left out whatever its
    /// value (<see cref="IrPresence.Optional"/>) is said by both: a combined document, and one in which a column's JSON is declared,
    /// where a key a schema doesn't require is one an application may leave out or write as null.
    /// </summary>
    private static void OneDatabase(IrDocument document)
    {
        const string Why = "which only a document combining two databases says";
        foreach (var (name, type) in document.Types)
        {
            foreach (var (field, i) in type.Fields.Select((f, i) => (f, i)))
            {
                var at = $"$.types{IrPath.Key(name)}.fields[{i}]";
                if (field.Sides is not null)
                    throw new IrFormatException(at + ".sides", $"is given, {Why}.");
                Rules(at + ".nullableBecause", field.NullableBecause);
            }
        }

        foreach (var (obj, i) in document.Objects.Select((o, i) => (o, i)))
        {
            foreach (var (result, j) in (obj.Results ?? []).Select((r, j) => (r, j)))
                Rules($"$.objects[{i}].results[{j}].missingBecause", result.MissingBecause);
        }

        static void Rules(string at, EquatableArray<IrNullReason> reasons)
        {
            if (reasons.Select((r, k) => (r, k)).FirstOrDefault(p => p.r.Rule == IrNullRule.NotInBoth) is ({ } reason, var k))
                throw new IrFormatException($"{at}[{k}].rule", $"is \"{IrWireNames.Of(reason.Rule)}\", {Why}.");
        }
    }

    private static IrObject Object(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var results = json.Required("results");
        var kind = json.Name<IrObjectKind>("kind", IrWireNames.TryParse, "an object's kind");

        // A query runs its text and a procedure its name, so each has exactly what it runs.
        var text = json.OptionalString("text");
        if (kind == IrObjectKind.Query && text is null)
            throw new IrFormatException(json.PathOf("text"), "is missing: a query's object holds the text it runs.");
        if (kind != IrObjectKind.Query && text is not null)
            throw new IrFormatException(json.PathOf("text"), $"is given, but only a query runs text, and this object is a {IrWireNames.Of(kind)}.");
        var obj = new IrObject(
            json.String("id"),
            json.String("name"),
            kind,
            json.String("at"),
            [.. json.Array("parameters").Select(p => Parameter(IrJsonObject.At(p.Item, p.Path), folds))],

            // Null, not empty, when the results can't be listed: the writer's distinction, kept.
            results.ValueKind == JsonValueKind.Null
                ? null
                : [.. IrJsonObject.Items(results, json.PathOf("results")).Select(r => Result(IrJsonObject.At(r.Item, r.Path), folds))])
        {
            Text = text,
            ReturnsCode = json.Boolean("returnsCode"),
            Description = Description(json),
        };
        SetNames(obj, json);
        json.End();
        return obj;
    }

    /// <summary>
    /// An object's sets are named all or none, and no two alike, since each name is a key of the one object its function
    /// returns (<c>docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md</c>).
    /// </summary>
    private static void SetNames(IrObject obj, IrJsonObject json)
    {
        if (obj.Results is not { } results || results.All(r => r.Name is null))
            return;
        if (results.Any(r => r.Name is null))
            throw new IrFormatException(json.PathOf("results"), "names some of its sets and not others; an object's sets are named all or none.");
        if (results.GroupBy(r => r.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new IrFormatException(json.PathOf("results"), $"names two sets \"{twice.Key}\"; each set's name is its own.");
    }

    private static IrParameter Parameter(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var name = json.String("name");
        var type = Type(json.Object("type"), folds);
        var hasDefault = json.Boolean("hasDefault");
        var output = json.Boolean("output");
        var tableType = json.OptionalString("tableType");
        if (output && tableType is not null)
            throw new IrFormatException(json.PathOf("output"), "is true for a table-valued parameter, which SQL Server can't declare OUTPUT (error 352: it must be READONLY, and READONLY OUTPUT is a syntax error).");
        var description = Description(json);
        var content = json.Optional("content") is null ? null : Type(json.Object("content"), folds);
        var inferred = json.Optional("inferredContent") is null ? null : Type(json.Object("inferredContent"), folds);
        var notInferred = json.Optional("contentNotInferred") is null ? null : NotInferred(json.Object("contentNotInferred"));

        // One of the three at most (0.49): a declaration's content, an inferred one, or why none is inferred.
        if (content is not null && inferred is not null)
            throw new IrFormatException(json.PathOf("inferredContent"), "is given beside content: a declared parameter's JSON is never inferred.");
        if (notInferred is not null && (content is not null || inferred is not null))
            throw new IrFormatException(json.PathOf("contentNotInferred"), $"is given beside {(content is not null ? "content" : "inferredContent")}: it says why a parameter has neither.");
        var untestedAs = output ? "an OUTPUT" : tableType is not null ? "a table-valued" : null;
        var nullArgument = NullArgument(json, hasDefault, untestedAs);
        IrPassing passing = output ? new IrPassedOut() : tableType is not null ? new IrPassedTable(tableType) : new IrPassedIn(nullArgument);
        var collection = json.OptionalString("xmlSchemaCollection");
        var clrType = json.OptionalString("clrType");
        json.End();
        return new IrParameter(name, type, hasDefault, passing)
        {
            Description = description,
            Content = content,
            InferredContent = inferred,
            ContentNotInferred = notInferred,
            XmlSchemaCollection = collection,
            ClrType = clrType,
        };
    }

    /// <summary>Why a parameter read as JSON has no inferred content (0.49).</summary>
    private static IrContentNotInferred NotInferred(IrJsonObject json)
    {
        var because = json.Name<IrNotInferredBecause>("because", IrWireNames.TryParse, "a reason a parameter's JSON isn't inferred");
        var detail = json.String("detail");
        var at = json.String("at");
        json.End();
        return new IrContentNotInferred(because, detail, at);
    }

    /// <summary>
    /// What a NULL argument does to a parameter (0.43): <c>refusesNull</c> true with <c>refusedBy</c>, each error that ends a path
    /// the NULL takes; or <c>acceptedBecause</c> alone, reasons of the rule <c>null-accepted</c>; or neither, a parameter that may be
    /// NULL with nothing said. Each flag is written only true, and each list only beside what it explains and never empty. A refused
    /// parameter with a default may say that default is refused too (0.45, <c>defaultRefused</c>), and no other. Only an input
    /// parameter that isn't table-valued holds either: <paramref name="untestedAs"/> names an <c>OUTPUT</c> or table-valued one, whose
    /// NULL argument is untested, and null for any other.
    /// </summary>
    private static IrNullArgument NullArgument(IrJsonObject json, bool hasDefault, string? untestedAs)
    {
        var defaultRefused = json.OptionalBoolean("defaultRefused");
        if (defaultRefused is false)
            throw new IrFormatException(json.PathOf("defaultRefused"), "is false, which is never written: a parameter whose default isn't a NULL it refuses leaves it out.");
        if (defaultRefused is true && !hasDefault)
            throw new IrFormatException(json.PathOf("defaultRefused"), "is true, but hasDefault is false: only a parameter with a default has a refused one.");
        var refusesNull = json.OptionalBoolean("refusesNull");
        if (refusesNull is false)
            throw new IrFormatException(json.PathOf("refusesNull"), "is false, which is never written: a parameter a NULL argument may be sent for leaves it out.");
        if (refusesNull is null)
        {
            if (json.Has("refusedBy"))
                throw new IrFormatException(json.PathOf("refusesNull"), "is missing, but refusedBy is given: a refused parameter says that it refuses NULL.");
            if (defaultRefused is true)
                throw NotRefused(json);
            if (!json.Has("acceptedBecause"))
                return new IrNullUntested();
            EquatableArray<IrNullReason> reasons = [.. json.Array("acceptedBecause").Select(r => Reason(IrJsonObject.At(r.Item, r.Path)))];
            if (reasons.Count == 0)
                throw new IrFormatException(json.PathOf("acceptedBecause"), "is empty: a parameter accepted for no reason given leaves it out.");
            if (reasons.Select((r, k) => (r, k)).FirstOrDefault(p => p.r.Rule != IrNullRule.NullAccepted) is ({ } other, var k))
                throw new IrFormatException($"{json.PathOf("acceptedBecause")}[{k}].rule", $"is \"{IrWireNames.Of(other.Rule)}\": a parameter's reason is {IrWireNames.Of(IrNullRule.NullAccepted)}.");
            return untestedAs is null
                ? new IrNullAccepted(reasons)
                : throw new IrFormatException(json.PathOf("acceptedBecause"), $"is given for {untestedAs} parameter, whose NULL argument is never tested.");
        }

        if (untestedAs is not null)
            throw new IrFormatException(json.PathOf("refusesNull"), $"is true for {untestedAs} parameter, which is never refused NULL.");
        if (json.Has("acceptedBecause"))
            throw new IrFormatException(json.PathOf("acceptedBecause"), "is given, but refusesNull is true: a parameter that refuses NULL isn't accepted.");
        EquatableArray<IrRefusal> refusals = [.. json.Array("refusedBy").Select(r => Refusal(IrJsonObject.At(r.Item, r.Path)))];
        return refusals.Count > 0
            ? new IrNullRefused(refusals, defaultRefused is true)
            : throw new IrFormatException(json.PathOf("refusedBy"), "is empty, but refusesNull is true: a refused parameter names what refuses it.");
    }

    private static IrFormatException NotRefused(IrJsonObject json) =>
        new(json.PathOf("defaultRefused"), "is true, but refusesNull is not: a refused default is said only of a refused parameter, where it decides whether the parameter may be left out.");

    private static IrRefusal Refusal(IrJsonObject json)
    {
        var refusal = new IrRefusal(json.String("at"), json.String("error"));
        json.End();
        return refusal;
    }

    private static IrResult Result(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var type = json.Object("type");
        var result = new IrResult(
            json.Name<IrEncoding>("encoding", IrWireNames.TryParse, "a result's encoding"),
            Type(type, folds),
            OfRules(json, "absentBecause", Reasons(json, "mayBeAbsent", "absentBecause"), IrNullRule.NoRows))
        {
            MissingBecause = OfRules(json, "missingBecause", Reasons(json, "mayBeMissing", "missingBecause"), IrNullRule.NotRun, IrNullRule.NotInBoth, IrNullRule.Declared),
            Name = SetName(json),
            Cardinality = json.Name<IrCardinality>("cardinality", IrWireNames.TryParse, "a cardinality"),
        };
        json.End();
        if (result.Encoding == IrEncoding.Rowset && !IsRows(result.Type, union: true))
            throw new IrFormatException(type.Path, "is not what a rowset's type is: an array of rows, each a named type or an unknown, a union of such arrays, an unknown, or a type the config file declared.");
        return result;
    }

    /// <summary>
    /// <paramref name="reasons"/>, each of one of <paramref name="rules"/>: a result's reasons to be absent are the rule that it may
    /// arrive with no value, and its reasons to be missing the rules that it may not arrive at all, so a reason in the wrong list
    /// would say the other claim.
    /// </summary>
    private static EquatableArray<IrNullReason> OfRules(IrJsonObject json, string list, EquatableArray<IrNullReason> reasons, params IrNullRule[] rules)
    {
        if (reasons.Select((r, k) => (r, k)).FirstOrDefault(p => !rules.Contains(p.r.Rule)) is ({ } other, var k))
            throw new IrFormatException($"{json.PathOf(list)}[{k}].rule", $"is \"{IrWireNames.Of(other.Rule)}\", which is not a reason a result {(list == "absentBecause" ? "may be absent" : "may be missing")}: it is {string.Join(" or ", rules.Select(r => IrWireNames.Of(r)))}.");
        return reasons;
    }

    /// <summary>
    /// Whether <paramref name="type"/> is what a rowset's type is: an array of rows, each an object type named in <c>types</c> or an
    /// unknown; a union of such arrays when statements on different paths return different rows (<paramref name="union"/>); an
    /// unknown; or what the config file declared it to be, a type the application has (<see cref="IrImport"/>), alone or as the
    /// items of arrays. A driver hands a rowset to its caller as rows keyed by column, so no other node can describe one.
    /// </summary>
    private static bool IsRows(IrType type, bool union) => type switch
    {
        IrArray { Items: IrRef or IrUnknownType } or IrUnknownType => true,
        IrUnion { Variants: var variants } when union => variants.All(v => IsRows(v, union: false)),
        _ => Declared(type),
    };

    /// <summary>Whether <paramref name="type"/> is a type the config file declared, or arrays of one.</summary>
    private static bool Declared(IrType type) => type is IrImport || (type is IrArray { Items: var items } && Declared(items));

    /// <summary>
    /// A set's name, a key of its function's object, so an identifier; null when the set is unnamed. A name a target can't hold as
    /// a key (the mssql emitter's <c>output</c> and <c>returnValue</c>) is that target's emitter's to refuse, not the format's.
    /// </summary>
    private static string? SetName(IrJsonObject json)
    {
        var name = json.OptionalString("name");
        if (name is not null && !IrIdentifiers.IsIdentifier(name))
            throw new IrFormatException(json.PathOf("name"), $"is \"{name}\", which is not an identifier.");
        return name;
    }

    private static Dictionary<string, IrObjectType> Types(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        // A name given twice is refused when the object is read (IrJsonObject), so each name here is one type.
        var types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal);
        foreach (var name in json.Names.ToList())
            types.Add(name, ObjectType(json.Object(name), folds));
        json.End();
        return types;
    }

    private static EquatableMap<string, IrFold> Folds(IrJsonObject json)
    {
        var folds = json.Names.ToList().ToEquatableMap(name => name, name => Fold(json.Object(name)));
        json.End();
        return folds;
    }

    private static IrFold Fold(IrJsonObject json)
    {
        var ignored = json.String("ignored");
        var classes = json.Object("classes");
        var fold = new IrFold(ignored, classes.Names.ToList().ToEquatableMap(name => name, classes.NonEmptyString));
        classes.End();
        json.End();
        return fold;
    }

    private static IrObjectType ObjectType(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var kind = json.String("kind");
        if (kind != "object")
            throw new IrFormatException(json.PathOf("kind"), $"is \"{kind}\", but a named type is always \"object\".");

        var type = new IrObjectType([.. json.Array("fields").Select(f => Field(IrJsonObject.At(f.Item, f.Path), folds))])
        {
            // Left out when false: a type that is not recursive says nothing.
            Recursive = json.OptionalBoolean("recursive") ?? false,
            NameDeclared = json.OptionalBoolean("nameDeclared") ?? false,
            Open = json.OptionalBoolean("open") ?? false,
            Identity = json.OptionalObject("identity") is { } identity ? Identity(identity) : null,
        };
        json.End();
        return type;
    }

    private static IrTypeIdentity Identity(IrJsonObject json)
    {
        // The owner's kind is the key, and its value the owner: { "procedure": "sales.get_order", "path": "results[0][]" }.
        var owners = json.Names.Where(n => n != "path").ToList();
        if (owners.Count != 1)
            throw new IrFormatException(json.Path, "must name one owner, keyed by its kind, beside its path.");
        if (!IrWireNames.TryParse(owners[0], out IrTypeOwner owner))
            throw new IrFormatException(json.PathOf(owners[0]), $"is not a kind of object a type belongs to in IR {IrDocument.CurrentVersion}.");

        var identity = new IrTypeIdentity(owner, json.String(owners[0]), json.String("path"));
        json.End();
        return identity;
    }

    private static IrField Field(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        // A column without a name (0.44) says so, and has no name, not an empty one: SQL Server refuses an empty column name
        // (1038), so a column's name is never "", which a reader by name keys the unnamed ones by (IrKeyedRow).
        var unnamed = json.OptionalBoolean("unnamed");
        if (unnamed == false)
            throw new IrFormatException(json.PathOf("unnamed"), "is false: a field with a name leaves \"unnamed\" out.");
        if (unnamed == true && json.Has("name"))
            throw new IrFormatException(json.PathOf("name"), "is given beside \"unnamed\": a column without a name has none.");
        var name = unnamed == true ? null : json.String("name");
        var presence = json.Name<IrPresence>("presence", IrWireNames.TryParse, "a presence");

        // Only on an optional key, and only when true (0.49).
        var mayBeRequired = json.OptionalBoolean("mayBeRequired");
        if (mayBeRequired == false)
            throw new IrFormatException(json.PathOf("mayBeRequired"), "is false: a key no strict read may require leaves it out.");
        if (mayBeRequired == true && presence != IrPresence.Optional)
            throw new IrFormatException(json.PathOf("mayBeRequired"), "is given on a key that is always there: it says of an optional key that a read may require it.");
        var field = new IrField(
            name,
            Type(json.Object("type"), folds),
            presence,
            Reasons(json, "nullable", "nullableBecause"))
        {
            MayBeRequired = mayBeRequired == true,
            Reads = Reads(json, folds),
            From = From(json),
            Sides = json.OptionalObject("sides") is { } sides ? Sides(sides) : null,
            Description = Description(json),
        };
        json.End();
        return field;
    }

    /// <summary>How a key of a parameter's inferred JSON is read (0.49); none when the list is left out, and a list given is never empty.</summary>
    private static EquatableArray<IrKeyRead> Reads(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        if (!json.Has("reads"))
            return [];
        var reads = new List<IrKeyRead>();
        foreach (var (item, path) in json.Array("reads").Select(r => (r.Item, r.Path)))
        {
            var read = KeyRead(IrJsonObject.At(item, path), folds);
            if (reads.Any(read.Alike))
                throw new IrFormatException(path, "is a read the list already gives: two alike but for \"certain\" are one, certain if either is.");
            reads.Add(read);
        }

        return reads.Count > 0 ? [.. reads] : throw new IrFormatException(json.PathOf("reads"), "is empty: a key whose reads aren't given leaves it out.");
    }

    private static IrKeyRead KeyRead(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var by = json.Name<IrKeyReadBy>("by", IrWireNames.TryParse, "a way a key is read");
        var type = json.OptionalObject("type") is { } node
            ? Type(node, folds) as IrScalar ?? throw new IrFormatException(json.PathOf("type"), "is no scalar: a read converts a key's value to a scalar, or has no type.")
            : null;
        if (by == IrKeyReadBy.Object && type is not null)
            throw new IrFormatException(json.PathOf("type"), "is given on a read that keeps the object around the key, which converts its value to no type.");
        if (by == IrKeyReadBy.JsonValue && type is null)
            throw new IrFormatException(json.PathOf("type"), "is missing: JSON_VALUE's type is always known.");
        var collation = json.OptionalString("collation");
        if (collation is not null && by != IrKeyReadBy.WithColumn)
            throw new IrFormatException(json.PathOf("collation"), "is given on a read that is no WITH column, which is all that writes one.");
        var certain = json.OptionalBoolean("certain");
        if (certain == false)
            throw new IrFormatException(json.PathOf("certain"), "is false: a read not certain to run leaves it out.");
        json.End();
        return new IrKeyRead(by, type) { Collation = collation, Certain = certain == true };
    }

    /// <summary>A field's source columns (0.25); none when the list is left out, and a list given is never empty.</summary>
    private static EquatableArray<IrSourceColumn> From(IrJsonObject json)
    {
        if (!json.Has("from"))
            return [];
        EquatableArray<IrSourceColumn> from = [.. json.Array("from").Select(c => SourceColumn(IrJsonObject.At(c.Item, c.Path)))];
        return from.Count > 0 ? from : throw new IrFormatException(json.PathOf("from"), "is empty: a field that reads no column leaves it out.");
    }

    private static IrSourceColumn SourceColumn(IrJsonObject json)
    {
        var column = new IrSourceColumn(json.String("column"), json.OptionalString("sql"), json.String("at"));
        json.End();
        return column;
    }

    /// <summary>Each database's field in a combined one (0.25): at least one of them gives it.</summary>
    private static IrFieldSides Sides(IrJsonObject json)
    {
        var baseline = json.OptionalObject("baseline") is { } b ? Side(b) : null;
        var candidate = json.OptionalObject("candidate") is { } c ? Side(c) : null;
        json.End();
        return (baseline, candidate) switch
        {
            ({ } fromBaseline, { } fromCandidate) => new IrBothSides(fromBaseline, fromCandidate),
            ({ } fromBaseline, null) => new IrBaselineOnly(fromBaseline),
            (null, { } fromCandidate) => new IrCandidateOnly(fromCandidate),
            (null, null) => throw new IrFormatException(json.Path, "names neither side: a combined field comes from at least one of the two databases."),
        };
    }

    private static IrFieldSide Side(IrJsonObject json)
    {
        // "optional" is read here whatever the label; the document's label is held to it once the document is read (AsLabelled).
        var side = new IrFieldSide(json.Name<IrPresence>("presence", IrWireNames.TryParse, "a presence"), Reasons(json, "nullable", "nullableBecause"), json.OptionalString("sql"))
        {
            From = From(json),
        };
        json.End();
        return side;
    }

    /// <summary>
    /// The reasons a flag gives: the flag and its list agree, true with at least one reason, false with none and the list
    /// left out. A flag the writer leaves out when false (<paramref name="flagOptional"/>) reads as false.
    /// </summary>
    private static EquatableArray<IrNullReason> Reasons(IrJsonObject json, string flag, string list, bool flagOptional = false)
    {
        var set = flagOptional ? json.OptionalBoolean(flag) ?? false : json.Boolean(flag);
        if (!set)
        {
            return json.Has(list)
                ? throw new IrFormatException(json.PathOf(list), $"is given, but {flag} is false: a value that is never null has no reasons.")
                : [];
        }

        if (!json.Has(list))
            throw new IrFormatException(json.PathOf(list), $"is missing, but {flag} is true: every null needs a reason.");
        EquatableArray<IrNullReason> reasons = [.. json.Array(list).Select(r => Reason(IrJsonObject.At(r.Item, r.Path)))];
        return reasons.Count > 0 ? reasons : throw new IrFormatException(json.PathOf(list), $"is empty, but {flag} is true: every null needs a reason.");
    }

    private static IrNullReason Reason(IrJsonObject json)
    {
        var reason = new IrNullReason(json.Name<IrNullRule>("rule", IrWireNames.TryParse, "a null rule"), json.String("at")) { Detail = json.OptionalString("detail") };
        json.End();
        return reason;
    }

    private static IrType Type(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        // A reference is the one node without a kind.
        if (json.Has("ref"))
        {
            var reference = new IrRef(json.String("ref"));
            json.End();
            return reference;
        }

        var kind = json.String("kind");
        IrType type = kind switch
        {
            _ when IrWireNames.TryParse(kind, out IrScalarKind scalar) => Scalar(json, scalar, folds),
            "array" => Array(json, folds),
            "tuple" => new IrTuple([.. json.Array("items").Select(e => Element(IrJsonObject.At(e.Item, e.Path), folds))]),
            "record" => new IrRecord(Type(json.Object("values"), folds), Reasons(json, "valuesNullable", "valuesNullableBecause")),
            "union" => Union(json, folds),
            "json-text" => new IrJsonText(json.OptionalObject("content") is { } content ? Type(content, folds) : null),
            "any-json" => new IrAnyJson(json.OptionalBoolean("objectOrArray") ?? false),
            "import" => new IrImport(json.String("name"), json.String("from")),
            "unknown" => new IrUnknownType(json.Name<IrUnknownReason>("reason", IrWireNames.TryParse, "an unknown's reason")),
            _ => throw new IrFormatException(json.PathOf("kind"), $"is \"{kind}\", which is not a type in IR {IrDocument.CurrentVersion}."),
        };
        json.End();
        return type;
    }

    private static IrUnion Union(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        EquatableArray<IrType> variants = [.. json.Array("variants").Select(v => Type(IrJsonObject.At(v.Item, v.Path), folds))];
        return variants.Count >= 2
            ? new IrUnion(variants)
            : throw new IrFormatException(json.PathOf("variants"), "must have at least two variants: a value of one type is that type, not a union.");
    }

    private static IrArray Array(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var array = new IrArray(Type(json.Object("items"), folds))
        {
            // Left out when no item is ever null, as FOR JSON's arrays are.
            ItemsNullableBecause = Reasons(json, "itemsNullable", "itemsNullableBecause", flagOptional: true),
            MinItems = json.OptionalCount("minItems"),
            MaxItems = json.OptionalCount("maxItems"),
        };

        // Only when true, and only where an item may be null (0.49).
        var mayBeNonNull = json.OptionalBoolean("itemsMayBeNonNull");
        if (mayBeNonNull == false)
            throw new IrFormatException(json.PathOf("itemsMayBeNonNull"), "is false: an array no strict read may fail on a null item of leaves it out.");
        if (mayBeNonNull == true && !array.ItemsNullable)
            throw new IrFormatException(json.PathOf("itemsMayBeNonNull"), "is given where no item may be null: it says of a nullable item that a read may fail on it.");
        return array with { ItemsMayBeNonNull = mayBeNonNull == true };
    }

    private static IrElement Element(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        var element = new IrElement(Type(json.Object("type"), folds), Reasons(json, "nullable", "nullableBecause"));
        json.End();
        return element;
    }

    private static IrScalar Scalar(IrJsonObject json, IrScalarKind kind, EquatableMap<string, IrFold> folds)
    {
        var scalar = new IrScalar(
            kind,
            json.OptionalName<IrFormat>("format", IrWireNames.TryParse, "a scalar's format"),
            json.OptionalString("sql"),
            Facets(json, folds));
        if (scalar.Facets?.Whole is not null && kind != IrScalarKind.Number)
            throw new IrFormatException(json.PathOf("whole"), $"is given on a value of kind \"{IrWireNames.Of(kind)}\": only a number is whole.");
        if (scalar.Facets?.Step is not null && kind != IrScalarKind.Number)
            throw new IrFormatException(json.PathOf("step"), $"is given on a value of kind \"{IrWireNames.Of(kind)}\": only a number has a step.");
        if (kind == IrScalarKind.Bytes)
            Bytes(json, scalar);
        if (kind == IrScalarKind.Xml)
            Xml(json, scalar);
        return scalar;
    }

    /// <summary>
    /// What an XML value may say (0.34): no format and no facets, since its type declares no length, digits, bounds or values. Why:
    /// docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md.
    /// </summary>
    private static void Xml(IrJsonObject json, IrScalar scalar)
    {
        if (scalar.Format is not null)
            throw new IrFormatException(json.PathOf("format"), "is given on an XML value (kind \"xml\"), which has no format.");
        foreach (var facet in (string[])["length", "maxLength", "minLength", "digits", "min", "max", "values", "step"])
        {
            if (json.Has(facet))
                throw new IrFormatException(json.PathOf(facet), "is given on an XML value (kind \"xml\"), which has no facets: its type declares no length, digits, bounds or values.");
        }
    }

    /// <summary>
    /// What a binary value may say (0.27): no format, and of the facets only a length, counted in bytes with no encoding, since its
    /// bytes are the value and not text. Why: docs/decisions/0081-binary-values-are-a-kind-of-their-own-counted-in-bytes.md.
    /// </summary>
    private static void Bytes(IrJsonObject json, IrScalar scalar)
    {
        const string Why = "which a binary value doesn't have: of the facets it has only a length, counted in bytes";
        if (scalar.Format is not null)
            throw new IrFormatException(json.PathOf("format"), "is given on a binary value (kind \"bytes\"), which has no format.");
        foreach (var facet in (string[])["minLength", "digits", "min", "max", "values", "step"])
        {
            if (json.Has(facet))
                throw new IrFormatException(json.PathOf(facet), $"is given on a binary value (kind \"bytes\"), {Why}.");
        }

        if (scalar.Facets?.Length is { } length && (length.Unit != IrLengthUnit.Bytes || length.Encoding != IrByteEncoding.Unknown))
        {
            var at = json.PathOf(length.IsFixed ? "length" : "maxLength");
            throw new IrFormatException(at, $"of a binary value (kind \"bytes\") is counted in {IrWireNames.Of(length.Unit)}{(length.Encoding == IrByteEncoding.Unknown ? "" : " of an encoding")}: a binary value's length counts its bytes, which encode nothing.");
        }
    }

    /// <summary>The facets, which the writer puts beside the scalar's kind rather than in an object of their own.</summary>
    private static IrFacets Facets(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        if (json.Has("length") && json.Has("maxLength"))
            throw new IrFormatException(json.Path, "has both length and maxLength: a string's length is fixed or a maximum, not both.");
        var length = json.OptionalObject("length") is { } fixedLength
            ? Length(fixedLength, isFixed: true)
            : json.OptionalObject("maxLength") is { } maxLength ? Length(maxLength, isFixed: false) : null;
        return new IrFacets(
            length,
            json.OptionalObject("minLength") is { } minLength ? MinLength(minLength) : null,
            json.OptionalObject("digits") is { } digits ? Digits(digits) : null,
            json.OptionalObject("min") is { } min ? Bound(min) : null,
            json.OptionalObject("max") is { } max ? Bound(max) : null,
            json.OptionalObject("values") is { } values ? ValueSet(values, folds) : null,
            json.OptionalObject("whole") is { } whole ? Whole(whole) : null,
            json.OptionalObject("step") is { } step ? Step(step) : null);
    }

    private static IrStep Step(IrJsonObject json)
    {
        var at = json.PathOf("value");
        var step = new IrStep(Number(json.Required("value"), at), Source(json.Object("from")));
        if (IrNumbers.Compare(step.Value, "0") <= 0)
            throw new IrFormatException(at, "is a step that isn't above 0: every value would be its multiple or none would.");
        json.End();
        return step;
    }

    private static IrWhole Whole(IrJsonObject json)
    {
        var whole = new IrWhole(Source(json.Object("from")));
        json.End();
        return whole;
    }

    private static IrLength Length(IrJsonObject json, bool isFixed)
    {
        var length = new IrLength(
            json.Count("value"),
            isFixed,
            json.Name<IrLengthUnit>("unit", IrWireNames.TryParse, "a length's unit"),

            // Left out when not known.
            json.OptionalName<IrByteEncoding>("encoding", IrWireNames.TryParse, "a byte encoding") ?? IrByteEncoding.Unknown,
            Source(json.Object("from")));
        json.End();
        return length;
    }

    private static IrMinLength MinLength(IrJsonObject json)
    {
        // UTF-16 code units when it says no unit; the one unit it may say is code points (0.29), so that each minimum is written one way.
        var unit = json.OptionalName<IrLengthUnit>("unit", IrWireNames.TryParse, "a length's unit");
        if (unit is not (null or IrLengthUnit.CodePoints))
            throw new IrFormatException(json.PathOf("unit"), $"is \"{IrWireNames.Of(unit.Value)}\": a minimum length in UTF-16 code units says no unit, and the one it may say is \"code-points\".");
        var minLength = new IrMinLength(json.Count("value"), Source(json.Object("from"))) { Unit = unit ?? IrLengthUnit.Utf16 };
        json.End();
        return minLength;
    }

    private static IrDigits Digits(IrJsonObject json)
    {
        var digits = new IrDigits(json.Count("precision"), json.Count("scale"), Source(json.Object("from")));
        json.End();
        return digits;
    }

    private static IrBound Bound(IrJsonObject json)
    {
        var bound = new IrBound(Number(json.Required("value"), json.PathOf("value")), json.Boolean("inclusive"), Source(json.Object("from")));
        json.End();
        return bound;
    }

    private static IrValueSet ValueSet(IrJsonObject json, EquatableMap<string, IrFold> folds)
    {
        EquatableArray<IrValue> items = [.. json.Array("items").Select(i => i.Item.ValueKind == JsonValueKind.String ? new IrValue(IrJsonObject.AsString(i.Item, i.Path), IsString: true) : new IrValue(Number(i.Item, i.Path), IsString: false))];
        var match = json.Name<IrValueMatchName>("match", IrWireNames.TryParse, "a value set's match");
        EquatableArray<IrFactSource> from = [.. json.Array("from").Select(f => Source(IrJsonObject.At(f.Item, f.Path)))];

        // The fold agrees with the match before its name is looked up, as each case below says: a canonical match has one, no other does.
        IrValueMatch built = (match, json.OptionalString("fold")) switch
        {
            (IrValueMatchName.Exact, null) => IrValueMatch.Exact,
            (IrValueMatchName.Collation, null) => IrValueMatch.Collation,
            (IrValueMatchName.Padded, null) => IrValueMatch.Padded,
            (IrValueMatchName.Canonical, { } name) => new IrCanonicalMatch(name, folds.TryGetValue(name, out var fold) ? fold : throw new IrFormatException(json.PathOf("fold"), $"is \"{name}\", which names no fold in $.folds.")),
            _ => throw new IrFormatException(json.PathOf("fold"), "names the fold of a canonical value set, and is there exactly when the match is canonical."),
        };
        json.End();
        return new IrValueSet(items, built, from);
    }

    /// <summary>A number as its exact decimal text, never through a double, in the plain form the writer writes.</summary>
    private static string Number(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Number)
            throw new IrFormatException(path, "must be a number.");
        var text = element.GetRawText();
        return IrJsonWriter.IsPlainDecimal(text) ? text : throw new IrFormatException(path, $"is {text}, which is not a plain decimal number such as -12.5.");
    }

    /// <summary>
    /// The SHA-256 of each script file the locations point into (0.25); none when the file leaves <c>files</c> out. An empty object
    /// is refused: the writer leaves it out, so there is one way to say "none".
    /// </summary>
    private static EquatableMap<string, string> Files(IrJsonObject? json)
    {
        if (json is null)
            return [];
        var files = json.Names.ToList().ToEquatableMap(name => name, json.Sha256);
        json.End();
        return files.Count > 0 ? files : throw new IrFormatException(json.Path, "is empty: a source that points into no script leaves it out.");
    }

    /// <summary>The package a source was read from, or none when the file leaves <c>package</c> out; its hash comes with it.</summary>
    private static IrPackage? Package(IrJsonObject source)
    {
        if (source.Optional("package") is null)
            return source.Optional("sha256") is null ? null : throw new IrFormatException(source.PathOf("package"), "is missing, though sha256, its hash, is given.");
        return new IrPackage(source.String("package"), source.Sha256("sha256"));
    }

    /// <summary>
    /// The packages the source's package refers to; none when the file leaves <c>references</c> out. An empty array is refused:
    /// the writer leaves it out, so there is one way to say "none".
    /// </summary>
    private static EquatableArray<IrPackageReference> References(IrJsonObject source)
    {
        if (source.Optional("references") is null)
            return [];
        var references = source.Array("references").Select(r => Reference(IrJsonObject.At(r.Item, r.Path))).ToList();
        return references.Count > 0 ? [.. references] : throw new IrFormatException(source.PathOf("references"), "must list at least one package; leave references out when there are none.");
    }

    /// <summary>
    /// The packages the config file declared builds (0.31); none when the file leaves <c>builds</c> out. An empty array is refused:
    /// the writer leaves it out, so there is one way to say "none". Each is named once, and names a package the source read: its own
    /// <c>package</c>, or one of its <c>references</c> that was found, since a package not read can't be read as a build.
    /// </summary>
    private static EquatableArray<string> Builds(IrJsonObject json, IrSource source)
    {
        if (json.Optional("builds") is null)
            return [];
        var builds = new List<string>();
        foreach (var (item, path) in json.Array("builds"))
        {
            var name = IrJsonObject.AsString(item, path);
            if (builds.Contains(name, StringComparer.Ordinal))
                throw new IrFormatException(path, $"is \"{name}\", named twice: a package is declared a build once.");
            if (name != source.Package?.Name && !source.References.Any(r => r.Name == name && r.Sha256 is not null))
                throw new IrFormatException(path, $"is \"{name}\", which names no package the source read: a build is its package or a reference found.");
            builds.Add(name);
        }

        return builds.Count > 0 ? [.. builds] : throw new IrFormatException(json.PathOf("builds"), "must list at least one package; leave builds out when none is declared.");
    }

    /// <summary>
    /// The folders a source was read from (0.32); none when the file leaves <c>paths</c> out. Fewer than two are refused, since one
    /// folder is the source's <c>path</c>, and so is <c>path</c> beside them, a folder named twice, and an empty name: each is said
    /// one way only.
    /// </summary>
    private static EquatableArray<string> Paths(IrJsonObject json)
    {
        if (json.Optional("paths") is null)
            return [];
        if (json.Optional("path") is not null)
            throw new IrFormatException(json.PathOf("path"), "is given beside paths: a source read from several folders has no one path.");
        var folders = new List<string>();
        foreach (var (item, path) in json.Array("paths"))
        {
            var folder = IrJsonObject.AsString(item, path);
            if (folder.Length == 0)
                throw new IrFormatException(path, "is empty: a folder is named by its path.");
            if (folders.Contains(folder, StringComparer.Ordinal))
                throw new IrFormatException(path, $"is \"{folder}\", named twice: a folder is read once.");
            folders.Add(folder);
        }

        return folders.Count >= 2 ? [.. folders] : throw new IrFormatException(json.PathOf("paths"), "must list at least two folders; a source read from one folder names it in path.");
    }

    /// <summary>A package the source's package refers to: its name, its hash when it was found, and its database when another.</summary>
    private static IrPackageReference Reference(IrJsonObject json)
    {
        var reference = new IrPackageReference(
            json.String("package"),
            json.OptionalSha256("sha256"),
            json.OptionalString("database"));
        json.End();
        return reference;
    }

    /// <summary>
    /// The options the callers' sessions are declared to set, sorted by name; none when the file leaves <c>session</c> out. An
    /// empty object is refused: the writer leaves it out, so there is one way to say "none".
    /// </summary>
    private static EquatableArray<IrSessionOption> Session(IrJsonObject? json)
    {
        if (json is null)
            return [];
        var options = json.Names.Select(name => new IrSessionOption(name, json.Boolean(name))).OrderBy(o => o.Name, StringComparer.Ordinal).ToList();
        if (options.Count == 0)
            throw new IrFormatException(json.Path, "must declare at least one option; leave session out when none is declared.");
        json.End();
        return [.. options];
    }

    /// <summary>Where a fact came from: one property, whose name is the kind of source and whose value is its ref.</summary>
    private static IrFactSource Source(IrJsonObject json)
    {
        var names = json.Names.ToList();
        if (names.Count != 1)
            throw new IrFormatException(json.Path, "must have one property, whose name says where the fact came from.");
        if (!IrWireNames.TryParse(names[0], out IrFactSourceKind kind))
            throw new IrFormatException(json.PathOf(names[0]), $"is not where a fact can come from in IR {IrDocument.CurrentVersion}.");
        var source = new IrFactSource(kind, json.String(names[0]));
        json.End();
        return source;
    }

    private static IrUnknown Unknown(IrJsonObject json)
    {
        var unknown = new IrUnknown(
            json.String("object"),
            json.String("path"),
            json.Name<IrUnknownReason>("reason", IrWireNames.TryParse, "an unknown's reason"),
            json.String("detail"),
            json.String("at"));
        json.End();
        return unknown;
    }

    private static IrOverride Override(IrJsonObject json)
    {
        var claim = new IrOverride(
            json.String("object"),
            json.String("path"),
            json.Name<IrOverrideSetting>("setting", IrWireNames.TryParse, "an override's setting"),
            json.OptionalString("why"))
        {
            Via = json.OptionalString("via"),
        };
        json.End();
        return claim;
    }
}

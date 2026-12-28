using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Haruspex.Ir;

/// <summary>
/// The JSON Schema of the IR's file, published as <see cref="PublishedPath"/> so that a program in any language
/// can check an IR file before it trusts one. Generated here, from the model, rather than kept by hand: every closed
/// vocabulary is listed from its enum through <see cref="IrWireNames"/>, so a member added to the model reaches the schema
/// with no one remembering to, and a test fails until the committed file is regenerated.
/// </summary>
/// <remarks>
/// <para>
/// What is written here by hand is the structure: which properties each object has and which are required, the same
/// structure <see cref="IrJsonWriter"/> writes and <see cref="IrJsonReader"/> reads. Four tests hold the three together:
/// every fixture's IR passes this schema, every file the writer writes reads back to the same bytes, every property of every
/// IR record is accounted for (<c>IrJsonSchemaTests</c>), and the schema and the reader refuse the same files, but for the
/// rules only the reader checks (<c>IrReaderSchemaAgreementTests</c>). A structure derived by reflection over the records would
/// have to restate the writer's choices (keys named otherwise than their properties, flags written only when true, the
/// facets beside the scalar's kind) as attributes on the model, a second copy of the writer that nothing would check.
/// </para>
/// <para>
/// The schema is strict where the format is closed: every object refuses properties it doesn't list, every vocabulary is an
/// <c>enum</c>, and a flag and its reasons must agree. It uses a small part of JSON Schema 2020-12 (<c>type</c>, <c>enum</c>,
/// <c>const</c>, <c>properties</c>, <c>required</c>, <c>dependentRequired</c>, <c>additionalProperties</c>, <c>items</c>,
/// <c>minItems</c>, <c>minProperties</c>, <c>maxProperties</c>, <c>minimum</c>, <c>maximum</c>, <c>minLength</c>, <c>pattern</c>,
/// <c>dependentSchemas</c>, <c>anyOf</c>, <c>not</c>, <c>if</c>, <c>then</c>, <c>else</c> and <c>$ref</c>), written so that Ajv's strict mode compiles it: every <c>properties</c>,
/// <c>required</c> and <c>items</c> beside the <c>type</c> it applies to, and every property required named in
/// <c>properties</c> too. <c>IrJsonSchemaTests</c> compiles it so, with the Ajv <c>tests/emit-check</c> pins.
/// What JSON Schema can't say (a number's form, a key given
/// twice, a name that names nothing or is given twice, one value that must be another's, and a column without a name outside a rowset's row) the reader checks alone: the IR
/// README lists it under "Rules only the reader checks", and <c>IrReaderSchemaAgreementTests</c> holds the two to that list.
/// </para>
/// </remarks>
public static class IrJsonSchema
{
    /// <summary>
    /// Where the current version's schema is kept in the repository, a file named for the version (<c>schemas/ir/0.30.schema.json</c>):
    /// one per version, so that a file is checked against what its version's reader reads, not against whatever is newest.
    /// Why: <c>schemas/ir/README.md</c>.
    /// </summary>
    public const string PublishedPath = "schemas/ir/" + IrDocument.CurrentVersion + ".schema.json";

    /// <summary>Where the schema is published, as its <c>$id</c>: <see cref="PublishedPath"/> on the site (<see cref="HaruspexSite.IrSchemas"/>), named for its version.</summary>
    public const string Id = HaruspexSite.IrSchemas + IrDocument.CurrentVersion + ".schema.json";

    /// <summary>The definitions of the type nodes, one per node of <see cref="IrType"/>'s closed set.</summary>
    private static readonly string[] TypeNodes = ["ref", "scalar", "array", "tuple", "record", "union", "jsonText", "anyJson", "import", "unknownType"];

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The schema's text: the same model always gives the same bytes.</summary>
    public static string Write()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
            Schema().WriteTo(json);
        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static JsonObject Schema() => Node(
        ("$schema", "https://json-schema.org/draft/2020-12/schema"),
        ("$id", Id),
        ("title", "haruspex.ir.json"),
        ("description", $"An IR file of version {IrDocument.CurrentVersion}, {IrDocument.UserTypesVersion}, {IrDocument.OptionalSideVersion} or {IrDocument.ResetVersion}: the shapes haruspex inferred for a set of database objects, of one database or combining two, (0.47) a combined field's side that says optional, (0.48) the definitions of the xml schema collections, CLR types and assemblies its parameters take, and (0.49) a parameter's JSON inferred from what the body reads, a whole number, a number's step and a compatibility level declared in the config file. The format is described in src/Haruspex.Ir/README.md."),
        ("type", "object"),
        ("properties", Node(
            ("irVersion", Node(("description", $"The IR's version, which a reader checks before anything else, the oldest that says all the document says: {IrDocument.CurrentVersion} for a document in which a parameter has inferred content or says why it hasn't, a number is whole or has a step, a table type's column is JSON text, a value may be null for a key it can't use (key-unusable) or in a row its table never checked (proposed-row), a value or a result is unknown because the database refuses its SQL (refused), or a source's compatibility level is declared, its collation is given or something is assumed of it, else {IrDocument.UserTypesVersion} for one holding the definition of an xml schema collection, a CLR type or an assembly, else {IrDocument.OptionalSideVersion} for one in which a field's side says optional, else {IrDocument.ResetVersion}."), ("enum", Names(IrDocument.ResetVersion, IrDocument.OptionalSideVersion, IrDocument.UserTypesVersion, IrDocument.CurrentVersion)))),
            ("source", Source(
                "Where the shapes were inferred from.",
                ("baseline", Source("For a document combining two databases (0.24), where the other, the baseline, was read from.")))),
            ("objects", ArrayOf(Ref("object"))),
            ("types", Node(
                ("description", "The named object types, by name."),
                ("type", "object"),
                ("additionalProperties", Ref("objectType")))),
            ("tableTypes", Node(
                ("description", "The table types the parameters take, by the key a parameter's tableType names (0.26). Given exactly when a parameter takes a table type."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Ref("tableType")))),
            ("xmlSchemaCollections", Node(
                ("description", "The xml schema collections the parameters and table types' columns are typed by, where the source gives their schemas, by the key an xmlSchemaCollection names (0.48). Given exactly when something names one."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Ref("xmlSchemaCollection")))),
            ("clrTypes", Node(
                ("description", "The CLR user-defined types the parameters and table types' columns are of, by the key a clrType names (0.48). Given exactly when something names one."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Ref("clrType")))),
            ("assemblies", Node(
                ("description", "The assemblies the CLR types' classes are in, and every one those reference that SQL Server doesn't provide itself, by name (0.48). Given exactly when clrTypes is."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Ref("assembly")))),
            ("declarations", Ref("declarations")),
            ("unknowns", ArrayOf(Ref("unknown"))),
            ("overrides", ArrayOf(Ref("override"))),
            ("folds", Node(
                ("description", "The folds the canonical value sets name, by name: how a collation compares a column's strings (0.20)."),
                ("type", "object"),
                ("additionalProperties", Ref("fold")))))),
        ("required", Names("irVersion", "source", "objects", "types", "unknowns", "overrides", "folds")),

        // A CLR type names its assembly, and an assembly is held only for a CLR type, so neither map is there without the other.
        ("dependentRequired", Node(("clrTypes", Names("assemblies")), ("assemblies", Names("clrTypes")))),
        ("additionalProperties", false),

        // A document of one database says nothing only a combined one says; one combining two names its baseline (Shapes).
        ("anyOf", new JsonArray(Shape(combined: false), Shape(combined: true))),

        // Labelled by content: inferred parameter content, a whole number, a step, a table type's column of JSON text, a declared compatibility level, a reason
        // of a null rule it added or an unknown that is refused exactly in a document labelled 0.49, a definition of a user's type in every one labelled 0.48 and in none before, and a side that says optional in every
        // one labelled 0.47 and in none labelled 0.46 (Labelled).
        ("allOf", new JsonArray(
            Labelled(IrDocument.ResetVersion, Node(("allOf", new JsonArray(NoOptionalSide(), NoDefinitions(), NoInferredContent(), NoWholeOrStep(), NoJsonTextColumn(), NoLevelCollationOrAssumption(), Ref("noNewNullRule"), Ref("noRefused"))))),
            Labelled(IrDocument.OptionalSideVersion, Node(("allOf", new JsonArray(Node(("not", NoOptionalSide())), NoDefinitions(), NoInferredContent(), NoWholeOrStep(), NoJsonTextColumn(), NoLevelCollationOrAssumption(), Ref("noNewNullRule"), Ref("noRefused"))))),
            Labelled(IrDocument.UserTypesVersion, Node(("allOf", new JsonArray(Node(("not", NoDefinitions())), NoInferredContent(), NoWholeOrStep(), NoJsonTextColumn(), NoLevelCollationOrAssumption(), Ref("noNewNullRule"), Ref("noRefused"))))),
            Labelled(IrDocument.CurrentVersion, Node(("not", Node(("allOf", new JsonArray(NoInferredContent(), NoWholeOrStep(), NoJsonTextColumn(), NoLevelCollationOrAssumption(), Ref("noNewNullRule"), Ref("noRefused"))))))))),
        ("$defs", Definitions()));

    /// <summary>What a type node of the kind <paramref name="kind"/> must say of its property <paramref name="property"/>.</summary>
    private static JsonObject WhenKind(string kind, (string Name, JsonNode Schema) property) => Node(
        ("if", Node(("type", "object"), ("properties", Node(("kind", Node(("const", kind))))), ("required", Names("kind")))),
        ("then", Node(("type", "object"), ("properties", Node((property.Name, property.Schema))))));

    /// <summary>What a document labelled <paramref name="version"/> must be.</summary>
    private static JsonObject Labelled(string version, JsonObject then) => Node(
        ("if", Node(("type", "object"), ("properties", Node(("irVersion", Node(("const", version))))), ("required", Names("irVersion")))),
        ("then", then));

    /// <summary>
    /// A document that holds no definition of an xml schema collection, a CLR type or an assembly: what one labelled 0.46 or 0.47
    /// is, and one labelled 0.48 isn't (docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md).
    /// </summary>
    private static JsonObject NoDefinitions() => Lacking("xmlSchemaCollections", "clrTypes", "assemblies");

    /// <summary>
    /// A document in which no parameter has inferred content or says why it hasn't: what a document labelled before 0.49 is, and one
    /// labelled 0.49 isn't (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md).
    /// </summary>
    private static JsonObject NoInferredContent()
    {
        var parameter = Lacking("inferredContent", "contentNotInferred");
        var obj = Node(("type", "object"), ("properties", Node(("parameters", Node(("type", "array"), ("items", parameter))))));
        var type = Node(("type", "object"), ("properties", Node(("fields", Node(("type", "array"), ("items", Lacking("mayBeRequired", "reads")))))));
        return Node(("type", "object"), ("properties", Node(("objects", Node(("type", "array"), ("items", obj))), ("types", Node(("type", "object"), ("additionalProperties", type))))));
    }

    /// <summary>
    /// A document in which no number is whole or has a step: what a document labelled before 0.49 is
    /// (docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md and
    /// docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md). A number is in a type node of a parameter, a result, a
    /// named type's field or a table type's column, each held to <c>noWholeOrStep</c>, which holds every node inside it too.
    /// </summary>
    private static JsonObject NoWholeOrStep()
    {
        var parameter = Node(("type", "object"), ("properties", Node(("type", Ref("noWholeOrStep")), ("content", Ref("noWholeOrStep")), ("inferredContent", Ref("noWholeOrStep")))));
        var result = Node(("type", "object"), ("properties", Node(("type", Ref("noWholeOrStep")))));
        var obj = Node(("type", "object"), ("properties", Node(("parameters", ArrayOf(parameter)), ("results", Node(("anyOf", new JsonArray(Node(("type", "null")), ArrayOf(result))))))));
        var field = Node(("type", "object"), ("properties", Node(("type", Ref("noWholeOrStep")))));
        var type = Node(("type", "object"), ("properties", Node(("fields", ArrayOf(field)))));
        var column = Node(("type", "object"), ("properties", Node(("type", Ref("noWholeOrStep")))));
        var tableType = Node(("type", "object"), ("properties", Node(("columns", ArrayOf(column)))));
        return Node(("type", "object"), ("properties", Node(
            ("objects", ArrayOf(obj)),
            ("types", Node(("type", "object"), ("additionalProperties", type))),
            ("tableTypes", Node(("type", "object"), ("additionalProperties", tableType))))));
    }

    /// <summary>
    /// A document in which no table type's column is JSON text: what a document labelled before 0.49 is
    /// (docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md).
    /// </summary>
    private static JsonObject NoJsonTextColumn()
    {
        var jsonText = Node(("type", "object"), ("properties", Node(("kind", Node(("const", "json-text"))))), ("required", Names("kind")));
        var column = Node(("type", "object"), ("properties", Node(("type", Node(("not", jsonText))))));
        var tableType = Node(("type", "object"), ("properties", Node(("columns", ArrayOf(column)))));
        return Node(("type", "object"), ("properties", Node(("tableTypes", Node(("type", "object"), ("additionalProperties", tableType))))));
    }

    /// <summary>
    /// A document whose source and baseline have no compatibility level declared, give no collation and name no assumption: what a document labelled before 0.49 is
    /// (docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md,
    /// docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md and
    /// docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md).
    /// </summary>
    private static JsonObject NoLevelCollationOrAssumption()
    {
        var source = Lacking("compatibilityLevel", "collation", "assumptions");
        source["properties"] = Node(("baseline", Lacking("compatibilityLevel", "collation", "assumptions")));
        return Node(("type", "object"), ("properties", Node(("source", source))));
    }

    /// <summary>
    /// A document in which no field's side says <c>optional</c>: what a document labelled 0.46 is, and one labelled 0.47 isn't
    /// (docs/decisions/0166-a-side-may-say-optional.md). Fields are only in the named object types, so every side is under them.
    /// </summary>
    private static JsonObject NoOptionalSide()
    {
        var optional = Node(("const", IrWireNames.Of(IrPresence.Optional)));
        var side = Node(("type", "object"), ("properties", Node(("presence", Node(("not", optional))))));
        var sides = Node(("type", "object"), ("additionalProperties", side));
        var field = Node(("type", "object"), ("properties", Node(("sides", sides))));
        var type = Node(("type", "object"), ("properties", Node(("fields", Node(("type", "array"), ("items", field))))));
        return Node(("type", "object"), ("properties", Node(("types", Node(("type", "object"), ("additionalProperties", type))))));
    }

    /// <summary>
    /// A document of one database, or one combining two. One combining two names its baseline's source. One of one database says
    /// nothing only a combined document says: no field has <c>sides</c>, and no reason is <c>not-in-both</c>. Either names its
    /// baseline's writer only when it names its own. What the reader checks that no branch can say is listed in the IR README's
    /// "Rules only the reader checks".
    /// </summary>
    private static JsonObject Shape(bool combined)
    {
        var notInBoth = Node(("not", Node(("const", IrWireNames.Of(IrNullRule.NotInBoth)))));
        JsonObject Reasons() => Node(("type", "array"), ("items", Node(("type", "object"), ("properties", Node(("rule", notInBoth.DeepClone()))))));

        // The document's own source: with its baseline exactly when combined, and its own writer whenever the baseline names its.
        var source = combined ? Node(("type", "object"), ("required", Names("baseline"))) : Lacking("baseline");
        source["anyOf"] = new JsonArray(
            Having("writtenBy"),
            Node(("not", Node(("type", "object"), ("properties", Node(("baseline", Having("writtenBy")))), ("required", Names("baseline"))))));
        var properties = Node(("source", source));
        if (!combined)
        {
            var field = Lacking("sides");
            field["properties"] = Node(("nullableBecause", Reasons()));
            properties.Add("types", Node(("type", "object"), ("additionalProperties", Node(("type", "object"), ("properties", Node(("fields", Node(("type", "array"), ("items", field)))))))));

            // Results are null when they can't be listed, so the rule holds of them only where they are an array.
            var result = Node(("type", "object"), ("properties", Node(("missingBecause", Reasons()))));
            var obj = Node(("type", "object"), ("properties", Node(("results", Node(("anyOf", new JsonArray(Node(("type", "null")), Node(("type", "array"), ("items", result)))))))));
            properties.Add("objects", Node(("type", "array"), ("items", obj)));
        }

        return Node(("type", "object"), ("properties", properties));
    }

    /// <summary>A source, with the properties every source has and those given (a document's own source has its baseline).</summary>
    private static JsonObject Source(string description, params (string Name, JsonNode Schema)[] more) => Apart(["path", "paths"], Together(["package", "sha256"], Closed(
        description,
        ["dialect"],
        [
            ("dialect", Text("The SQL dialect, such as tsql.")),
            ("writtenBy", Ref("build")),
            ("path", Text("Where the source was read from, as the config file names it: relative to its folder, /-separated (0.25). Left out when not known, and for a source read from several folders.")),
            ("paths", Node(
                ("description", "For a source read from several folders of scripts as one database, the folders, each by its name as found on disk relative to the config file's folder, /-separated, as the locations name it, sorted (0.32). Every location into the source's scripts is then relative to the config file's folder, and so begins with the folder listed, rather than relative to one folder read. Left out for a source read from one folder, a project or a package, which path names."),
                ("type", "array"),
                ("minItems", 2),
                ("uniqueItems", true),
                ("items", Node(("type", "string"), ("minLength", 1))))),
            ("package", Text("The file name of the package the source was read from, such as a DACPAC. Left out for a source that is not a package.")),
            ("sha256", Sha256("The SHA-256 of the package's bytes. Given exactly when package is.")),
            ("references", Node(
                ("description", "The packages the package refers to, found or not, sorted by name and then database. Left out when there are none."),
                ("type", "array"),
                ("minItems", 1),
                ("items", Ref("packageReference")))),
            ("builds", Node(
                ("description", "The packages the config file declared builds, of those the source read: its package and the references found, by the names they give them, sorted (0.31). Their primary keys and unique constraints are claimed on the user's word. Left out when none is declared."),
                ("type", "array"),
                ("minItems", 1),
                ("uniqueItems", true),
                ("items", Text("A package's file name, as package or a reference names it.")))),
            ("compatibilityLevel", Node(
                ("description", "The database's compatibility level as the config file declares it, such as 120, for a source that doesn't record one (0.49). Every claim assumes it. Left out when none is declared, and when the source records its own, which is used instead."),
                ("type", "integer"),
                ("minimum", 1),
                ("maximum", int.MaxValue))),
            ("collation", Node(
                ("description", "The database's default collation, such as Latin1_General_100_CI_AS (0.49), whose code page decides which characters a char or varchar keeps. Given only where a parameter is one, or a key of a parameter's JSON is read as one without a collation of its own. In a document that has one, leaving it out says that it isn't known; in any other, that nothing needs it."),
                ("type", "string"),
                ("minLength", 1))),
            ("assumptions", Node(
                ("description", "What the config file has the tool assume of the database, though the server doesn't promise it, by the dialect's name for each, such as scansFindEachKeyOnce, sorted (0.49). The claims rest on each. Left out when nothing is assumed."),
                ("type", "array"),
                ("minItems", 1),
                ("uniqueItems", true),
                ("items", Node(("description", "An assumption's name."), ("type", "string"), ("minLength", 1))))),
            ("session", Node(
                ("description", "The options the callers' sessions are declared to set, by the dialect's name for each: true for on, false for off. Left out when none is declared."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Node(("type", "boolean"))))),
            ("files", Node(
                ("description", "The SHA-256 of each script file the document's locations point into, by its path as a location writes it (relative to the folder read, or to the config file's folder when paths is given), of its text with LF line endings in UTF-8 (0.25). Left out when there are none."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Sha256("The file's SHA-256.")))),
            .. more,
        ])));

    private static JsonObject Definitions() => Node(
        ("build", Closed(
            "The build of the tool that wrote the source's claims (0.30). Every document the command line writes names its own; one a program writes through the library may leave it out, and a baseline's is left out when not known. A document that names its baseline's names its own.",
            ["version"],
            ("version", Node(("description", "The tool's version, as it says it, without the commit."), ("type", "string"), ("minLength", 1))),
            ("commit", Node(("description", "The whole commit the build was made from; left out when the build didn't know it."), ("type", "string"), ("pattern", "^[0-9a-f]{40}([0-9a-f]{24})?$"))))),
        ("packageReference", Closed(
            "A package the source's package refers to.",
            ["package"],
            ("package", Text("Its file name, as the referring package names it.")),
            ("sha256", Sha256("The SHA-256 of the package read for it; left out when none was found.")),
            ("database", Text("Left out for the same database; otherwise the other database, by name or SQLCMD variable, as the reference names it.")))),
        ("object", RunsText(Closed(
            "A typed object: a procedure of the database, or a query file of the application.",
            ["id", "name", "kind", "at", "returnsCode", "parameters", "results"],
            ("id", Text("Its identity: a procedure's name in the database, or a query file's path relative to its config file's folder.")),
            ("name", Text("The name settled for generated code.")),
            ("kind", Vocabulary<IrObjectKind>(IrWireNames.Of)),
            ("at", Text("Where it is defined, as path:line:column.")),
            ("description", Description("The database's description of the procedure (0.33), from an extended property; left out when it has none.")),
            ("text", Text("What a query runs, as one batch, with LF line endings; only a query has it, and a query always does.")),
            ("returnsCode", Flag("Whether a call may end with a return code other than 0.")),
            ("parameters", ArrayOf(Ref("parameter"))),
            ("results", Node(
                ("description", "Its result sets in order, or null when they cannot be listed; named all or none."),
                ("anyOf", new JsonArray(
                    Node(("type", "null")),
                    ArrayOf(ResultNamed(true)),
                    ArrayOf(ResultNamed(false))))))))),
        ("parameter", NullArgument(Closed(
            "A declared parameter.",
            ["name", "type", "hasDefault", "output"],
            ("name", Text("Its name as declared, with its sigil.")),
            ("description", Description("The database's description of the parameter (0.33), from an extended property; left out when it has none.")),
            ("type", Ref("type")),
            ("tableType", Text("For a table-valued parameter (0.26), the key of its type's definition in tableTypes; left out for any other.")),
            ("xmlSchemaCollection", Text("For a parameter of xml typed by a collection whose definition the document holds (0.48), the key of that definition in xmlSchemaCollections; left out for any other.")),
            ("clrType", Text("For a parameter of a CLR user-defined type whose definition the document holds (0.48), the key of that definition in clrTypes; left out for any other.")),
            ("content", Node(
                ("description", "For a parameter declared to hold JSON of a schema (0.37), what a non-null value of it parses to, as declared; left out for any other."),
                ("$ref", "#/$defs/type"))),
            ("inferredContent", Node(
                ("description", "For a parameter no declaration covers whose every use is a read of it as JSON that inference follows (0.49), what a non-null value of it parses to, as those reads take it; never beside content, and left out for any other."),
                ("$ref", "#/$defs/type"))),
            ("contentNotInferred", Ref("contentNotInferred")),
            ("hasDefault", Flag("Whether the caller may omit it.")),
            ("output", Flag("Whether it is an output parameter.")),
            ("refusesNull", Node(("description", "True when a NULL argument fails every call (0.43), given with refusedBy, and never written false: left out, the parameter may be NULL."), ("const", true))),
            ("refusedBy", Node(
                ("description", "When refusesNull is true (0.43), each statement that ends a path a NULL argument takes with an error, in the order of the body: at least one."),
                ("type", "array"),
                ("items", Ref("refusal")),
                ("minItems", 1))),
            ("acceptedBecause", Node(
                ("description", "When the body tests the parameter for NULL but a NULL may still not fail the call (0.43), why: reasons of the rule null-accepted. Never beside refusesNull; it explains, and claims nothing its absence doesn't."),
                ("type", "array"),
                ("items", Ref("acceptedNull")),
                ("minItems", 1))),
            ("defaultRefused", Node(("description", "For a refused parameter (refusesNull) whose declared default is the literal NULL (0.45): a call that leaves it out sends NULL and fails, so it may not be left out. Written only there: its absence says nothing of what the default is."), ("const", true)))))),
        ("refusal", Closed(
            "A statement that ends a path a NULL argument takes with an error the caller is handed (0.43). For people: only refusesNull is compared.",
            ["at", "error"],
            ("at", Text("Where the statement is, as path:line:column.")),
            ("error", Text("The statement and its error in words from the SQL: THROW 50001, THROW, or RAISERROR severity 16.")))),
        ("acceptedNull", Closed(
            "Why a NULL argument for a parameter the body tests for NULL may not fail the call (0.43).",
            ["rule", "at"],
            ("rule", Node(("const", IrWireNames.Of(IrNullRule.NullAccepted)))),
            ("at", Text("The statement a NULL's path reaches that lets it through, as path:line:column.")),
            ("detail", Text("What happens there, in words.")))),
        ("declarations", MinProperties(Closed(
            "What the document declares JSON to be (0.28, 0.36, 0.37, 0.40): each list a person's declarations of one kind, with the files each read. Left out when nothing is declared, and each list in it left out when empty.",
            [],
            ("columns", Node(
                ("description", "The columns the config file declares to hold JSON of a schema, sorted by column (0.28)."),
                ("type", "array"),
                ("minItems", 1),
                ("items", Ref("columnDeclaration")))),
            ("endpoints", Node(
                ("description", "The external REST endpoints the config file declares a response for, sorted by method and then url (0.36)."),
                ("type", "array"),
                ("minItems", 1),
                ("items", Ref("endpointDeclaration")))),
            ("parameters", Node(
                ("description", "The procedures' and functions' parameters declared to hold JSON of a schema, sorted by parameter (0.37)."),
                ("type", "array"),
                ("minItems", 1),
                ("items", Ref("parameterDeclaration")))),
            ("functions", Node(
                ("description", "The CLR functions' values and table functions' columns declared to return JSON of a schema, sorted by function and then column, a value before any column (0.40)."),
                ("type", "array"),
                ("minItems", 1),
                ("items", Ref("functionDeclaration"))))), 1)),
        ("result", RowsetOfRows(BothAgreeing(
            Closed(
                "One result set.",
                ["encoding", "type", "mayBeAbsent", "mayBeMissing", "cardinality"],
                ("name", SetName("The set's name, a key of the object its function returns; left out when the object's sets are unnamed, and given for all of them or none.")),
                ("encoding", Vocabulary<IrEncoding>(IrWireNames.Of)),
                ("type", Ref("type")),
                ("mayBeAbsent", Flag("Whether the result can arrive with no value at all, as FOR JSON over no rows does, though its set arrives.")),
                ("absentBecause", ReasonsOf("Why the result can arrive with no value at all: no-rows.", IrNullRule.NoRows)),
                ("mayBeMissing", Flag("Whether the result set may be missing from what arrives, so that the sets after it arrive in its place.")),
                ("missingBecause", ReasonsOf("Why the result set may be missing: not-run, not-in-both or declared.", IrNullRule.NotRun, IrNullRule.NotInBoth, IrNullRule.Declared)),
                ("cardinality", Vocabulary<IrCardinality>(IrWireNames.Of))),
            ("mayBeAbsent", "absentBecause"),
            ("mayBeMissing", "missingBecause")))),
        ("rows", Node(
            ("description", "What a rowset's type is: one statement's rows, or a union of several statements' when paths differ."),
            ("anyOf", new JsonArray(Ref("statementRows"), OfKind("union", ("variants", Node(("type", "array"), ("items", Ref("statementRows"))))))))),
        ("statementRows", Node(
            ("description", "One statement's rows: an array of a named object type or of an unknown, an unknown, or what the config file declared them to be."),
            ("anyOf", new JsonArray(OfKind("array", ("items", Node(("anyOf", new JsonArray(Ref("ref"), Ref("unknownType")))))), Ref("unknownType"), Ref("declaredType"))))),
        ("declaredType", Node(
            ("description", "A type the config file declared, or arrays of one."),
            ("anyOf", new JsonArray(Ref("import"), OfKind("array", ("items", Ref("declaredType"))))))),
        ("objectType", ColumnsOfATableType(Closed(
            "A named object type.",
            ["kind", "fields"],
            ("kind", Node(("const", "object"))),
            ("recursive", Flag("Whether the type refers to itself; left out when it doesn't.")),
            ("nameDeclared", Flag("Whether the config file gave the type its name; left out when the naming rules did.")),
            ("open", Flag("Whether its values may hold keys it doesn't list, of any value (0.28): JSON a column is declared to hold; left out when they hold only its fields' keys.")),
            ("identity", Ref("identity")),
            ("fields", ArrayOf(Ref("field")))))),
        ("identity", Identity()),
        ("tableType", Closed(
            "A table type's definition (0.26): what a table-valued parameter of it takes.",
            ["schema", "name", "at", "columns", "keys", "checks"],
            ("schema", Text("The schema it is defined in.")),
            ("name", Text("Its name within its schema.")),
            ("at", Text("Where it is defined, as path:line:column.")),
            ("columns", Node(
                ("description", "Its columns in the order declared, which is the order a client sends them in."),
                ("type", "array"),
                ("minItems", 1),
                ("items", Ref("tableColumn")))),
            ("keys", ArrayOf(Ref("tableKey"))),
            ("checks", Node(
                ("description", "Its CHECK constraints' conditions, each as written, on one line."),
                ("type", "array"),
                ("items", Node(("type", "string"))))))),
        ("tableColumn", TableColumn()),
        ("xmlSchemaCollection", Closed(
            "An xml schema collection's definition (0.48): each of its schema documents, as the digest of a canonical form.",
            ["schema", "name", "at", "schemas"],
            ("schema", Text("The schema it is defined in.")),
            ("name", Text("Its name within its schema.")),
            ("at", Text("Where it is created, as path:line:column.")),
            ("schemas", Node(
                ("description", "Its schema documents in the order given: those it was created with, then those each ALTER XML SCHEMA COLLECTION ... ADD gave it."),
                ("type", "array"),
                ("minItems", 1),
                ("items", Ref("xmlSchema")))))),
        ("contentNotInferred", Closed(
            "For a parameter the body reads as JSON whose JSON isn't inferred (0.49), the first use that stops it; never beside content or inferredContent, and left out for any other.",
            ["because", "detail", "at"],
            ("because", Node(("description", "What kind of use it is."), ("enum", Names(IrWireNames.Of(IrNotInferredBecause.OtherUse), IrWireNames.Of(IrNotInferredBecause.IsJsonTest), IrWireNames.Of(IrNotInferredBecause.PathNotRead), IrWireNames.Of(IrNotInferredBecause.Callee))))),
            ("detail", Text("The use, in words.")),
            ("at", Text("Where it is, as path:line:column.")))),
        ("xmlSchema", Closed(
            "One schema document of a collection (0.48).",
            ["targetNamespace", "sha256"],
            ("targetNamespace", Text("Its targetNamespace, empty when it has none.")),
            ("sha256", Sha256("The SHA-256 of its canonical form, in lower-case hexadecimal.")))),
        ("clrType", Closed(
            "A CLR user-defined type's definition (0.48): the assembly and class its values come from.",
            ["schema", "name", "at", "assembly", "class"],
            ("schema", Text("The schema it is defined in.")),
            ("name", Text("Its name within its schema.")),
            ("at", Text("Where it is created, as path:line:column.")),
            ("assembly", Text("The name of the assembly its class is in, a key of assemblies.")),
            ("class", Text("Its class, with its namespace.")))),
        ("assembly", Closed(
            "An assembly a CLR type's class is in, or one such an assembly references (0.48). A document that holds a CLR type holds every assembly its values come from.",
            ["at", "version", "sha256", "permissionSet", "references"],
            ("at", Text("Where it is created, as path:line:column.")),
            ("version", Text("Its version, as its own metadata gives it.")),
            ("sha256", Sha256("The SHA-256 of its bytes, in lower-case hexadecimal.")),
            ("permissionSet", Vocabulary<IrPermissionSet>(IrWireNames.Of)),
            ("references", Node(
                ("description", "The assemblies it references that SQL Server doesn't provide itself, by name, sorted by ordinal order: each a key of assemblies."),
                ("type", "array"),
                ("items", Node(("type", "string"))))))),
        ("tableKey", Closed(
            "A key of a table type: columns whose values no two rows may share.",
            ["columns"],
            ("columns", Node(("type", "array"), ("minItems", 1), ("items", Node(("type", "string"))))),
            ("ignoresDuplicates", Flag("Whether a row whose key another has is dropped without an error; left out when false.")))),
        ("field", Named(Agreeing(
            Closed(
                "A field of an object type.",
                ["type", "presence", "nullable"],
                ("name", Text("The key or column name; left out for a result column without one, which says it is unnamed.")),
                ("unnamed", Node(("description", "A result column without a name, which SQL Server sends with the empty name and describes with none (0.44): it is a column of a rowset's row, read by its place, and has no name. Left out for a field with a name."), ("const", true))),
                ("description", Description("The database's description of the one column the field is, unchanged (0.33), from an extended property; left out when it has none, and for a field derived from several columns or an expression.")),
                ("type", Ref("type")),
                ("presence", Vocabulary<IrPresence>(IrWireNames.Of)),
                ("mayBeRequired", Node(("description", "For an optional key of a parameter's inferred JSON (0.49): a strict read would require it, where none is certain to run, so a value without it may fail. Left out when false."), ("const", true))),
                ("nullable", Flag("Whether the value can be null.")),
                ("nullableBecause", Ref("reasons")),
                ("reads", Node(
                    ("description", "For a key of a parameter's inferred JSON (0.49): each way the procedure reads its value as a scalar, no two alike, sorted by how, then by SQL type and then by collation. Left out for every other field and for a key read only as an object or an array. On a key that takes a scalar, a list left out means that the reads aren't given, never that there are none."),
                    ("type", "array"),
                    ("items", Ref("keyRead")),
                    ("minItems", 1))),
                ("from", Ref("from")),
                ("sides", Sides())),
            "nullable",
            "nullableBecause"))),
        ("from", Node(
            ("description", "The table columns a value is read from, in the order the SQL first reads them (0.25). Left out when it reads none directly."),
            ("type", "array"),
            ("items", Ref("sourceColumn")),
            ("minItems", 1))),
        ("keyRead", KeyRead()),
        ("sourceColumn", Closed(
            "A table column a value is read from (0.25).",
            ["column", "at"],
            ("column", Text("The column, as schema.table.column.")),
            ("sql", Text("The column's type as a scalar's sql is written; left out when it is not a scalar the IR types.")),
            ("at", Text("Where the column is declared, as path:line:column.")))),
        ("side", Agreeing(
            Closed(
                "A field as one of the two combined databases gives it (0.25). Optional (0.47) where that database may leave the key out whatever its value.",
                ["presence", "nullable"],
                ("presence", Vocabulary<IrPresence>(IrWireNames.Of)),
                ("nullable", Flag("Whether that database's value can be null.")),
                ("nullableBecause", Ref("reasons")),
                ("sql", Text("The value's SQL type there, when it is a scalar.")),
                ("from", Ref("from"))),
            "nullable",
            "nullableBecause")),
        ("reasons", Node(
            ("description", "Why a value can be null, or a result absent: at least one reason."),
            ("type", "array"),
            ("items", Ref("reason")),
            ("minItems", 1))),
        ("reason", Closed(
            "One reason a value can be null. A parameter's reason null-accepted is an acceptedNull, and no other value's.",
            ["rule", "at"],
            ("rule", Vocabulary(IrWireNames.Of, IrNullRule.NullAccepted)),
            ("at", Text("What the rule applies to: a column or a source location.")),
            ("detail", Text("What makes it so, in words, when there is more to say than the rule (0.29): for a value read from JSON at a path, the steps that may find nothing or null.")))),
        ("type", Node(
            ("description", "A type node: a reference to a named type, or a kind."),
            ("anyOf", new JsonArray([.. TypeNodes.Select(Ref)])))),
        ("ref", Closed("A reference to a named object type.", ["ref"], ("ref", Text("The type's name in types.")))),
        ("scalar", Scalar()),
        ("length", Closed(
            "A string's length: a maximum (maxLength) or a fixed length (length).",
            ["value", "unit", "from"],
            ("value", Integer()),
            ("unit", Vocabulary<IrLengthUnit>(IrWireNames.Of)),
            ("encoding", Vocabulary(IrWireNames.Of, IrByteEncoding.Unknown)),
            ("from", Ref("factSource")))),
        ("minLength", Closed(
            "A string's minimum length, in UTF-16 code units, or (0.29) in code points when its unit says so.",
            ["value", "from"],
            ("value", Integer()),
            ("unit", Node(("description", "What value counts when not UTF-16 code units (0.29)."), ("const", IrWireNames.Of(IrLengthUnit.CodePoints)))),
            ("from", Ref("factSource")))),
        ("digits", Closed(
            "A decimal's precision and scale.",
            ["precision", "scale", "from"],
            ("precision", Integer()),
            ("scale", Integer()),
            ("from", Ref("factSource")))),
        ("noNewNullRule", Node(
            ("description", "A value in which no reason's rule is key-unusable or proposed-row, nor in any value inside it: what a document labelled before 0.49 is (docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md, docs/decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md). Every property named rule in the IR is a null rule, so this holds of every one."),
            ("allOf", new JsonArray(
                Node(
                    ("if", Node(("type", "object"))),
                    ("then", Node(
                        ("type", "object"),
                        ("properties", Node(("rule", Node(("not", Node(("enum", Names([.. IrDocument.NewNullRules.Select(IrWireNames.Of)])))))))),
                        ("additionalProperties", Ref("noNewNullRule"))))),
                Node(
                    ("if", Node(("type", "array"))),
                    ("then", Node(("type", "array"), ("items", Ref("noNewNullRule"))))))))),
        ("noRefused", Node(
            ("description", "A value in which no unknown's reason is refused, nor in any value inside it: what a document labelled before 0.49 is (docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md). Every property named reason in the IR is an unknown's reason, so this needs no path to one."),
            ("allOf", new JsonArray(
                Node(
                    ("if", Node(("type", "object"))),
                    ("then", Node(
                        ("type", "object"),
                        ("properties", Node(("reason", Node(("not", Node(("const", IrWireNames.Of(IrUnknownReason.Refused)))))))),
                        ("additionalProperties", Ref("noRefused"))))),
                Node(
                    ("if", Node(("type", "array"))),
                    ("then", Node(("type", "array"), ("items", Ref("noRefused"))))))))),
        ("noWholeOrStep", Node(
            ("description", "A type node in which no number is whole or has a step, nor in any node inside it: what each type node of a document labelled before 0.49 is."),
            ("type", "object"),
            ("not", AnyHaving(["whole", "step"])),
            ("allOf", new JsonArray(
                WhenKind("array", ("items", Ref("noWholeOrStep"))),
                WhenKind("tuple", ("items", ArrayOf(Node(("type", "object"), ("properties", Node(("type", Ref("noWholeOrStep")))))))),
                WhenKind("record", ("values", Ref("noWholeOrStep"))),
                WhenKind("union", ("variants", ArrayOf(Ref("noWholeOrStep")))),
                WhenKind("json-text", ("content", Ref("noWholeOrStep"))))))),
        ("whole", Closed(
            "That a number is a whole number, of any size (0.49): its fractional part is zero. It states no range.",
            ["from"],
            ("from", Ref("factSource")))),
        ("step", Closed(
            "That a number is a multiple of a step (0.49): the value divided by it is a whole number, exactly. The step is above 0, exact decimal text written as a JSON number in plain form (no exponent), which a reader must not round.",
            ["value", "from"],
            ("value", Node(("type", "number"), ("exclusiveMinimum", 0))),
            ("from", Ref("factSource")))),
        ("bound", Closed(
            "A bound on a number: exact decimal text written as a JSON number, in plain form (no exponent), which a reader must not round. JSON Schema can't check a number's form; the reader refuses any other.",
            ["value", "inclusive", "from"],
            ("value", Node(("type", "number"))),
            ("inclusive", Flag("Whether the bound itself is allowed.")),
            ("from", Ref("factSource")))),
        ("values", FoldAgreeing(Closed(
            "A set the value is drawn from.",
            ["match", "items", "from"],
            ("match", Vocabulary<IrValueMatchName>(IrWireNames.Of)),
            ("items", Node(
                ("description", "The values: strings, or numbers in plain decimal form (no exponent), which JSON Schema can't check and the reader does."),
                ("type", "array"),
                ("items", Node(("anyOf", new JsonArray(Node(("type", "string")), Node(("type", "number")))))))),
            ("from", ArrayOf(Ref("factSource"))),
            ("fold", Text("The name of the fold in folds that gives a value's canonical form: present exactly when the match is canonical."))))),
        ("fold", Closed(
            "How a collation compares a column's strings. A string's canonical form drops each character of ignored, puts a class's name in place of each character of that class, keeps every other character, and then drops trailing spaces (U+0020), in that order.",
            ["ignored", "classes"],
            ("ignored", Text("The characters ignored, in ordinal order.")),
            ("classes", Node(
                ("description", "The characters of each class, in ordinal order, by the class's name, which is what they become."),
                ("type", "object"),
                ("additionalProperties", Node(("type", "string"), ("minLength", 1))))))),
        ("factSource", FactSource()),
        ("array", NonNullOnlyWhereNullable(Agreeing(
            Closed(
                "An array of items.",
                ["kind", "items"],
                ("kind", Node(("const", "array"))),
                ("items", Ref("type")),
                ("itemsNullable", Flag("Whether an item can be null; left out when none can.")),
                ("itemsNullableBecause", Ref("reasons")),
                ("itemsMayBeNonNull", Node(("description", "For an array of a parameter's inferred JSON (0.49) whose items may be null: a strict read would fail on a null item, where none is certain to run. Left out when false."), ("const", true))),
                ("minItems", Integer()),
                ("maxItems", Integer())),
            "itemsNullable",
            "itemsNullableBecause",
            flagOptional: true))),
        ("tuple", Closed(
            "An array of a fixed length whose every position has its own type.",
            ["kind", "items"],
            ("kind", Node(("const", "tuple"))),
            ("items", ArrayOf(Ref("element"))))),
        ("element", Agreeing(
            Closed(
                "One position of a tuple.",
                ["type", "nullable"],
                ("type", Ref("type")),
                ("nullable", Flag("Whether the element can be null.")),
                ("nullableBecause", Ref("reasons"))),
            "nullable",
            "nullableBecause")),
        ("record", Agreeing(
            Closed(
                "An object whose keys are data, every value of one type.",
                ["kind", "values", "valuesNullable"],
                ("kind", Node(("const", "record"))),
                ("values", Ref("type")),
                ("valuesNullable", Flag("Whether a value can be null.")),
                ("valuesNullableBecause", Ref("reasons"))),
            "valuesNullable",
            "valuesNullableBecause")),
        ("union", Closed(
            "A value that has one of several types.",
            ["kind", "variants"],
            ("kind", Node(("const", "union"))),
            ("variants", Node(("type", "array"), ("items", Ref("type")), ("minItems", 2))))),
        ("jsonText", Closed(
            "A string that holds JSON, with what it parses to when that is known.",
            ["kind"],
            ("kind", Node(("const", "json-text"))),
            ("content", Ref("type")))),
        ("anyJson", Closed(
            "Any JSON value (0.28): an object, an array, a string, a number, a boolean or null, of any content.",
            ["kind"],
            ("kind", Node(("const", "any-json"))),
            ("objectOrArray", Flag("Whether it is only ever an object or an array; left out when it may be any JSON value.")))),
        ("columnDeclaration", Closed(
            "A column the config file declares to hold JSON of a schema (0.28).",
            ["column", "schema", "files"],
            ("column", Text("The column, as schema.table.column.")),
            ("schema", Text("The schema file, relative to the folder of the config file, /-separated.")),
            ("pointer", Text("The JSON Pointer to the schema used inside the file, when not the whole file.")),
            ("files", Node(
                ("description", "The SHA-256 of every schema file the declaration read, by its path, written as schema is."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Node(("type", "string"), ("pattern", "^[0-9a-f]{64}$"))))))),
        ("endpointDeclaration", Closed(
            "An external REST endpoint the config file declares a response for (0.36): the type of the body a call of sp_invoke_external_rest_endpoint reads into result.",
            ["method", "url", "schema", "files"],
            ("method", Node(("description", "The HTTP method."), ("enum", Names([.. IrEndpointDeclaration.Methods])))),
            ("url", Text("The URL as the declaration writes it, each {name} standing for one segment of its path or one value of its query.")),
            ("schema", Text("The schema file, relative to the folder of the config file, /-separated; for an operation of a service's document, the document as the config file names it, which may be a URL.")),
            ("pointer", Text("The JSON Pointer to the schema used inside the file, when not the whole file; for an operation of a service's document, its responses.")),
            ("files", Node(
                ("description", "The SHA-256 of every schema file the declaration read, by its path, written as schema is; for an operation, every document it read, a URL by the URL."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Node(("type", "string"), ("pattern", "^[0-9a-f]{64}$"))))),
            ("document", Ref("serviceDocument")))),
        ("serviceDocument", Closed(
            "The service an endpoint is an operation of (0.42), when it is one of the service's OpenAPI document rather than declared in endpoints; the endpoint's schema is then the document.",
            ["url", "openapi"],
            ("url", Text("The service's URL, as the SQL calls it, which each of the document's paths follows.")),
            ("openapi", Text("The OpenAPI document as the config file names it: a file relative to its folder, /-separated, or a URL.")))),
        ("parameterDeclaration", Closed(
            "A procedure's or function's parameter declared to hold JSON of a schema (0.37): a claim about every caller, which the body's reads of it take as given.",
            ["parameter", "schema", "files"],
            ("parameter", Text("The parameter, as schema.object.@name, a part that holds a dot or a bracket in brackets.")),
            ("schema", Text("The schema file, relative to the folder of the config file, /-separated.")),
            ("pointer", Text("The JSON Pointer to the schema used inside the file, when not the whole file.")),
            ("files", Node(
                ("description", "The SHA-256 of every schema file the declaration read, by its path, written as schema is."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Node(("type", "string"), ("pattern", "^[0-9a-f]{64}$"))))))),
        ("functionDeclaration", Closed(
            "JSON a CLR function is declared to return (0.40): a scalar function's value, or a table function's column. A claim about the function's .NET code, which the generated code checks on every value; NULL stays the value's own.",
            ["function", "schema", "files"],
            ("function", Text("The function, as schema.function, a part that holds a dot or a bracket in brackets.")),
            ("column", Text("The table function's column; left out for a scalar function's value.")),
            ("schema", Text("The schema file, relative to the folder of the config file, /-separated.")),
            ("pointer", Text("The JSON Pointer to the schema used inside the file, when not the whole file.")),
            ("files", Node(
                ("description", "The SHA-256 of every schema file the declaration read, by its path, written as schema is."),
                ("type", "object"),
                ("minProperties", 1),
                ("additionalProperties", Node(("type", "string"), ("pattern", "^[0-9a-f]{64}$"))))))),
        ("import", Closed(
            "A schema the application already has, which the config file declared.",
            ["kind", "name", "from"],
            ("kind", Node(("const", "import"))),
            ("name", Text("The exported name.")),
            ("from", Text("The module it is exported by.")))),
        ("unknownType", Closed(
            "A value whose type is not known.",
            ["kind", "reason"],
            ("kind", Node(("const", "unknown"))),
            ("reason", Vocabulary<IrUnknownReason>(IrWireNames.Of)))),
        ("unknown", Closed(
            "A place whose claim rests on something that could not be typed: its type is unknown, or its type is known and it may be null because of the unknown.",
            ["object", "path", "reason", "detail", "at"],
            ("object", Text("The id of the object it belongs to.")),
            ("path", Text("Where in the object, in the IR's path syntax.")),
            ("reason", Vocabulary<IrUnknownReason>(IrWireNames.Of)),
            ("detail", Text("A human-readable explanation.")),
            ("at", Text("The source location of the construct.")))),
        ("override", Closed(
            "A claim the config file made rather than inference.",
            ["object", "path", "setting"],
            ("object", Text("The id of the object it applies to.")),
            ("path", Text("Where in the object, in the IR's path syntax.")),
            ("setting", Vocabulary<IrOverrideSetting>(IrWireNames.Of)),
            ("via", Text("What the claim rests on, when not the object's own declaration: the procedure whose declared results it includes, or (0.28) the declared column it reads.")),
            ("why", Text("The reason given in the config file.")))));

    /// <summary>A scalar: its kind and format, its SQL type, and its facets beside them.</summary>
    private static JsonObject Scalar()
    {
        var scalar = Closed(
            "A scalar with its logical kind, the SQL type it came from, and its facets.",
            ["kind"],
            ("kind", Vocabulary<IrScalarKind>(IrWireNames.Of)),
            ("format", Vocabulary<IrFormat>(IrWireNames.Of)),
            ("sql", Text("The source's own type, as written.")),
            ("length", Ref("length")),
            ("maxLength", Ref("length")),
            ("minLength", Ref("minLength")),
            ("digits", Ref("digits")),
            ("min", Ref("bound")),
            ("max", Ref("bound")),
            ("values", Ref("values")),
            ("whole", Ref("whole")),
            ("step", Ref("step")));

        // A length is fixed or a maximum, never both.
        scalar.Add("not", Having("length", "maxLength"));

        // Only a number is whole or has a step (0.49).
        JsonObject NumberOnly() => Node(("type", "object"), ("properties", Node(("kind", Node(("const", IrWireNames.Of(IrScalarKind.Number)))))));
        scalar.Add("dependentSchemas", Node(("whole", NumberOnly()), ("step", NumberOnly())));

        // A binary value (0.27) has no format, and of the facets only a length, counted in bytes with no encoding. An XML value
        // (0.34) has no format and no facets. Any other kind is held to neither rule.
        var bytes = IrWireNames.Of(IrScalarKind.Bytes);
        var xml = IrWireNames.Of(IrScalarKind.Xml);
        var unit = Node(("const", IrWireNames.Of(IrLengthUnit.Bytes)));
        JsonObject InBytes() => Node(("type", "object"), ("properties", Node(("unit", unit.DeepClone()))), ("not", Having("encoding")));
        string[] others = ["format", "minLength", "digits", "min", "max", "values"];
        var neither = Node(("properties", Node(("kind", Node(("not", Node(("enum", Names(bytes, xml)))))))));
        var asBytes = Node(("type", "object"), ("not", AnyHaving(others)), ("properties", Node(("kind", Node(("const", bytes))), ("length", InBytes()), ("maxLength", InBytes()))));
        var asXml = Node(("type", "object"), ("not", AnyHaving(["length", "maxLength", .. others])), ("properties", Node(("kind", Node(("const", xml))))));
        scalar.Add("anyOf", new JsonArray(neither, asBytes, asXml));
        return scalar;
    }

    /// <summary>A parameter or column whose type is xml typed by a collection, which alone names its collection's definition.</summary>
    private static JsonObject TypedXml() => Node(
        ("type", "object"),
        ("properties", Node(("type", Node(
            ("type", "object"),
            ("properties", Node(("kind", Node(("const", IrWireNames.Of(IrScalarKind.Xml)))), ("sql", Node(("type", "string"), ("pattern", "^xml\\(.+\\)$"))))),
            ("required", Names("kind", "sql")))))),
        ("required", Names("type")));

    /// <summary>A table type's column, whose type a computed column alone may leave out.</summary>
    private static JsonObject TableColumn()
    {
        var column = Closed(
            "A column of a table type.",
            ["name", "nullable"],
            ("name", Text("Its name as declared.")),
            ("sql", Text("Its type as the database spells it; left out only for a computed column.")),
            ("type", Node(
                ("description", "Its type: a scalar, or for a column of json or vector(n) JSON text (0.49), as a parameter of that type is; left out when it isn't modelled."),
                ("anyOf", new JsonArray(Ref("scalar"), Ref("jsonText"))))),
            ("nullable", Flag("Whether a row may hold NULL in it.")),
            ("generated", Vocabulary<IrColumnGeneration>(IrWireNames.Of)),
            ("collation", Text("The collation its strings compare under, when known; left out otherwise.")),
            ("xmlSchemaCollection", Text("For a column of xml typed by a collection whose definition the document holds (0.48), the key of that definition in xmlSchemaCollections; left out otherwise.")),
            ("clrType", Text("For a column of a CLR user-defined type whose definition the document holds (0.48), the key of that definition in clrTypes; left out otherwise.")));
        column.Add("dependentSchemas", Node(
            ("xmlSchemaCollection", TypedXml()),
            ("clrType", Node(("type", "object"), ("properties", Node(("sql", Node(("type", "string"))))), ("required", Names("sql")), ("not", AnyHaving(["type", "xmlSchemaCollection"]))))));
        column.Add("anyOf", new JsonArray(
            Having("sql"),
            Node(("properties", Node(("generated", Node(("const", IrWireNames.Of(IrColumnGeneration.Computed)))))), ("required", Names("generated")))));
        return column;
    }

    /// <summary>A type's identity: one owner, keyed by its kind, beside the path.</summary>
    private static JsonObject Identity()
    {
        var owners = Enum.GetValues<IrTypeOwner>().Select(IrWireNames.Of).ToList();
        var identity = Closed(
            "Where a type comes from: the database object it belongs to, keyed by the object's kind, and the path to it there.",
            ["path"],
            [.. owners.Select(o => (o, (JsonNode)Text($"The {o} the type belongs to."))), ("path", Text("The path to the type, in the IR's path syntax."))]);
        identity.Add("maxProperties", 2);
        identity.Add("anyOf", new JsonArray([.. owners.Select(o => Having(o))]));
        return identity;
    }

    /// <summary>Where a fact came from: one property, named for the kind of source, holding its ref.</summary>
    private static JsonObject FactSource()
    {
        var kinds = Enum.GetValues<IrFactSourceKind>().Select(IrWireNames.Of).ToList();
        var source = Closed(
            "Where a fact came from: one property, named for the kind of source, whose value is the type's or constraint's name or a location.",
            [],
            [.. kinds.Select(k => (k, (JsonNode)Text($"The {k} the fact came from.")))]);
        source.Add("maxProperties", 1);
        source.Add("anyOf", new JsonArray([.. kinds.Select(k => Having(k))]));
        return source;
    }

    /// <summary>Holds a value set's fold to its match: named when the match is canonical, and left out otherwise.</summary>
    private static JsonObject FoldAgreeing(JsonObject schema)
    {
        // Each property named as well as required, as Having does, for a validator's strict mode.
        var canonicalMatch = Node(("const", IrWireNames.Of(IrValueMatchName.Canonical)));
        var canonical = Node(("type", "object"), ("properties", Node(("match", canonicalMatch), ("fold", true))), ("required", Names("match", "fold")));
        var other = Node(("type", "object"), ("properties", Node(("match", Node(("not", canonicalMatch.DeepClone()))))), ("required", Names("match")), ("not", Having("fold")));
        schema.Add("anyOf", new JsonArray(canonical, other));
        return schema;
    }

    /// <summary>A result whose encoding is <c>rowset</c> has a type that is rows (<c>$defs/rows</c>): a driver hands one over as rows keyed by column.</summary>
    private static JsonObject RowsetOfRows(JsonObject schema)
    {
        var rowset = Node(("const", IrWireNames.Of(IrEncoding.Rowset)));
        schema.Add("not", Node(
            ("type", "object"),
            ("properties", Node(("encoding", rowset), ("type", Node(("not", Ref("rows")))))),
            ("required", Names("encoding", "type"))));
        return schema;
    }

    /// <summary>A type node of <paramref name="kind"/> whose <paramref name="property"/> is as given, whatever else it has.</summary>
    private static JsonObject OfKind(string kind, (string Name, JsonNode Schema) property) => Node(
        ("type", "object"),
        ("properties", Node(("kind", Node(("const", kind))), (property.Name, property.Schema))),
        ("required", Names("kind", property.Name)));

    /// <summary>A result that has a <c>name</c>, or one that has none: an object's sets are all of one or all of the other.</summary>
    private static JsonObject ResultNamed(bool named)
    {
        var schema = named ? Having("name") : Node(("not", Having("name")));
        schema.Add("$ref", "#/$defs/result");
        return schema;
    }

    /// <summary>An object's schema with <c>text</c> required of a query and refused on any other kind.</summary>
    private static JsonObject RunsText(JsonObject schema)
    {
        var kind = IrWireNames.Of(IrObjectKind.Query);
        var query = Node(
            ("type", "object"),
            ("properties", Node(("kind", Node(("const", kind))), ("text", true))),
            ("required", Names("kind", "text")));
        var other = Node(
            ("type", "object"),
            ("properties", Node(("kind", Node(("not", Node(("const", kind))))))),
            ("required", Names("kind")),
            ("not", Having("text")));
        schema.Add("anyOf", new JsonArray(query, other));
        return schema;
    }

    /// <summary>
    /// A field with a name, or a result column without one (0.44), which says so: one of the two, never both. Said in the subset's
    /// words, as a field that doesn't lack both and, when unnamed, lacks a name.
    /// </summary>
    private static JsonObject Named(JsonObject field)
    {
        field.Add("not", Lacking("name", "unnamed"));
        field.Add("dependentSchemas", Node(
            ("unnamed", Lacking("name")),
            ("mayBeRequired", Node(("type", "object"), ("properties", Node(("presence", Node(("const", IrWireNames.Of(IrPresence.Optional))))))))));
        return field;
    }

    /// <summary>One read of a key of inferred content (0.49): <c>JSON_VALUE</c>'s always has a type, and one that keeps the object around the key never has.</summary>
    private static JsonObject KeyRead()
    {
        var read = Closed(
            "One way the procedure reads a key of a parameter's inferred JSON (0.49).",
            ["by"],
            ("by", Node(
                ("description", "with-column: a column of OPENJSON … WITH. json-value: JSON_VALUE, whose text of over 4,000 characters is NULL and isn't cut. object: a read that keeps an object around the key whole, so the key's value is returned as it was sent, converted to no type."),
                ("enum", new JsonArray([.. Enum.GetValues<IrKeyReadBy>().Select(v => (JsonNode)IrWireNames.Of(v))])))),
            ("type", Node(
                ("description", "The scalar it is read as. Left out for a with-column whose type isn't known, which may keep any value; and for every object, which isn't that: it has no type because it keeps the value whole."),
                ("$ref", "#/$defs/scalar"))),
            ("collation", Text("The collation a with-column writes for its column (COLLATE), whose code page decides which characters a char or varchar keeps. Left out where it writes none: its text is then in the database's own.")),
            ("certain", Node(("description", "The read is certain to run in every call that sends the key. Left out when false."), ("const", true))));
        read.Add("anyOf", new JsonArray(
            Node(("type", "object"), ("properties", Node(("by", Node(("const", IrWireNames.Of(IrKeyReadBy.WithColumn)))))), ("required", Names("by"))),
            Node(("type", "object"), ("properties", Node(("by", Node(("const", IrWireNames.Of(IrKeyReadBy.JsonValue)))), ("type", true))), ("required", Names("by", "type")), ("not", Having("collation"))),
            Node(("type", "object"), ("properties", Node(("by", Node(("const", IrWireNames.Of(IrKeyReadBy.Object)))))), ("required", Names("by")), ("not", Node(("anyOf", new JsonArray(Having("type"), Having("collation"))))))));
        return read;
    }

    /// <summary>An array whose <c>itemsMayBeNonNull</c>, which says of a nullable item that a read may fail on it, is only where one may be null.</summary>
    private static JsonObject NonNullOnlyWhereNullable(JsonObject array)
    {
        array.Add("dependentSchemas", Node(("itemsMayBeNonNull", Node(("type", "object"), ("properties", Node(("itemsNullable", Node(("const", true))))), ("required", Names("itemsNullable"))))));
        return array;
    }

    /// <summary>A named type each of whose fields, when it is a table type's row, is one of the type's columns: a scalar or JSON text.</summary>
    private static JsonObject ColumnsOfATableType(JsonObject type)
    {
        var column = Node(("type", "object"), ("properties", Node(("type", Node(("anyOf", new JsonArray(Ref("scalar"), Ref("jsonText"))))))));
        type.Add("if", Node(("type", "object"), ("properties", Node(("identity", Having(IrWireNames.Of(IrTypeOwner.TableType))))), ("required", Names("identity"))));
        type.Add("then", Node(("type", "object"), ("properties", Node(("fields", ArrayOf(column))))));
        return type;
    }

    /// <summary>
    /// A parameter's NULL fields agreeing (0.43): <c>refusesNull</c> exactly with <c>refusedBy</c>, and <c>acceptedBecause</c> never
    /// beside them; <c>defaultRefused</c> (0.45) only with <c>refusesNull</c> and <c>hasDefault</c> true; neither <c>refusesNull</c>
    /// nor <c>acceptedBecause</c> on an <c>OUTPUT</c> or table-valued parameter, whose NULL argument is untested; and no table-valued
    /// parameter <c>OUTPUT</c>.
    /// </summary>
    private static JsonObject NullArgument(JsonObject parameter)
    {
        parameter.Add("dependentRequired", Node(("refusesNull", Names("refusedBy")), ("refusedBy", Names("refusesNull")), ("defaultRefused", Names("refusesNull"))));
        parameter.Add("not", Having("refusesNull", "acceptedBecause"));

        // A refused default is said only of a refused parameter with a default (0.45). A table-valued parameter is never OUTPUT, which
        // SQL Server can't declare (error 352), and its NULL argument is untested: SQL Server refuses a NULL for it before the body
        // runs (error 206), so inference never walks one.
        parameter.Add("dependentSchemas", Node(
            ("defaultRefused", Node(
                ("type", "object"),
                ("properties", Node(("hasDefault", Node(("const", true))))),
                ("required", Names("hasDefault")))),
            ("tableType", Node(
                ("type", "object"),
                ("properties", Node(("output", Node(("const", false))))),
                ("not", AnyHaving(["refusesNull", "acceptedBecause", "clrType"])))),
            ("xmlSchemaCollection", TypedXml()),
            ("inferredContent", Lacking("content", "contentNotInferred")),
            ("contentNotInferred", Lacking("content")),
            ("clrType", Node(
                ("type", "object"),
                ("properties", Node(("type", Ref("unknownType")))),
                ("not", AnyHaving(["xmlSchemaCollection"]))))));

        // So is an OUTPUT parameter's: inference never walks one, since the body reads its caller's value only where it reads it.
        parameter.Add("if", Node(("type", "object"), ("properties", Node(("output", Node(("const", true))))), ("required", Names("output"))));
        parameter.Add("then", Lacking("refusesNull", "acceptedBecause"));
        return parameter;
    }

    /// <summary>An object schema that holds at least <paramref name="count"/> properties.</summary>
    private static JsonObject MinProperties(JsonObject schema, int count)
    {
        schema.Add("minProperties", count);
        return schema;
    }

    /// <summary>Reasons of the rules given alone: at least one, each a reason whose rule is one of <paramref name="rules"/>.</summary>
    private static JsonObject ReasonsOf(string description, params IrNullRule[] rules) => Node(
        ("description", description),
        ("type", "array"),
        ("items", Node(
            ("$ref", "#/$defs/reason"),
            ("type", "object"),
            ("properties", Node(("rule", Node(("enum", Names([.. rules.Select(r => IrWireNames.Of(r))])))))))),
        ("minItems", 1));

    /// <summary>
    /// Holds two flags each to agree with its list of reasons, as <see cref="Agreeing"/> holds one: a branch for each way the two may
    /// be, since a schema has one <c>anyOf</c>.
    /// </summary>
    private static JsonObject BothAgreeing(JsonObject schema, (string Flag, string Reasons) first, (string Flag, string Reasons) second)
    {
        JsonObject Branch(bool firstGiven, bool secondGiven)
        {
            var properties = Node((first.Flag, Node(("const", firstGiven))), (second.Flag, Node(("const", secondGiven))));
            var required = new List<string> { first.Flag, second.Flag };
            var lacking = new List<string>();
            foreach (var (given, list) in new[] { (firstGiven, first.Reasons), (secondGiven, second.Reasons) })
            {
                if (given)
                {
                    properties[list] = true;
                    required.Add(list);
                }
                else
                {
                    lacking.Add(list);
                }
            }

            var branch = Node(("type", "object"), ("properties", properties), ("required", Names([.. required])));
            if (lacking.Count > 0)
                branch.Add("not", AnyHaving([.. lacking]));
            return branch;
        }

        schema.Add("anyOf", new JsonArray(Branch(true, true), Branch(true, false), Branch(false, true), Branch(false, false)));
        return schema;
    }

    /// <summary>
    /// Holds a flag and its list of reasons to agree: true with the list, false (or, when <paramref name="flagOptional"/>,
    /// left out) without it.
    /// </summary>
    private static JsonObject Agreeing(JsonObject schema, string flag, string reasons, bool flagOptional = false)
    {
        var given = Having(flag, reasons);
        given["properties"]![flag] = Node(("const", true)); // Never null: Having always writes properties.
        var without = flagOptional ? Node(("type", "object")) : Having(flag);
        without["properties"] = Node((flag, Node(("const", false))));
        without.Add("not", Having(reasons));
        schema.Add("anyOf", new JsonArray(given, without));
        return schema;
    }

    /// <summary>
    /// An object that has the properties <paramref name="names"/>, whatever their values: for <c>anyOf</c> and <c>not</c>. The
    /// properties are named as well as required, so that a validator's strict mode (Ajv's <c>strictRequired</c>) finds each
    /// defined where it is required.
    /// </summary>
    private static JsonObject Having(params string[] names) => Node(
        ("type", "object"),
        ("properties", Node([.. names.Select(n => (n, (JsonNode?)true))])),
        ("required", Names(names)));

    /// <summary>An object that has none of the properties <paramref name="names"/>, whatever else it has.</summary>
    private static JsonObject Lacking(params string[] names) => Node(("type", "object"), ("not", AnyHaving(names)));

    /// <summary>An object that has at least one of the properties <paramref name="names"/>: for <c>not</c>.</summary>
    private static JsonObject AnyHaving(string[] names) =>
        names.Length == 1 ? Having(names) : Node(("type", "object"), ("anyOf", new JsonArray([.. names.Select(n => (JsonNode)Having(n))])));

    /// <summary>An object that refuses properties it doesn't list.</summary>
    private static JsonObject Closed(string description, string[] required, params (string Name, JsonNode Schema)[] properties)
    {
        var schema = Node(
            ("description", description),
            ("type", "object"),
            ("properties", Node([.. properties.Select(p => (p.Name, (JsonNode?)p.Schema))])));
        if (required.Length > 0)
            schema.Add("required", Names(required));
        schema.Add("additionalProperties", false);
        return schema;
    }

    /// <summary>The names of a closed vocabulary, from its enum through its wire-name table, in the enum's order.</summary>
    private static JsonObject Vocabulary<T>(Func<T, string> name, params T[] unnamed)
        where T : struct, Enum =>
        Node(("enum", new JsonArray([.. Enum.GetValues<T>().Where(v => !unnamed.Contains(v)).Select(v => (JsonNode)name(v))])));

    /// <summary>A combined field's sides (0.25): at least one, since a combined field comes from at least one database.</summary>
    private static JsonObject Sides()
    {
        var sides = Closed(
            "In a document combining two databases (0.25), the field as each gave it; a side is left out where that database doesn't return the key.",
            [],
            ("baseline", Ref("side")),
            ("candidate", Ref("side")));
        sides.Add("minProperties", 1);
        return sides;
    }

    private static JsonObject Text(string description) => Node(("description", description), ("type", "string"));

    /// <summary>A description from the database (0.33): text, never empty, since a thing with none leaves it out.</summary>
    private static JsonObject Description(string description) => Node(("description", description), ("type", "string"), ("minLength", 1));

    /// <summary>A set's name: an identifier, as <see cref="IrIdentifiers.IsIdentifier"/> reads one.</summary>
    private static JsonObject SetName(string description) =>
        Node(
            ("description", description),
            ("type", "string"),
            ("pattern", "^[A-Za-z_$][A-Za-z0-9_$]*$"));

    /// <summary>The object schema with each of <paramref name="names"/> required whenever any other of them is there.</summary>
    private static JsonObject Together(string[] names, JsonObject schema)
    {
        schema.Add("dependentRequired", Node([.. names.Select(name => (name, (JsonNode?)Names([.. names.Where(other => other != name)])))]));
        return schema;
    }

    /// <summary><paramref name="schema"/>, refusing an object that has both of the properties <paramref name="names"/>.</summary>
    private static JsonObject Apart(string[] names, JsonObject schema)
    {
        schema.Add("not", Having(names));
        return schema;
    }

    /// <summary>A SHA-256 as the IR writes it: 64 lower-case hexadecimal digits.</summary>
    private static JsonObject Sha256(string description) => Node(("description", description), ("type", "string"), ("pattern", "^[0-9a-f]{64}$"));

    private static JsonObject Flag(string description) => Node(("description", description), ("type", "boolean"));

    /// <summary>A count: every integer in the IR is one, from 0 to the largest a 32-bit integer holds.</summary>
    private static JsonObject Integer() => Node(("type", "integer"), ("minimum", 0), ("maximum", int.MaxValue));

    private static JsonObject ArrayOf(JsonNode items) => Node(("type", "array"), ("items", items));

    private static JsonObject Ref(string definition) => Node(("$ref", "#/$defs/" + definition));

    private static JsonArray Names(params string[] names) => new([.. names.Select(n => (JsonNode)n)]);

    private static JsonObject Node(params (string Key, JsonNode? Value)[] properties) =>
        new(properties.Select(p => KeyValuePair.Create(p.Key, p.Value)));
}

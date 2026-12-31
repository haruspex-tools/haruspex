using System.Globalization;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Config;

/// <summary>
/// Translates a JSON Schema the config file declares into the IR: the schema of one declared result, or of the JSON a column is
/// declared to hold. The subset read: <c>type</c> (one or several, with or without <c>"null"</c>), <c>properties</c> and
/// <c>required</c>, <c>items</c>, <c>minItems</c> and <c>maxItems</c>, <c>additionalProperties</c> for an object whose keys are
/// data, <c>format</c> for the kinds the IR has, <c>enum</c> and <c>const</c> of strings and numbers (a value set),
/// <c>minLength</c> and <c>maxLength</c>, <c>anyOf</c> and <c>oneOf</c> (a union), <c>$ref</c> to a JSON Pointer in the same document or in another
/// local file, and the schemas <c>{}</c> and <c>true</c>, any JSON; in a parameter's declaration, a number's <c>minimum</c>,
/// <c>maximum</c>, <c>exclusiveMinimum</c>, <c>exclusiveMaximum</c> and <c>multipleOf</c> too, and beside <c>enum</c> or <c>const</c>
/// anywhere, <c>multipleOf</c>, which leaves out each listed number that is no multiple. Annotations (<c>title</c>, <c>description</c>…) are ignored.
/// Any other keyword is a warning, and is not checked: the generated type is then wider than the schema, never narrower, so a
/// value the schema allows is never refused. So is a keyword the schema's draft doesn't have (<see cref="SchemaDialects"/>). A
/// schema in a dialect haruspex doesn't read leaves the whole declaration unread (<see cref="Unread"/>).
/// </summary>
/// <remarks>
/// <para>A declared scalar has no SQL type (<see cref="IrScalar.Sql"/> is null): <c>sql</c> is the database's type, which other
/// dialects and backends read, and a JSON Schema type is not one. Its <c>declared</c> null reason and fact source, and the claim
/// the IR lists, say where it came from.</para>
/// <para>Two keywords are read wider than they are written, on purpose. <c>oneOf</c> is read as <c>anyOf</c>: it also refuses a
/// value two branches accept, which a union doesn't check. A string's lengths count code points in JSON Schema: <c>maxLength</c>
/// is a maximum in code points, a unit of the IR's own, and <c>minLength</c> a minimum in UTF-16 code units, which n code points
/// are at least.</para>
/// A declaration is a claim, and is checked at runtime like the inferred types: the generated validator refuses a value that
/// does not fit it. So a wrong declaration fails loudly, on real data.
/// </remarks>
internal sealed class DeclaredSchema
{
    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "$schema", "$id", "$anchor", "$comment", "$defs", "definitions", "title", "description", "examples", "default", "deprecated", "readOnly", "writeOnly",
    };

    private static readonly HashSet<string> Read = new(StringComparer.Ordinal)
    {
        "type", "format", "properties", "required", "items", "additionalProperties", "minItems", "maxItems", "$ref", "enum", "const", "anyOf", "oneOf", "minLength", "maxLength",
    };

    /// <summary>The greatest double's text, past which no double is written, and its negative.</summary>
    private static readonly JsonNumber GreatestText = new("17976931348623157", 292, Negative: false);

    private static readonly JsonNumber LeastText = new("17976931348623157", 292, Negative: true);

    /// <summary>A number's bounds, read only in a parameter's declaration (<see cref="Parameter"/>).</summary>
    private static readonly HashSet<string> Bounds = new(StringComparer.Ordinal)
    {
        "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum",
    };

    private readonly SchemaDocument start;
    private readonly List<Diagnostic> problems;
    private readonly SchemaFiles files;
    private readonly string owner;
    private readonly bool column;
    private readonly Func<string, EquatableArray<IrField>, bool, string> define;

    /// <summary>The schema read, and its place: the start document's root, or a value a pointer names inside it.</summary>
    private readonly (JsonValue Value, string Path) top;

    /// <summary>The references being followed, innermost on top, each with the document its target is in.</summary>
    private readonly Stack<(JsonValue Target, SchemaDocument Document)> refs = new();

    /// <summary>The addresses of the files' schemas.</summary>
    private readonly SchemaAddressBook book = new();

    /// <summary>
    /// The schemas that allow null only by OpenAPI 3.0's <c>nullable</c>: the warning that it is ignored, and whether its text surely allows null there
    /// or only a wider reading does.
    /// </summary>
    private readonly Dictionary<JsonValue, (Diagnostic Ignored, bool ByText)> nulls = new(ReferenceEqualityComparer.Instance);

    /// <summary>The draft the schema being read is in, by the nearest <c>$schema</c> around it.</summary>
    private SchemaDraft draft;

    /// <summary>The schema a pointer written there starts at.</summary>
    private SchemaHome home;

    /// <summary>
    /// The other schemas that apply to the value being read, any of which may say a key of it is only read or only written
    /// (<see cref="AppliedSchemas{TPlace}"/>). Worked out only where that counts (<see cref="Marks"/>), so that no file is read only to ask where it
    /// doesn't; but each is noted from the start, since a file of schemas, where it doesn't, may hold two references into an OpenAPI document, where it does.
    /// </summary>
    private Lazy<List<Applied<SchemaPlace>>> beside = new([]);

    /// <summary>Whether what is declared is a reply: an endpoint's response.</summary>
    private bool reply;

    /// <summary>The files read for this declaration, by full path: the one it starts in, and each a reference reached.</summary>
    private readonly SortedSet<string> read = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a number's bounds, and that an integer is whole, are read: only in a parameter's declaration, whose generated function
    /// checks what a caller sends before it is sent, and checks it exactly
    /// (docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md and
    /// docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md). Elsewhere they stay unchecked, as before.
    /// </summary>
    private bool bounds;

    private DeclaredSchema(SchemaDocument start, (JsonValue Value, string Path) top, List<Diagnostic> problems, SchemaFiles files, string owner, bool column, Func<string, EquatableArray<IrField>, bool, string> define, string pointer = "")
    {
        this.start = start;
        this.top = top;
        this.problems = problems;
        this.files = files;
        this.owner = owner;
        this.column = column;
        this.define = define;
        read.Add(start.File);
        home = SchemaHome.Of(start);
        Around(start, home, pointer);
    }

    /// <summary>The schema of a procedure's declared results, read from <paramref name="start"/>.</summary>
    /// <param name="start">Where the schema is: in place in the config file, or a file of its own.</param>
    /// <param name="problems">Where problems are reported.</param>
    /// <param name="files">The schema files read so far, which a reference to another file reads through.</param>
    /// <param name="procedure">The procedure declared, which owns every object type the schema defines.</param>
    /// <param name="types">Where each object type is defined, keyed by its procedure and path.</param>
    public static DeclaredSchema ForResults(SchemaDocument start, List<Diagnostic> problems, SchemaFiles files, string procedure, Dictionary<string, DeclaredType> types) =>
        new(start, (start.Root, start.RootPath), problems, files, procedure, column: false, (irPath, fields, _) =>
        {
            var key = Unique($"{procedure}:{irPath}", types.ContainsKey);
            types[key] = new DeclaredType(new IrTypeIdentity(IrTypeOwner.Procedure, procedure, irPath), fields);
            return key;
        });

    /// <summary>The schema of the JSON a column is declared to hold, read from <paramref name="start"/>.</summary>
    /// <param name="start">The schema's file, whose root a reference without a file refers into.</param>
    /// <param name="schema">The schema in it: its root, or the value a pointer names, with its place.</param>
    /// <param name="problems">Where problems are reported.</param>
    /// <param name="files">The schema files read so far, which a reference to another file reads through.</param>
    /// <param name="key">The column as the config file names it, <c>schema.table.column</c>.</param>
    /// <param name="types">Where each object type is defined, keyed by the column and path; no object owns them, since the
    /// inference reads them as a column's type, in every place its value reaches.</param>
    /// <param name="pointer">The pointer that names <paramref name="schema"/> in its file, whose draft depends on what it passes; empty for the root.</param>
    public static DeclaredSchema ForColumn(SchemaDocument start, (JsonValue Value, string Path) schema, List<Diagnostic> problems, SchemaFiles files, string key, Dictionary<string, IrObjectType> types, string pointer = "") =>
        new(start, schema, problems, files, key, column: true, (irPath, fields, open) =>
        {
            var name = Unique($"{key}:{irPath}", types.ContainsKey);
            types[name] = new IrObjectType(fields) { Open = open };
            return name;
        }, pointer);

    /// <summary>The files read for this declaration, by full path, in ordinal order.</summary>
    public IReadOnlyCollection<string> Files => read;

    /// <summary>
    /// Why the declaration isn't used: it reaches a schema in a dialect haruspex doesn't read (reported), so what it says isn't known.
    /// Null when it reaches none. Known once the schema is read.
    /// </summary>
    public string? Unread { get; private set; }

    private IrNullReason Declared => new(IrNullRule.Declared, owner);

    private IrFactSource Fact => new(IrFactSourceKind.Declared, owner);

    /// <summary>The document being read: the one a reference being followed is in, or the one the declaration starts in.</summary>
    private SchemaDocument Current => refs.Count > 0 ? refs.Peek().Document : start;

    /// <summary>
    /// What may leave out a key <c>required</c> lists where the schema being read is: in an OpenAPI document, or a file one refers to.
    /// </summary>
    private KeyMarks Marks => refs.Aggregate(SchemaPlace.MayLeaveOut(start.Root, reply), (marks, r) => marks | SchemaPlace.MayLeaveOut(r.Document.Root, reply));

    /// <summary>Which schemas apply to a value. A file read only to ask is one the declaration read.</summary>
    private AppliedSchemas<SchemaPlace> Applied => field ??= SchemaPlace.Applied(
        (_, file) =>
        {
            if (files.Peek(file) is { } document)
                read.Add(document.File);
            return files.Loaded(file);
        },
        book);

    /// <summary>The place of the schema being read.</summary>
    private SchemaPlace Here => new(Current, draft, home);

    /// <summary>A rowset: the schema of one row, an object whose properties are its columns, each always there.</summary>
    public IrResult? Rowset(int index)
    {
        var irPath = $"results[{index.ToString(CultureInfo.InvariantCulture)}][]";
        var (pushed, outer) = (refs.Count, (draft, home));
        try
        {
            return Row(start.Root, start.RootPath, irPath);
        }
        finally
        {
            Leave(pushed, outer);
        }
    }

    private IrResult? Row(JsonValue value, string at, string irPath)
    {
        // A row reached through $ref: its targets stay on the stack while its columns are read.
        while (value is JsonObjectValue withRef && Members(withRef).ContainsKey("$ref"))
        {
            if (!Enter(withRef, at) || Follow(withRef, at) is not var (definition, definitionPath))
                return null;
            (value, at) = (definition, definitionPath);
        }

        if (value is JsonObjectValue row && !Enter(row, at))
            return null;
        if (value is not JsonObjectValue schema || !Members(schema).ContainsKey("properties") || Types(schema, at) is not ["object"])
        {
            Report(ConfigCodes.RowsetShape, value, at, "a rowset is declared by the schema of one row: an object with \"properties\", one for each column.");
            return null;
        }

        Keywords(schema, at);
        var properties = Members(schema)["properties"];
        if (properties.Value is not JsonObjectValue columns)
        {
            Report(ConfigCodes.WrongKind, properties.Value, Child(at, "properties"), "must be an object: each column's name and schema.");
            return null;
        }

        if (Members(schema).TryGetValue("required", out var required)
            && (required.Value is not JsonArrayValue list || !columns.Members.All(c => list.Items.Any(i => i is JsonStringValue s && s.Value == c.Name))))
        {
            Report(ConfigCodes.RowsetRequired, required.Value, Child(at, "required"), "every column of a rowset is always there, so \"required\" must list them all, or be left out.");
            return null;
        }

        var fields = new List<IrField>();
        foreach (var rowColumn in columns.Members)
        {
            var columnPath = Child(Child(at, "properties"), rowColumn.Name);
            if (Node(rowColumn.Value, columnPath, irPath + IrPath.Key(rowColumn.Name)) is not var (type, nullable))
                continue;
            if (type is not IrScalar)
            {
                Report(ConfigCodes.RowsetColumn, rowColumn.Value, columnPath, "a rowset's column holds a scalar: a string, number, integer or boolean. JSON a column holds is a string.");
                continue;
            }

            fields.Add(new IrField(rowColumn.Name, type, IrPresence.Always, nullable ? [Declared] : []));
        }

        return new IrResult(IrEncoding.Rowset, new IrArray(new IrRef(define(irPath, [.. fields], false))), []);
    }

    /// <summary>A JSON result: the schema of the document FOR JSON writes, which may be left out when it matches no rows.</summary>
    public IrResult? Json(int index, bool mayBeAbsent)
    {
        var irPath = $"results[{index.ToString(CultureInfo.InvariantCulture)}]";
        if (Node(start.Root, start.RootPath, irPath) is not var (type, nullable))
            return null;
        if (IsNull(start.Root, nullable))
        {
            Report(ConfigCodes.NullDocument, start.Root, start.RootPath, "the JSON document itself is never null; when a query may match no rows, use \"mayBeAbsent\": true.");
            return null;
        }

        // A declaration says the result may be absent, not how, so it may be missing, which a reader reads as an absent one too.
        return new IrResult(IrEncoding.Json, type, []) { MissingBecause = mayBeAbsent ? [Declared] : [] };
    }

    /// <summary>
    /// The JSON a column holds: the type its text parses to, or null when the schema can't be translated (the problem is
    /// reported). Its top can't be <c>null</c> but as any JSON: the IR's JSON text says what a non-null string parses to, and a
    /// column that holds no value is NULL in SQL, which is the column's own nullability.
    /// </summary>
    public IrType? Column()
    {
        var (root, rootPath) = top;
        if (Top() is not var (type, nullable))
            return null;
        if (type is not IrAnyJson && IsNull(root, nullable))
        {
            Report(ConfigCodes.NullColumnJson, root, rootPath, "allows the JSON null at its top, which haruspex can't type in a column's text yet. A column with no value is NULL in SQL, which its own nullability says, so leave \"null\" out here.");
            return null;
        }

        return type;
    }

    /// <summary>
    /// The JSON a parameter is declared to hold, read as a column's is (<see cref="Column"/>): its top can't be <c>null</c> but as any
    /// JSON, since SQL Server's JSON functions refuse the text <c>null</c> (13609, a bare scalar), and a caller that has no value sends
    /// NULL, which the parameter's own nullability says.
    /// </summary>
    public IrType? Parameter()
    {
        bounds = true;
        var (root, rootPath) = top;
        if (Top() is not var (type, nullable))
            return null;
        if (type is not IrAnyJson && IsNull(root, nullable))
        {
            Report(ConfigCodes.NullColumnJson, root, rootPath, "allows the JSON null at its top, which a parameter's JSON functions refuse (13609, as any bare scalar). A caller with no value sends NULL, which the parameter's own nullability says, so leave \"null\" out here.");
            return null;
        }

        return type;
    }

    /// <summary>
    /// The JSON a CLR function is declared to return, its value or a table function's column, read as a column's is
    /// (<see cref="Column"/>): its top can't be <c>null</c> but as any JSON, since the server's JSON functions refuse the text
    /// <c>null</c> as any bare scalar (13609), and a function with no value returns NULL, which the value's own nullability says.
    /// </summary>
    public IrType? Function()
    {
        var (root, rootPath) = top;
        if (Top() is not var (type, nullable))
            return null;
        if (type is not IrAnyJson && IsNull(root, nullable))
        {
            Report(ConfigCodes.NullColumnJson, root, rootPath, "allows the JSON null at its top, which the server's JSON functions refuse in a function's text (13609, as any bare scalar). A function with no value returns NULL, which the value's own nullability says, so leave \"null\" out here.");
            return null;
        }

        return type;
    }

    /// <summary>
    /// The type of the body of an external REST endpoint's response, read as a column's JSON is (<see cref="Column"/>) but for its
    /// top: a body that is JSON <c>null</c> fails the call (11558), so <c>null</c> allowed there never arrives, and is left out.
    /// </summary>
    public IrType? Response()
    {
        reply = true;
        return Top() is var (type, _) ? type : null;
    }

    /// <summary>
    /// <see cref="Node"/> of the schema the declaration names; null, with nothing in it read, where what is around it is already in a
    /// dialect haruspex doesn't read, since a problem found there would judge it by another draft.
    /// </summary>
    private (IrType Type, bool Nullable)? Top() => Unread is null ? Node(top.Value, top.Path, "<json>") : null;

    /// <summary><see cref="Node"/> of a schema that applies to a value <paramref name="others"/> apply to too.</summary>
    private (IrType Type, bool Nullable)? Beside(Lazy<List<Applied<SchemaPlace>>> others, JsonValue value, string at, string irPath)
    {
        var outer = beside;
        beside = new(() => AppliedSchemas<SchemaPlace>.Others(others.Value, value));
        try
        {
            return Node(value, at, irPath);
        }
        finally
        {
            beside = outer;
        }
    }

    /// <summary>A schema's type, and whether it may be null; null when it cannot be translated (the problem is reported).</summary>
    private (IrType Type, bool Nullable)? Node(JsonValue value, string at, string irPath)
    {
        // The target of a $ref stays on the stack while its definition is read, so a definition that refers to itself, at any depth, is
        // found rather than followed for ever, and a reference inside it is read in its own document, by its own draft.
        var (pushed, outer) = (refs.Count, (draft, home));
        try
        {
            if (value is not JsonObjectValue schema)
                return Entered(value, at, irPath);
            if (!Enter(schema, at))
                return null;
            nulls.Remove(schema);
            var allowed = draft == SchemaDraft.OpenApi30 ? Nullable(schema, at) : null;
            if (Entered(value, at, irPath) is not var (type, already))
                return null;
            if (already || allowed is not { } byNullable || type is IrAnyJson)
                return (type, already);
            nulls[schema] = byNullable;
            return (type, true);
        }
        finally
        {
            Leave(pushed, outer);
        }
    }

    /// <summary>
    /// What OpenAPI 3.0's <c>nullable</c> says at a schema: null where it doesn't allow null; else the warning that it is ignored, for where null is an
    /// error, and whether the text allows it too, which it does beside a type and no keyword that may refuse null.
    /// </summary>
    private (Diagnostic Ignored, bool ByText)? Nullable(JsonObjectValue schema, string at)
    {
        var members = Members(schema);
        if (!members.TryGetValue("nullable", out var nullable) || nullable.Value is JsonOtherValue { Kind: System.Text.Json.JsonTokenType.False })
            return null;
        var place = new JsonLocation(Current.File, Child(at, "nullable"), nullable.Line, nullable.Column);
        if (nullable.Value is not JsonOtherValue { Kind: System.Text.Json.JsonTokenType.True })
        {
            var unclear = ConfigCodes.UncheckedKeyword.At(place, "is neither true nor false, so null is allowed.");
            if (!problems.Contains(unclear))
                problems.Add(unclear);
            return (unclear, false);
        }

        return members.ContainsKey("$ref")
            ? (ConfigCodes.IgnoredBesideReference.At(place, "is ignored beside \"$ref\"."), false)
            : (ConfigCodes.UncheckedKeyword.At(place, "allows null only beside a \"type\", and where no other keyword that applies there may refuse null, so it is ignored here."),
                members.ContainsKey("type") && !MayRefuseNull(schema, "type"));
    }

    /// <summary>
    /// Whether a keyword of <paramref name="schema"/>, other than <paramref name="but"/>, may refuse null. One that holds schemas may, since what they
    /// say of null isn't asked: it decides only whether a null <c>nullable</c> allows is an error.
    /// </summary>
    private bool MayRefuseNull(JsonObjectValue schema, string but) => schema.Members.Any(m => m.Name != but && SchemaDialects.Has(draft, m.Name) && m switch
    {
        { Name: "type", Value: var type } => !(type is JsonStringValue { Value: "null" } || (type is JsonArrayValue types && types.Items.Any(t => t is JsonStringValue { Value: "null" }))),
        { Name: "enum", Value: JsonArrayValue values } => !values.Items.Any(v => v is JsonOtherValue { Kind: System.Text.Json.JsonTokenType.Null }),
        { Name: "const", Value: var only } => only is not JsonOtherValue { Kind: System.Text.Json.JsonTokenType.Null },
        _ => m.Name is "allOf" or "anyOf" or "oneOf" or "not" or "if",
    });

    /// <summary>
    /// Notes that null is allowed at <paramref name="schema"/> only by the <c>nullable</c> of <paramref name="from"/>, where each of these, which allow
    /// it, does only by that; and where what is around them may refuse it, not by the text.
    /// </summary>
    private void Nulls(JsonValue schema, bool nullable, List<JsonValue> from, bool refused)
    {
        if (!nullable || from.Count == 0 || !from.TrueForAll(nulls.ContainsKey))
            return;
        var (ignored, byText) = nulls[from.Find(f => nulls[f].ByText) ?? from[0]];
        nulls[schema] = (ignored, byText && !refused);
    }

    /// <summary>
    /// Whether null, allowed at <paramref name="schema"/> as <see cref="Node"/> said, is allowed by the text and not only by OpenAPI 3.0's
    /// <c>nullable</c> read wider than it: then <c>nullable</c> is ignored there, with a warning, since an error must not come from it.
    /// </summary>
    private bool IsNull(JsonValue schema, bool nullable)
    {
        if (!nullable || !nulls.TryGetValue(schema, out var by) || by.ByText)
            return nullable;
        if (!problems.Contains(by.Ignored))
            problems.Add(by.Ignored);
        return false;
    }

    /// <summary>
    /// Reads what follows by the draft <paramref name="schema"/> names in its own <c>$schema</c>, if any, and from its own address; false
    /// when it names a dialect haruspex doesn't read (reported).
    /// </summary>
    private bool Enter(JsonObjectValue schema, string at)
    {
        if (SchemaDialects.Of(schema, draft, Current.Root) is { } own)
        {
            draft = own;
            if (!ReferenceEquals(schema, Current.Root) && SchemaDialects.IsJsonSchema(Current.Root))
                home = home.In(schema, at, draft, known: true);
            return true;
        }

        NotRead(Current, new SchemaDialects.Unread(schema.Members.Last(m => m.Name == "$schema"), ""), at);
        return false;
    }

    /// <summary>Back to the draft, the home and the references as they were before a schema was entered.</summary>
    private void Leave(int references, (SchemaDraft Draft, SchemaHome Home) outer)
    {
        while (refs.Count > references)
            refs.Pop();
        (draft, home) = outer;
    }

    /// <summary>
    /// Reads what follows by the draft and the home of what <paramref name="pointer"/>, percent-decoded, names from
    /// <paramref name="from"/> in <paramref name="document"/>; false where that is in a dialect haruspex doesn't read (reported).
    /// </summary>
    private bool Around(SchemaDocument document, SchemaHome from, string pointer)
    {
        var (around, unread, nearest) = SchemaDialects.Around(document, from, pointer);
        if (unread is not null)
        {
            NotRead(document, unread, JsonPointer.Resolve(from.Value, from.Path, unread.Pointer)?.Path ?? from.Path);
            return false;
        }

        (draft, home) = (around, nearest);
        return true;
    }

    /// <summary>Marks the declaration unread, and says so where the dialect is named, once.</summary>
    private void NotRead(SchemaDocument document, SchemaDialects.Unread unread, string at) =>
        NotRead(
            new JsonLocation(document.File, Child(at, unread.Keyword.Name), unread.Keyword.Line, unread.Keyword.Column),
            $"names {unread.Dialect} in {unread.Keyword.Name}, {unread.What}",
            $"names {unread.Dialect}, {unread.What}, so the declaration that reaches it isn't used. It reads "
            + (unread.IsVersion
                ? "Swagger 2.0, and OpenAPI 3.0 and 3.1, whose \"openapi\" is a string such as \"3.0.3\"."
                : $"{SchemaDialects.All}. Name the draft the schema is written in; without \"{unread.Keyword.Name}\" it is read as 2020-12."));

    /// <summary>Marks the declaration unread, for the reason <paramref name="why"/>, which follows the file's name, and reports <paramref name="message"/> once.</summary>
    private void NotRead(JsonLocation location, string why, string message)
    {
        Unread ??= $"{files.Relative(location.File)} {why}";
        var problem = ConfigCodes.UnreadDialect.At(location, message);
        if (!problems.Contains(problem))
            problems.Add(problem);
    }

    /// <summary><see cref="Node"/>'s schema, read by <see cref="draft"/>.</summary>
    private (IrType Type, bool Nullable)? Entered(JsonValue value, string at, string irPath)
    {
        switch (value)
        {
            case JsonOtherValue { Kind: System.Text.Json.JsonTokenType.True or System.Text.Json.JsonTokenType.False } boolean when !SchemaDialects.HasBooleans(draft):
                Report(ConfigCodes.UncheckedKeyword, value, at, $"is {boolean.Text}, which is a schema in {SchemaDialects.Name(draft)} only for \"additionalProperties\"{(draft == SchemaDraft.Draft4 ? " and \"additionalItems\"" : "")}, so the generated schema does not check it.");
                return (new IrAnyJson(), false);

            // true allows every value, as {} does; false allows none, which no column or result can hold.
            case JsonOtherValue { Kind: System.Text.Json.JsonTokenType.True }:
                return (new IrAnyJson(), false);
            case JsonOtherValue { Kind: System.Text.Json.JsonTokenType.False }:
                Report(ConfigCodes.NoType, value, at, "is false, which allows no value at all.");
                return null;
            case JsonObjectValue withRef when Members(withRef).ContainsKey("$ref"):
                // The keywords beside a reference apply from 2019-09 on. Asked first, since following it reads on by the target's draft.
                var refused = draft >= SchemaDraft.Draft201909 && MayRefuseNull(withRef, "$ref");
                var withReference = With(AppliedSchemas<SchemaPlace>.Without(withRef, "$ref", Here));
                if (Follow(withRef, at) is not var (definition, definitionPath) || Beside(withReference, definition, definitionPath, irPath) is not { } followed)
                    return null;
                Nulls(withRef, followed.Nullable, [definition], refused);
                return followed;
            case JsonObjectValue schema:
                return Schema(schema, at, irPath);
            default:
                Report(ConfigCodes.NoType, value, at, "must be a schema: an object, or true.");
                return null;
        }
    }

    private (IrType Type, bool Nullable)? Schema(JsonObjectValue schema, string at, string irPath)
    {
        var members = Members(schema);
        if (schema.Members.FirstOrDefault(m => m.Name is "const" or "anyOf" or "oneOf" && !SchemaDialects.Has(draft, m.Name)) is { } lacked)
        {
            Report(ConfigCodes.UncheckedKeyword, lacked, Child(at, lacked.Name), $"is no keyword of {SchemaDialects.Name(draft)}, which the schema is read by, so the generated schema does not check it.");
            return Schema(Without(schema, lacked.Name), at, irPath);
        }

        if (members.ContainsKey("anyOf") || members.ContainsKey("oneOf"))
            return Union(schema, at, irPath);
        if (members.ContainsKey("enum") || members.ContainsKey("const"))
            return Enum(schema, at, irPath);

        var types = Types(schema, at);
        if (types is null)
            return null;

        // No type is any JSON, as {} is; a keyword that constrains one type then constrains nothing the generated schema checks.
        if (types.Count == 0)
        {
            foreach (var member in schema.Members.Where(m => !Annotates(m.Name)))
                Report(ConfigCodes.UncheckedKeyword, member, Child(at, member.Name), "applies only to the type it is written for, and this schema gives no \"type\": the value may be any JSON, so the generated schema does not check it.");
            return (new IrAnyJson(), false);
        }

        var nullable = types.Contains("null");
        var nonNull = types.Where(t => t != "null").Distinct(StringComparer.Ordinal).ToList();
        if (nonNull.Count == 0)
        {
            Report(ConfigCodes.NoType, schema, at, "needs a type other than \"null\".");
            return null;
        }

        Keywords(schema, at);
        var variants = new List<IrType>();
        foreach (var type in nonNull)
        {
            // Each type takes the keywords written for it, as a validator applies them: properties to an object, items to an array.
            if (Typed(schema, type, at, irPath) is not { } typed)
                return null;
            variants.Add(typed);
        }

        return (Joined(variants), nullable);
    }

    /// <summary>A value of one JSON Schema type, with the keywords that apply to it.</summary>
    private IrType? Typed(JsonObjectValue schema, string type, string at, string irPath)
    {
        var members = Members(schema);
        var formatted = members.TryGetValue("format", out var f) && f.Value is JsonStringValue fs ? fs : null;
        var format = formatted?.Value;
        return type switch
        {
            "object" => ObjectNode(schema, at, irPath),
            "array" => ArrayNode(schema, at, irPath),
            "string" => format switch
            {
                null => Text(new IrScalar(IrScalarKind.String, null, null)),
                "date" => new IrScalar(IrScalarKind.Date, null, null),

                // What FOR JSON writes of SQL Server's types, which a declared result's writer is. An application may write any
                // form RFC 3339 allows, which a time's offset, a lower-case t or z, and a leap second take beyond the IR's
                // checks (observed in the pinned Zod: ZodObservationTests), so in a column's JSON they are strings.
                "time" or "date-time" or "date-time-local" when column => RfcString(),
                "time" => new IrScalar(IrScalarKind.Time, null, null),
                "date-time" => new IrScalar(IrScalarKind.Datetime, IrFormat.Offset, null),
                "date-time-local" => new IrScalar(IrScalarKind.Datetime, IrFormat.Local, null),
                "uuid" => new IrScalar(IrScalarKind.Uuid, null, null),
                _ => Unchecked(Text(new IrScalar(IrScalarKind.String, null, null))),
            },
            "integer" => Bounded(format switch
            {
                null => Whole(new IrScalar(IrScalarKind.Number, null, null)),
                "int32" => new IrScalar(IrScalarKind.Number, IrFormat.Int32, null),
                "int64" => new IrScalar(IrScalarKind.Number, IrFormat.Int64, null),
                _ => Whole(Unchecked(new IrScalar(IrScalarKind.Number, null, null))),
            }),
            "number" => Bounded(format is null ? new IrScalar(IrScalarKind.Number, null, null) : Unchecked(new IrScalar(IrScalarKind.Number, null, null))),
            "boolean" => format is null ? new IrScalar(IrScalarKind.Boolean, null, null) : Unchecked(new IrScalar(IrScalarKind.Boolean, null, null)),
            var other => Invalid(other),
        };

        IrScalar RfcString()
        {
            Report(ConfigCodes.UncheckedFormat, (JsonValue?)formatted ?? schema, Child(at, "format"), $"\"{format}\" allows forms an application may write (a time's offset, a lower-case t or z, a leap second) that haruspex's check of it would refuse, so in JSON an application writes it is a string and not checked.");
            return Text(new IrScalar(IrScalarKind.String, null, null));
        }

        IrScalar Unchecked(IrScalar scalar)
        {
            if (formatted is not null)
                Report(ConfigCodes.UncheckedFormat, formatted, Child(at, "format"), $"\"{format}\" is not a format haruspex checks, so the generated schema does not check it.");
            return scalar;
        }

        // A string's lengths, which JSON Schema counts in code points: its minimum is at least as many UTF-16 code units, which
        // the IR's minimum counts; its maximum is in code points, a unit of the IR's own (0.28), which every emitter's check counts
        // as JSON Schema does (observed in the pinned Zod: ZodObservationTests).
        IrScalar Text(IrScalar scalar)
        {
            var least = Count(members, "minLength", at);
            var most = Count(members, "maxLength", at);
            return least is null && most is null
                ? scalar
                : scalar with
                {
                    Facets = new IrFacets(
                        Length: most is { } m ? new IrLength(m, IsFixed: false, IrLengthUnit.CodePoints, IrByteEncoding.Unknown, Fact) : null,
                        MinLength: least is { } l ? new IrMinLength(l, Fact) { Unit = IrLengthUnit.CodePoints } : null),
                };
        }

        // A number's bounds, in a parameter's declaration: the tighter of each side's two keywords, as exact decimal text.
        IrScalar Bounded(IrScalar scalar)
        {
            if (!bounds)
                return scalar;
            var lower = Bound(members, "minimum", "exclusiveMinimum", at, lower: true);
            var upper = Bound(members, "maximum", "exclusiveMaximum", at, lower: false);
            var step = Step(members);
            return lower is null && upper is null && step is null ? scalar : scalar with { Facets = (scalar.Facets ?? new IrFacets()) with { Min = lower, Max = upper, Step = step } };
        }

        // An integer of no format, in a parameter's declaration: a whole number of any size, which the generated function checks
        // exactly. A format of an integer (int32, int64) says it is whole already. Why:
        // docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
        IrScalar Whole(IrScalar scalar) => bounds ? scalar with { Facets = new IrFacets(Whole: new IrWhole(Fact)) } : scalar;

        // A number's step, in a parameter's declaration, which the generated function checks exactly on the text it sends. Why:
        // docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
        IrStep? Step(Dictionary<string, JsonMember> all) => StepOf(all) is { } n ? new IrStep(n.ToPlainDecimal(), Fact) : null;

        IrType? Invalid(string other)
        {
            Report(ConfigCodes.NotAType, members["type"].Value, Child(at, "type"), $"\"{other}\" is not a JSON Schema type: use string, integer, number, boolean, object, array or null.");
            return null;
        }
    }

    /// <summary>
    /// <c>anyOf</c> or <c>oneOf</c>: a value of any branch, null when a branch allows null. <c>oneOf</c> is read as <c>anyOf</c>,
    /// which also accepts a value two branches accept: wider, so never refusing what the schema allows. A keyword beside it is not
    /// checked, which is wider too.
    /// </summary>
    private (IrType Type, bool Nullable)? Union(JsonObjectValue schema, string at, string irPath)
    {
        var keyword = schema.Members.Any(m => m.Name == "anyOf") ? "anyOf" : "oneOf";
        foreach (var member in schema.Members.Where(m => !Annotates(m.Name) && m.Name != keyword))
            Report(ConfigCodes.UncheckedKeyword, member, Child(at, member.Name), $"is not checked beside \"{keyword}\", whose branches the generated schema checks alone.");
        var branches = Members(schema)[keyword];
        var branchesPath = Child(at, keyword);
        if (branches.Value is not JsonArrayValue { Items.Count: > 0 } list)
        {
            Report(ConfigCodes.WrongKind, branches.Value, branchesPath, "must be an array of at least one schema.");
            return null;
        }

        var variants = new List<IrType>();
        var sources = new List<JsonValue>();
        var nullable = false;
        var withBranch = With(AppliedSchemas<SchemaPlace>.Without(schema, keyword, Here));
        for (var i = 0; i < list.Items.Count; i++)
        {
            var branch = list.Items[i];
            var branchPath = ConfigPath.Index(branchesPath, i);

            // A branch of null alone, as a nullable value's schema is often written, makes the union nullable and adds no variant.
            if (branch is JsonObjectValue only && SchemaDialects.Of(only, draft, Current.Root) is not null && Types(only, branchPath) is ["null"] && only.Members.All(m => m.Name == "type" || Annotates(m.Name)))
            {
                nullable = true;
                sources.Add(branch);
                continue;
            }

            if (Beside(withBranch, branch, branchPath, irPath) is not var (type, branchNullable))
                return null;
            variants.Add(type);
            nullable |= branchNullable;
            if (branchNullable)
                sources.Add(branch);
        }

        // oneOf refuses a value two branches allow, null too.
        Nulls(schema, nullable, sources, refused: MayRefuseNull(schema, keyword) || (keyword == "oneOf" && sources.Count > 1));

        if (variants.Count == 0)
        {
            Report(ConfigCodes.NoType, list, branchesPath, "allows only null: give a branch a type other than \"null\".");
            return null;
        }

        return (Joined(variants), nullable);
    }

    /// <summary>
    /// <c>enum</c> or <c>const</c>: the strings and the numbers it lists, as a value set of each (null when it lists null), within
    /// the types <c>type</c> gives, if any, and only whole numbers when they allow <c>integer</c> but not <c>number</c>. A list holding
    /// another kind of value is not checked, and the schema is read without it.
    /// </summary>
    private (IrType Type, bool Nullable)? Enum(JsonObjectValue schema, string at, string irPath)
    {
        var members = Members(schema);
        var keyword = members.ContainsKey("enum") ? "enum" : "const";
        var listed = members[keyword];
        var items = keyword == "const" ? [listed.Value] : listed.Value is JsonArrayValue { Items.Count: > 0 } array ? [.. array.Items] : (List<JsonValue>?)null;
        if (items is null)
        {
            Report(ConfigCodes.WrongKind, listed.Value, Child(at, keyword), "must be an array of at least one value.");
            return null;
        }

        var types = Types(schema, at);
        if (types is null)
            return null;
        var step = StepOf(members);
        foreach (var member in schema.Members.Where(m => !Annotates(m.Name) && m.Name is not ("enum" or "const" or "type" or "format") && !(m.Name == "multipleOf" && step is not null)))
            Report(ConfigCodes.UncheckedKeyword, member, Child(at, member.Name), $"is not checked beside \"{keyword}\", whose values the generated schema checks.");

        var strings = new List<IrValue>();
        var numbers = new List<IrValue>();
        var hasNull = false;
        foreach (var item in items)
        {
            switch (item)
            {
                case JsonStringValue text:
                    strings.Add(new IrValue(text.Value, IsString: true));
                    break;
                case JsonOtherValue { Kind: System.Text.Json.JsonTokenType.Number } number when IrJsonWriter.IsPlainDecimal(number.Text):
                    numbers.Add(new IrValue(number.Text, IsString: false));
                    break;
                case JsonOtherValue { Kind: System.Text.Json.JsonTokenType.Null }:
                    hasNull = true;
                    break;
                default:
                    Report(ConfigCodes.UncheckedKeyword, listed, Child(at, keyword), "lists a value that is not a string, a plain decimal number or null, so the generated schema does not check it.");
                    return Schema(Without(schema, keyword), at, irPath);
            }
        }

        // A value must have one of the types and be one of the values, so only the values of the types given count.
        bool Allows(params string[] kinds) => types.Count == 0 || kinds.Any(types.Contains);
        var variants = new List<IrType>();
        if (strings.Count > 0 && Allows("string"))
            variants.Add(new IrScalar(IrScalarKind.String, null, null, Values(strings)));
        // An integer is a number whose fractional part is zero, so where the types allow no other number a listed fraction is no value
        // the declaration allows (decision 0190).
        if (types.Contains("integer") && !types.Contains("number"))
            numbers.RemoveAll(n => n.Text.IndexOf('.', StringComparison.Ordinal) is var point and >= 0 && n.Text[(point + 1)..].Any(c => c != '0'));
        // A listed number that is no multiple of the step is no value the declaration allows either (decision 0194).
        if (step is { } by)
            numbers.RemoveAll(n => JsonNumber.Parse(n.Text) is { } value && value.IsMultipleOf(by) == false);
        if (numbers.Count > 0 && Allows("number", "integer"))
        {
            var int64 = members.TryGetValue("format", out var format) && format.Value is JsonStringValue { Value: "int64" } && types.Contains("integer");
            variants.Add(new IrScalar(IrScalarKind.Number, int64 ? IrFormat.Int64 : null, null, Values(numbers)));
        }

        if (variants.Count == 0)
        {
            Report(ConfigCodes.NoType, listed.Value, Child(at, keyword), "allows no value but null, or none of the type given.");
            return null;
        }

        return (Joined(variants), hasNull && Allows("null"));

        IrFacets Values(List<IrValue> values) => new(Values: new IrValueSet([.. values.Distinct()], IrValueMatch.Exact, [Fact]));
    }

    private IrType? ObjectNode(JsonObjectValue schema, string at, string irPath)
    {
        var members = Members(schema);

        // patternProperties allows keys additionalProperties doesn't speak for, each of its own schema, which is not read: an
        // object with it holds keys of any JSON whatever additionalProperties says.
        var patterned = members.ContainsKey("patternProperties");
        if (!members.TryGetValue("properties", out var properties))
        {
            if (patterned)
                return new IrRecord(new IrAnyJson(), []);

            // An object whose keys are data: every value of one type, like what json_objectagg builds; or of any JSON, when the
            // schema says nothing of them, which is what an object of any keys holds.
            if (members.TryGetValue("additionalProperties", out var values) && values.Value is JsonObjectValue)
            {
                var toAnyKey = Applying(schema);
                return Beside(new(() => Applied.OfAnyKey(toAnyKey.Value, schema)), values.Value, Child(at, "additionalProperties"), irPath + "{}") is var (type, nullable)
                    ? new IrRecord(type, nullable ? [Declared] : [])
                    : null;
            }

            return values?.Value is JsonOtherValue { Kind: System.Text.Json.JsonTokenType.False }
                ? new IrRef(define(irPath, [], false))
                : new IrRecord(new IrAnyJson(), []);
        }

        if (properties.Value is not JsonObjectValue keys)
        {
            Report(ConfigCodes.WrongKind, properties.Value, Child(at, "properties"), "must be an object: each key's name and schema.");
            return null;
        }

        var required = new HashSet<string>(StringComparer.Ordinal);
        if (members.TryGetValue("required", out var list))
        {
            if (list.Value is not JsonArrayValue array || array.Items.Any(i => i is not JsonStringValue))
            {
                Report(ConfigCodes.WrongKind, list.Value, Child(at, "required"), "must be an array of the keys that are always there.");
                return null;
            }

            foreach (var item in array.Items.Cast<JsonStringValue>())
            {
                if (!keys.Members.Any(k => k.Name == item.Value))
                    Report(ConfigCodes.RequiredUnknownKey, item, Child(at, "required"), $"names \"{item.Value}\", which is not in \"properties\".");
                required.Add(item.Value);
            }
        }

        // false closes the object; a schema beside "properties" is not read yet, so the keys it doesn't list may be any JSON.
        if (members.TryGetValue("additionalProperties", out var extra) && extra.Value is JsonObjectValue)
            Report(ConfigCodes.UncheckedKeyword, extra.Value, Child(at, "additionalProperties"), "is not supported beside \"properties\" yet, so the generated schema does not check it; the \"objects\" setting decides what happens to keys it does not list.");

        var fields = new List<IrField>();
        var applying = Applying(schema);
        foreach (var key in keys.Members)
        {
            var keyPath = Child(Child(at, "properties"), key.Name);
            Lazy<List<Applied<SchemaPlace>>> ofKey = new(() => Applied.OfKey(applying.Value, key.Name));
            if (Beside(ofKey, key.Value, keyPath, irPath + IrPath.Key(key.Name)) is not var (type, nullable))
                continue;
            if (Field(key, keyPath, type, nullable, required.Contains(key.Name), leftOut: Marks is not KeyMarks.None and var marks && Applied.Marked(ofKey.Value, marks)) is { } field)
                fields.Add(field);
        }

        // A column's object may hold keys its schema doesn't list unless the schema closes it: whoever wrote it may have added
        // them. FOR JSON writes exactly a declared result's keys.
        var closed = !patterned && members.TryGetValue("additionalProperties", out var rest) && rest.Value is JsonOtherValue { Kind: System.Text.Json.JsonTokenType.False };
        return new IrRef(define(irPath, [.. fields], column && !closed));
    }

    /// <summary>The schemas that apply to the value <paramref name="schema"/>, the one being read, does.</summary>
    private Lazy<List<Applied<SchemaPlace>>> Applying(JsonObjectValue schema)
    {
        var with = With(new Applied<SchemaPlace>(schema, Here));
        return new(() => Applied.Applying(with.Value));
    }

    /// <summary>The schemas beside the one being read, and <paramref name="another"/>.</summary>
    private Lazy<List<Applied<SchemaPlace>>> With(Applied<SchemaPlace> another)
    {
        var others = beside;
        return new(() => [.. others.Value, another]);
    }

    /// <summary>
    /// A key of an object: present always when required, but where OpenAPI lets one only read or only written be left out (<paramref name="leftOut"/>), and null when its type allows null. Where else a key may be left out
    /// depends on who wrote the JSON. FOR JSON leaves a key out exactly when it is null, so in a declared result a key not
    /// required is never null, and one that may be both is an error. An application writing a column's JSON may leave a key out or
    /// write it null as it likes, so in a column's JSON a key not required may be left out whatever its value (0.28).
    /// </summary>
    private IrField? Field(JsonMember key, string keyPath, IrType type, bool nullable, bool required, bool leftOut)
    {
        EquatableArray<IrNullReason> because = nullable ? [Declared] : [];
        if (required && !leftOut)
            return new IrField(key.Name, type, IrPresence.Always, because);
        if (column)
            return new IrField(key.Name, type, IrPresence.Optional, because);
        if (!IsNull(key.Value, nullable))
            return new IrField(key.Name, type, IrPresence.OmittedWhenNull, [Declared]);
        Report(ConfigCodes.OptionalAndNullable, key.Value, keyPath, required
            ? "may be both left out, since the document says it is only read or only written, and null, which haruspex can't express yet: FOR JSON leaves a null out, so make it not nullable, or take \"readOnly\" and \"writeOnly\" away."
            : "may be both left out and null, which haruspex can't express yet: FOR JSON leaves a null out, so make the key required, or not nullable.");
        return null;
    }

    private IrArray? ArrayNode(JsonObjectValue schema, string at, string irPath)
    {
        var members = Members(schema);

        // An array that says nothing of its items holds any JSON. With prefixItems (a tuple, as Zod writes one), items speaks only
        // for the items after the prefix, so neither says what every item is: they are any JSON, and prefixItems is not checked
        // (its warning says so). items: false allows no item at all, so the array is empty.
        if (members.ContainsKey("prefixItems"))
            return Bounded(new IrArray(new IrAnyJson()));
        if (SchemaDialects.HasBooleans(draft) && members.TryGetValue("items", out var none) && none.Value is JsonOtherValue { Kind: System.Text.Json.JsonTokenType.False })
            return new IrArray(new IrAnyJson()) { MaxItems = 0 };
        var applying = Applying(schema);
        var (type, nullable) = members.TryGetValue("items", out var items)
            ? Beside(new(() => Applied.OfItems(applying.Value)), items.Value, Child(at, "items"), irPath + "[]") is var (itemType, itemNullable) ? (itemType, itemNullable) : (null, false)
            : (new IrAnyJson(), false);
        if (type is null)
            return null;
        return Bounded(new IrArray(type) { ItemsNullableBecause = nullable ? [Declared] : [] });

        IrArray Bounded(IrArray array) => array with { MinItems = Count(members, "minItems", at), MaxItems = Count(members, "maxItems", at) };
    }

    /// <summary>
    /// The type of a value of any of <paramref name="variants"/>: any JSON when one is, which takes every value; the one when
    /// they are all one; else a union of them, each once.
    /// </summary>
    private static IrType Joined(List<IrType> variants)
    {
        var flat = variants.SelectMany(v => v is IrUnion union ? union.Variants : [v]).Distinct().ToList();
        if (flat.Any(v => v is IrAnyJson { ObjectOrArray: false }))
            return new IrAnyJson();
        return flat.Count == 1 ? flat[0] : new IrUnion([.. flat]);
    }

    /// <summary>
    /// One side's bound: <paramref name="inclusive"/> or <paramref name="exclusive"/>, the tighter where both are written (the exclusive
    /// one where they are equal). A value that isn't a number, a draft 4 boolean <c>exclusiveMinimum</c>, or a number no double can
    /// come near is reported and not read, which leaves the generated check wider, never narrower.
    /// </summary>
    private IrBound? Bound(Dictionary<string, JsonMember> members, string inclusive, string exclusive, string at, bool lower)
    {
        IrBound? tightest = null;
        JsonNumber? value = null;
        foreach (var (keyword, isInclusive) in new[] { (inclusive, true), (exclusive, false) })
        {
            if (!members.TryGetValue(keyword, out var member))
                continue;
            if (member.Value is not JsonOtherValue { Kind: System.Text.Json.JsonTokenType.Number } number || JsonNumber.Parse(number.Text) is not { } n)
            {
                Report(ConfigCodes.UncheckedKeyword, member, Child(at, keyword), "is not a number, as draft 2020-12 writes it (draft 4's boolean form is not read), so the generated schema does not check it.");
                continue;
            }

            if (!isInclusive && !SchemaDialects.HasExclusiveBounds(draft))
            {
                Report(ConfigCodes.UncheckedKeyword, member, Child(at, keyword), $"is a number, and {SchemaDialects.Name(draft)}, which the schema is read by, takes only true or false here, so the generated schema does not check it.");
                continue;
            }

            // No double is written past the greatest double's text (JSON.stringify writes it 1.7976931348623157e+308), so a lower bound
            // past it allows no number, and an upper one every number; and the plain decimal text of a number far smaller than any
            // double would be as long as its exponent. Such a bound is not checked.
            var place = n.Exponent + n.Digits.Length;
            if (!n.IsZero && (place < -400 || (n.Negative ? n < LeastText : n > GreatestText)))
            {
                Report(ConfigCodes.UncheckedKeyword, member, Child(at, keyword), "is a number past what a double holds, which a caller's number can't come near, so the generated schema does not check it.");
                continue;
            }

            var tighter = value is not { } held || (lower ? n > held : n < held) || (n == held && !isInclusive);
            if (tighter)
            {
                value = n;
                tightest = new IrBound(n.ToPlainDecimal(), isInclusive, Fact);
            }
        }

        return tightest;
    }

    private int? Count(Dictionary<string, JsonMember> members, string keyword, string at)
    {
        if (!members.TryGetValue(keyword, out var member))
            return null;
        if (member.Value is JsonOtherValue { Kind: System.Text.Json.JsonTokenType.Number } number
            && int.TryParse(number.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return n;
        }

        Report(ConfigCodes.WrongKind, member.Value, Child(at, keyword), "must be a whole number, zero or more.");
        return null;
    }

    /// <summary>The types a schema allows, or null when <c>type</c> is malformed (reported). Empty when it has none.</summary>
    private List<string>? Types(JsonObjectValue schema, string at)
    {
        if (!Members(schema).TryGetValue("type", out var type))
            return [];
        switch (type.Value)
        {
            case JsonStringValue one:
                return [one.Value];
            case JsonArrayValue many when many.Items.All(i => i is JsonStringValue):
                return [.. many.Items.Cast<JsonStringValue>().Select(i => i.Value)];
            default:
                Report(ConfigCodes.WrongKind, type.Value, Child(at, "type"), "must be a type's name, or an array of them.");
                return null;
        }
    }

    /// <summary>
    /// A <c>multipleOf</c> the generated function can check exactly, as its value: a number above 0 whose exponent, with its digits
    /// stripped of trailing zeros, is within <see cref="MostStepPlaces"/> of 0. Null where there is none or it is another, which
    /// <see cref="Keywords"/> reports.
    /// </summary>
    private static JsonNumber? StepOf(Dictionary<string, JsonMember> members) =>
        members.TryGetValue("multipleOf", out var member) && Above0(member.Value) is { } n && System.Numerics.BigInteger.Abs(n.Exponent) <= MostStepPlaces ? n : null;

    /// <summary>A JSON number above 0, or null for any other value.</summary>
    private static JsonNumber? Above0(JsonValue value) =>
        value is JsonOtherValue { Kind: System.Text.Json.JsonTokenType.Number } number && JsonNumber.Parse(number.Text) is { IsZero: false, Negative: false } n ? n : null;

    /// <summary>
    /// How far from 0 a step's exponent may be for the generated function to check it. A double's text has an exponent from about -340
    /// to 308, so the declaration's own check (<see cref="JsonNumber.IsMultipleOf"/>, exact within 4,096 places) answers every one.
    /// </summary>
    private const int MostStepPlaces = 1000;

    /// <summary>
    /// Whether a keyword refuses no value: an annotation, OpenAPI's own included, a schema's address, which is <c>id</c> in draft 4, or OpenAPI
    /// 3.0's <c>nullable</c>, which <see cref="Nullable"/> reads.
    /// </summary>
    private bool Annotates(string keyword) =>
        Annotations.Contains(keyword)
        || (keyword == "id" && draft == SchemaDraft.Draft4)
        || (keyword == "nullable" && draft == SchemaDraft.OpenApi30)
        || SchemaDialects.IsOpenApiAnnotation(keyword, draft, Current.Root);

    /// <summary>Warns of each keyword that is neither read nor an annotation: it is not checked.</summary>
    private void Keywords(JsonObjectValue schema, string at)
    {
        foreach (var member in schema.Members)
        {
            if (Annotates(member.Name) || Read.Contains(member.Name) || (bounds && Bounds.Contains(member.Name)))
                continue;
            if (bounds && member.Name == "multipleOf")
            {
                if (Above0(member.Value) is null)
                    Report(ConfigCodes.WrongKind, member.Value, Child(at, member.Name), "must be a number above 0.");
                else if (StepOf(Members(schema)) is null)
                    Report(ConfigCodes.UncheckedKeyword, member, Child(at, member.Name), $"is a step more than {MostStepPlaces} places from 1, past what a double's text comes near, so the generated schema does not check it.");
                continue;
            }

            Report(ConfigCodes.UncheckedKeyword, member, Child(at, member.Name), "is not supported yet, so the generated schema does not check it.");
        }
    }

    /// <summary>
    /// The value a <c>$ref</c> names, its target pushed on the stack of references with the document it is in; null when it names
    /// none, one already on the stack, or one outside the local files (reported). A reference is a URI: a file, relative to the
    /// document it is written in, and a JSON Pointer fragment; without a file, the same document; without a fragment, the whole file.
    /// </summary>
    private (JsonValue Value, string Path)? Follow(JsonObjectValue schema, string path)
    {
        var reference = Members(schema)["$ref"];
        var refPath = Child(path, "$ref");
        if (reference.Value is not JsonStringValue { Value: var target })
        {
            Report(ConfigCodes.WrongKind, reference.Value, refPath, "must be a reference: a file, a JSON Pointer after #, or both.");
            return null;
        }

        foreach (var sibling in schema.Members.Where(m => m.Name != "$ref" && !Annotates(m.Name)))
            Report(ConfigCodes.IgnoredBesideReference, sibling, Child(path, sibling.Name), "is ignored beside \"$ref\".");

        var (location, fragment) = SchemaAddresses.Split(target);
        var (document, from) = (Current, home);
        var at = new JsonLocation(document.File, refPath, reference.Value.Line, reference.Value.Column);
        if (book.Find(from, document, (JsonStringValue)reference.Value, draft, files.Relative) is { } match)
        {
            if (match.Held is not { } held)
                return Doubtful(at, target, match.Doubt, match.Remedy);
            NoteBeside(at, target, location, document, held);
            from = held;
        }
        else if (IsRemote(location))
        {
            Report(ConfigCodes.ForeignReference, reference.Value, refPath, Remote(location, SchemaDialects.IsOpenApi(draft) ? null : SchemaAddresses.Name(draft)));
            return null;
        }
        else if (location.Length > 0)
        {
            var folder = Path.GetDirectoryName(document.File) ?? "";
            var name = Uri.UnescapeDataString(location);
            if (from.Inside)
                return Doubtful(at, target, $" from a schema with an address of its own (\"{SchemaAddresses.Name(from.Draft)}\"), which a file is found from", "Remove that address, or write the schema where the reference is.");

            // Relative to the folder of the document it is written in: a schema file's, or the config file's.
            if (files.Load(folder, name, at, location, byUser: false) is not { } loaded)
                return null;
            read.Add(loaded.File);
            (document, from) = (loaded, from.On(loaded, location, draft));
        }

        if (from.Doubt is { } doubt)
            return Doubtful(at, target, $" from {doubt}, so where the pointer starts isn't sure", "Correct or remove it.");
        if (JsonPointer.Resolve(from.Value, from.Path, fragment) is not var (value, valuePath))
        {
            if (from.Inside && location.Length == 0 && JsonPointer.Resolve(document.Root, document.RootPath, fragment) is not null)
                return Doubtful(at, target, $" from a schema with an address of its own (\"{SchemaAddresses.Name(from.Draft)}\"), where a pointer starts, and names nothing there, though it does from the file's root", "Remove that address, or write the pointer from that schema.");
            Report(ConfigCodes.MissingReference, reference.Value, refPath, $"refers to \"{target}\", which names nothing: a fragment is a JSON Pointer, such as #/$defs/person.");
            return null;
        }

        if (!SchemaDialects.IsOpenApi(from.Draft) && book.Shares(from))
            return Doubtful(at, target, " from an address two schemas of the file have, so where the pointer starts isn't sure", "Give each schema an address of its own, or none.");
        if (refs.Any(r => ReferenceEquals(r.Target, value)))
        {
            Report(ConfigCodes.RecursiveSchema, reference.Value, refPath, $"refers to \"{target}\" inside itself: a recursive schema is not supported yet.");
            return null;
        }

        if (!Around(document, from, Uri.UnescapeDataString(fragment)))
            return null;
        refs.Push((value, document));
        return (value, valuePath);
    }

    /// <summary>
    /// Says that a reference names a schema its own file holds, where a file of the name is beside it and holds another: before, that file was read, and
    /// whoever wrote the reference may still mean it. A copy of the schema held, as a tool that bundles files leaves one, is no news, unless another draft reads it.
    /// </summary>
    private void NoteBeside(JsonLocation at, string target, string location, SchemaDocument document, SchemaHome held)
    {
        if (home.Inside || SchemaAddressBook.Beside(document, location) is not { } file || files.Peek(file) is not { Root: var other })
            return;
        var (draft, unread) = SchemaDialects.At(other, "");
        var why = !SameSchema(held.Value, other) ? "holds another" : unread is not null ? $"is in {unread.What}" : draft != held.Draft ? $"is read by {SchemaDialects.Name(draft)} and not by {SchemaDialects.Name(held.Draft)}" : null;
        if (why is null)
            return;
        var problem = ConfigCodes.HeldBesideFile.At(at, $"refers to \"{target}\", the address of the schema at {(held.Path.Length == 0 ? "the root" : held.Path)} of the same file, so that is read, and {files.Relative(file)}, which {why}, is not. To read the file, give the schema another address.");
        if (!problems.Contains(problem))
            problems.Add(problem);
    }

    /// <summary>Whether two schemas are the same JSON but for the address and the <c>$schema</c> each gives itself.</summary>
    private static bool SameSchema(JsonValue held, JsonValue file) =>
        held is JsonObjectValue one && file is JsonObjectValue other ? OpenApiSchemas.Same(Unnamed(one), Unnamed(other)) : OpenApiSchemas.Same(held, file);

    private static JsonObjectValue Unnamed(JsonObjectValue schema) => schema with { Members = [.. schema.Members.Where(m => m.Name is not ("$id" or "id" or "$schema"))] };

    /// <summary>Marks the declaration unread at a reference that may name either of two schemas, or none (reported). Always null.</summary>
    private (JsonValue Value, string Path)? Doubtful(JsonLocation at, string target, string why, string remedy)
    {
        NotRead(at, $"refers to \"{target}\"{why}", $"refers to \"{target}\"{why}. haruspex doesn't choose, so the declaration that reaches it isn't used. {remedy}");
        return null;
    }

    /// <summary>Whether a schema's location names something other than a local file: a URL of the network.</summary>
    public static bool IsRemote(string location) =>
        Uri.TryCreate(location, UriKind.Absolute, out var absolute) && absolute.Scheme != Uri.UriSchemeFile && !Path.IsPathRooted(location);

    /// <summary>Why a schema on the network is refused, whether a <c>$ref</c> or a column's <c>json</c> names it.</summary>
    /// <param name="location">The schema's location.</param>
    /// <param name="keyword">The keyword that would give a schema in the same file that address; null where none can have it.</param>
    public static string Remote(string location, string? keyword = null) =>
        $"refers to {location}, which is not a local file: haruspex never fetches a schema, so keep a copy beside this one and refer to it{(keyword is null ? "" : $", or put it in this one with that \"{keyword}\"")}.";

    /// <summary>The schema without one keyword, read again as if it were not written.</summary>
    private static JsonObjectValue Without(JsonObjectValue schema, string keyword) =>
        schema with { Members = [.. schema.Members.Where(m => m.Name != keyword)] };

    private static string Unique(string key, Func<string, bool> taken)
    {
        var candidate = key;
        for (var n = 2; taken(candidate); n++)
            candidate = key + "~" + n.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    private static Dictionary<string, JsonMember> Members(JsonObjectValue schema)
    {
        var members = new Dictionary<string, JsonMember>(StringComparer.Ordinal);
        foreach (var member in schema.Members)
            members[member.Name] = member;
        return members;
    }

    private void Report(DiagnosticCode code, JsonValue value, string path, string message) =>
        problems.Add(code.At(new JsonLocation(Current.File, path, value.Line, value.Column), message));

    private void Report(DiagnosticCode code, JsonMember member, string path, string message) =>
        problems.Add(code.At(new JsonLocation(Current.File, path, member.Line, member.Column), message));

    private static string Child(string path, string key) => ConfigPath.Child(path, key);
}

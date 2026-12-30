using Haruspex.Diagnostics;
using Haruspex.Emit.Types;
using Haruspex.Emit.TypeScript.Planning;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.TypeScript;

/// <summary>The plan: what a module declares, in what order, what it imports, and what it refuses before building anything.</summary>
public class TypeScriptPlannerTests
{
    private static readonly IrScalar Number = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static IrObjectType Type(params IrType[] fields) =>
        new([.. fields.Select((t, i) => new IrField("f" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), t, IrPresence.Always, []))]);

    private static IrObject Procedure(string id, params IrResult[] results) =>
        new(id, id.Split('.')[1].ToUpperInvariant(), IrObjectKind.Procedure, "p.sql:1:1", [], [.. results]);

    private static IrDocument Document(Dictionary<string, IrObjectType> types, params IrObject[] objects) => new(new IrSource("tsql"), [.. objects], types, []);

    private static IrResult Json(IrType type) => new(IrEncoding.Json, type, []);

    private static IrResult Rows(string row) => new(IrEncoding.Rowset, new IrArray(new IrRef(row)), []);

    /// <summary>The emitter's settings, which the plan carries and never reads.</summary>
    private static readonly object Options = new();

    private static TypeScriptPlan<object> Plan(IrDocument document) => TypeScriptPlanner.Plan(document, Options, "z").Expected();

    /// <summary>What the plan refused, written as the CLI writes it.</summary>
    private static string Refused(IrDocument document) =>
        Assert.Single(Assert.IsType<Failed<TypeScriptPlan<object>>>(TypeScriptPlanner.Plan(document, Options, "z")).Diagnostics).ToString();

    /// <summary>
    /// A module that imports its validator as a namespace (Valibot's <c>import * as v</c>) refuses a procedure or type of that name,
    /// whose exported type couldn't share it (TS2395); one that imports it by name (Zod's <c>{ z }</c>) takes one.
    /// </summary>
    [Fact]
    public void A_name_the_validator_s_namespace_takes_is_refused_only_where_it_is_imported_as_a_namespace()
    {
        var procedure = new IrObject("s.v", "v", IrObjectKind.Procedure, "p.sql:1:1", [], [Rows("Row")]);
        var document = Document(new() { ["Row"] = Type(Number) }, procedure);

        Assert.Equal(
            "haruspex: error HAR5001: The IR name 'v' is the name the module imports its validator under, which a type can't share; name it otherwise.",
            Assert.Single(Assert.IsType<Failed<TypeScriptPlan<object>>>(TypeScriptPlanner.Plan(document, Options, "v", namespaceImport: true)).Diagnostics).ToString());
        Assert.IsType<Succeeded<TypeScriptPlan<object>>>(TypeScriptPlanner.Plan(document, Options, "v"));
        var row = Document(new() { ["v"] = Type(Number) }, Procedure("s.p", Rows("v")));
        Assert.IsType<Failed<TypeScriptPlan<object>>>(TypeScriptPlanner.Plan(row, Options, "v", namespaceImport: true));
    }

    private static List<string> Order(TypeScriptPlan<object> plan) =>
        [.. plan.Entries.Select(e => e switch
        {
            TypeScriptPlanEntry.NamedType named => named.Name,
            TypeScriptPlanEntry.TableRow row => row.Name,
            TypeScriptPlanEntry.Procedure procedure => procedure.Object.Id,
        })];

    [Fact]
    public void Declares_each_type_after_those_it_uses_and_before_its_first_procedure()
    {
        var plan = Plan(Document(
            new() { ["Order"] = Type(new IrRef("Customer")), ["Customer"] = Type(Number), ["Note"] = Type(Number) },
            Procedure("s.b_notes", Rows("Note")),
            Procedure("s.a_orders", Json(new IrRef("Order")))));

        Assert.Equal(["Customer", "Order", "s.a_orders", "Note", "s.b_notes"], Order(plan));
    }

    [Fact]
    public void A_type_two_procedures_share_is_declared_once()
    {
        var plan = Plan(Document(
            new() { ["Shared"] = Type(Number) },
            Procedure("s.one", Rows("Shared")),
            Procedure("s.two", Rows("Shared"))));

        Assert.Equal(["Shared", "s.one", "s.two"], Order(plan));
    }

    [Fact]
    public void A_type_no_result_reaches_is_not_declared()
    {
        var plan = Plan(Document(new() { ["Row"] = Type(Number), ["Orphan"] = Type(Number) }, Procedure("s.p", Rows("Row"))));

        Assert.Equal(["Row", "s.p"], Order(plan));
    }

    [Fact]
    public void A_type_inside_json_text_in_a_rowset_is_planned_as_json()
    {
        var plan = Plan(Document(
            new() { ["Row"] = Type(new IrJsonText(new IrRef("Payload"))), ["Payload"] = Type(Number) },
            Procedure("s.p", Rows("Row"))));

        Assert.Equal(
            [new TypeScriptPlanEntry.NamedType("Payload", plan.Document.Types["Payload"], IrEncoding.Json), new TypeScriptPlanEntry.NamedType("Row", plan.Document.Types["Row"], IrEncoding.Rowset)],
            plan.Entries.OfType<TypeScriptPlanEntry.NamedType>());
    }

    [Fact]
    public void Imports_are_grouped_by_module_with_modules_and_names_sorted()
    {
        var plan = Plan(Document(
            new() { ["Row"] = Type(new IrImport("Zeta", "./b"), new IrImport("Alpha", "./b"), new IrImport("Mid", "@app/a"), new IrImport("Alpha", "./b")) },
            Procedure("s.p", Rows("Row"))));

        Assert.Equal([new TypeScriptImport("./b", ["Alpha", "Zeta"]), new TypeScriptImport("@app/a", ["Mid"])], plan.Imports);
    }

    [Fact]
    public void A_name_imported_from_two_modules_is_refused()
    {
        var document = Document(new() { ["Row"] = Type(new IrImport("S", "./a"), new IrImport("S", "./b")) }, Procedure("s.p", Rows("Row")));

        Assert.Equal("haruspex: error HAR5003: 'S' is imported from both './a' and './b'.", Refused(document));
    }

    /// <summary>
    /// The Valibot module writes a recursive type's other properties as an object of their own, <c>NodeFields</c>, which an import of that name
    /// would clash with (TS2440). The other modules write no such object, and a type that isn't recursive has none.
    /// </summary>
    [Theory]
    [InlineData("NodeFields", true)]
    [InlineData("RowFields", false)]
    public void An_imported_name_the_valibot_module_gives_a_recursive_type_s_fields_is_refused_there_only(string name, bool refused)
    {
        var node = new IrObjectType([
            new IrField("id", Number, IrPresence.Always, []),
            new IrField("child", new IrRef("Node"), IrPresence.Optional, []),
            new IrField("own", new IrImport(name, "./a"), IrPresence.Always, []),
        ]);
        var document = Document(new() { ["Row"] = Type(new IrRef("Node")), ["Node"] = node }, Procedure("s.p", Json(new IrRef("Row"))));

        Assert.IsType<Succeeded<string>>(ZodEmitter.Emit(document));
        Assert.IsType<Succeeded<string>>(TypesEmitter.Emit(document));
        if (!refused)
        {
            Assert.IsType<Succeeded<string>>(ValibotEmitter.Emit(document));
            return;
        }

        Assert.Equal(
            "haruspex: error HAR5004: The imported name 'NodeFields' is also a name this module defines or uses.",
            Assert.Single(Assert.IsType<Failed<string>>(ValibotEmitter.Emit(document)).Diagnostics).ToString());
    }

    [Theory]
    [InlineData("RowSchema")]
    [InlineData("z")]
    [InlineData("jsonText")]
    [InlineData("jsonTypeRefuses")]
    [InlineData("escapedJson")]
    public void An_imported_name_the_module_binds_is_refused(string name)
    {
        var document = Document(new() { ["Row"] = Type(new IrImport(name, "./a")) }, Procedure("s.p", Rows("Row")));

        Assert.Equal($"haruspex: error HAR5004: The imported name '{name}' is also a name this module defines or uses.", Refused(document));
    }

    [Fact]
    public void Every_refusal_is_reported_not_only_the_first()
    {
        var document = Document(new() { ["string"] = Type(new IrImport("S", "./a"), new IrImport("S", "./b")) }, Procedure("s.p", Rows("string")));

        Assert.Equal(
            [
                "haruspex: error HAR5003: 'S' is imported from both './a' and './b'.",
                "haruspex: error HAR5001: The IR name 'string' is not a valid TypeScript identifier.",
            ],
            Assert.IsType<Failed<TypeScriptPlan<object>>>(TypeScriptPlanner.Plan(document, Options, "z")).Diagnostics.Select(d => d.ToString()));
    }

    [Fact]
    public void A_type_name_that_typescript_reserves_is_refused()
    {
        var document = Document(new() { ["string"] = Type(Number) }, Procedure("s.p", Rows("string")));

        Assert.Equal("haruspex: error HAR5001: The IR name 'string' is not a valid TypeScript identifier.", Refused(document));
    }

    [Fact]
    public void A_type_one_result_reads_as_rows_and_another_as_json_is_refused()
    {
        var document = Document(new() { ["Shared"] = Type(Number) }, Procedure("s.rows", Rows("Shared")), Procedure("s.json", Json(new IrRef("Shared"))));

        // haruspex's front end never makes one, but an IR is a file anything can write.
        Assert.Equal("haruspex: error HAR5005: The type Shared is read both as rows and as JSON, so one schema can't check it.", Refused(document));
    }

    [Fact]
    public void A_field_whose_key_would_set_the_prototype_is_refused()
    {
        // A FOR JSON alias, a json_object key or a declared result can give the key; Zod never checks a key of this name.
        var document = Document(new() { ["Row"] = new([new IrField("__proto__", Number, IrPresence.Always, [])]) }, Procedure("s.p", Rows("Row")));

        Assert.Equal(
            "p.sql:1:1: error HAR5008: The type Row, which s.p returns, has a key named __proto__, which the schema never checks and an object literal can't hold; name it otherwise in the SQL.",
            Refused(document));
    }

    [Fact]
    public void A_parameter_whose_key_would_set_the_prototype_is_refused()
    {
        var document = Document([], new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@__proto__", Number, false, new IrPassedIn())], []));

        Assert.Equal(
            "p.sql:1:1: error HAR5008: s.p has a parameter named @__proto__, which as a key of its parameters' object the schema never checks and an object literal can't hold; rename the parameter.",
            Refused(document));
    }

    [Fact]
    public void A_table_types_column_whose_key_would_set_the_prototype_is_refused()
    {
        var row = new IrObjectType([new IrField("__proto__", Number, IrPresence.Always, [])]) { Identity = new IrTypeIdentity(IrTypeOwner.TableType, "s.lines", "<s.lines>") };
        var document = Document(
            new() { ["LinesRow"] = row },
            new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@t", new IrArray(new IrRef("LinesRow")), true, new IrPassedTable("s.lines"))], []));

        Assert.Equal(
            "p.sql:1:1: error HAR5008: The type LinesRow, which s.p takes, has a key named __proto__, which the schema never checks and an object literal can't hold; name it otherwise in the SQL.",
            Refused(document));
    }

    [Theory]
    [InlineData("constructor")]
    [InlineData("prototype")]
    [InlineData("hasOwnProperty")]
    [InlineData("toString")]
    public void A_json_key_named_as_a_member_every_object_inherits_is_an_ordinary_key(string key)
    {
        // Only __proto__ is special in an object literal; these become own keys, which Zod checks (observed with the pinned
        // Zod: a value of another type fails, and so does an object without the key), and JSON.parse makes them own keys.
        var document = Document(new() { ["Row"] = new([new IrField(key, Number, IrPresence.Always, [])]) }, Procedure("s.p", Json(new IrRef("Row"))));

        Assert.Equal(["Row", "s.p"], Order(Plan(document)));
        Assert.Contains($"  {key}: z.int32(),\n", ZodEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("constructor")]
    [InlineData("hasOwnProperty")]
    [InlineData("toString")]
    [InlineData("valueOf")]
    [InlineData("isPrototypeOf")]
    [InlineData("propertyIsEnumerable")]
    [InlineData("toLocaleString")]
    [InlineData("__defineGetter__")]
    [InlineData("__lookupSetter__")]
    public void A_column_named_as_a_member_every_object_inherits_is_refused_in_rows(string column)
    {
        // The mssql driver takes such a column for one repeated, and hands over [inherited member, value]
        // (A_column_named_as_a_member_every_object_inherits_comes_back_as_an_array), so no schema of the value holds.
        var document = Document(new() { ["Row"] = new([new IrField(column, Number, IrPresence.Always, [])]) }, Procedure("s.p", Rows("Row")));

        Assert.Equal(
            $"p.sql:1:1: error HAR5009: The type Row, which s.p returns as rows, has a column named {column}, which the mssql driver hands over as an array of the member every object inherits and the value; name it otherwise in the SQL.",
            Refused(document));
    }

    [Theory]
    [InlineData("@constructor", "default")]
    [InlineData("@valueOf", "default")]
    [InlineData("@toString", "output")]
    [InlineData("@hasOwnProperty", "output with a default")]
    [InlineData("@__lookupSetter__", "table")]
    public void A_parameter_that_may_be_left_out_named_as_a_member_every_object_inherits_is_refused(string name, string kind)
    {
        // Left out, its key reads the inherited member, which Zod and Valibot alike check as the value given (observed with the
        // pinned versions: "expected number, received function"), and the function binds; so the parameter can't be left out.
        IrParameter parameter = kind switch
        {
            "default" => new(name, Number, true, new IrPassedIn()),
            "output" => new(name, Number, false, new IrPassedOut()),
            "output with a default" => new(name, Number, true, new IrPassedOut()),
            // A table-valued parameter may always be left out, default or not: the server reads no rows.
            _ => new(name, new IrArray(new IrRef("LinesRow")), false, new IrPassedTable("s.lines")),
        };
        var row = new IrObjectType([new IrField("n", Number, IrPresence.Always, [])]) { Identity = new IrTypeIdentity(IrTypeOwner.TableType, "s.lines", "<s.lines>") };
        var document = Document(new() { ["LinesRow"] = row }, new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [parameter], []));

        Assert.Equal(
            $"p.sql:1:1: error HAR5010: s.p has a parameter named {name}, which may be left out, and every object inherits a member of that name, so a call that leaves it out is checked as if it gave that member; rename the parameter.",
            Refused(document));
    }

    [Theory]
    [InlineData("@constructor", "no default")]
    [InlineData("@toString", "no default")]
    [InlineData("@constructor", "a NULL default the procedure refuses")]
    [InlineData("@prototype", "a default")]
    public void A_parameter_that_must_be_given_named_as_a_member_every_object_inherits_is_an_ordinary_key(string name, string kind)
    {
        // Given, the key is an own key of the parameters' object. A NULL default the procedure refuses must be given too (decision
        // 0161), so its key is required; prototype is no inherited member, so it may be left out.
        IrParameter parameter = kind switch
        {
            "no default" => new(name, Number, false, new IrPassedIn()),
            "a NULL default the procedure refuses" => new(name, Number, true, new IrPassedIn(new IrNullRefused([new IrRefusal("p.sql:2:1", "50001")], defaultRefused: true))),
            _ => new(name, Number, true, new IrPassedIn()),
        };
        var document = Document([], new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [parameter], []));

        Assert.Equal(["s.p"], Order(Plan(document)));
    }

    [Fact]
    public void A_column_named_prototype_is_an_ordinary_column_in_rows() =>
        Assert.Equal(["Row", "s.p"], Order(Plan(Document(new() { ["Row"] = new([new IrField("prototype", Number, IrPresence.Always, [])]) }, Procedure("s.p", Rows("Row"))))));

    private static readonly IrNullReason MayBeNull = new(IrNullRule.NullableColumn, "s.t.c");

    [Theory]
    [InlineData("constructor", IrPresence.OmittedWhenNull)]
    [InlineData("valueOf", IrPresence.Optional)]
    public void A_key_of_json_that_may_be_absent_named_as_a_member_every_object_inherits_is_refused(string key, IrPresence presence)
    {
        var card = new IrObjectType([new IrField(key, Number, presence, presence == IrPresence.Optional ? [] : [MayBeNull])]);

        Assert.Equal(
            $"haruspex: error HAR5011: The type Card, which s.p returns, has a key named {key}, which may be absent, and every object inherits a member of that name, so a value without the key is checked as if it held that member; name it otherwise in the SQL, or have it always written.",
            Refused(Document(new() { ["Card"] = card }, Procedure("s.p", new IrResult(IrEncoding.Json, new IrRef("Card"), [])))));
    }

    [Fact]
    public void Such_a_key_in_a_parameter_s_json_is_refused_too()
    {
        var card = new IrObjectType([new IrField("toString", Number, IrPresence.Optional, [])]);
        var parameter = new IrParameter("@card", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), false, new IrPassedIn()) { InferredContent = new IrRef("Card") };

        Assert.StartsWith("haruspex: error HAR5011: The type Card, which s.p takes, has a key named toString,", Refused(Document(new() { ["Card"] = card }, new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [parameter], []))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_only_some_objects_of_a_union_have_is_refused_at_any_depth()
    {
        static IrObjectType Holding(string type) => new([new IrField("x", new IrArray(new IrRef(type)), IrPresence.Always, [])]);
        var document = Document(
            new()
            {
                ["A"] = new([new IrField("a", Number, IrPresence.Always, [])]),
                ["B"] = new([new IrField("constructor", Number, IrPresence.Always, [])]),
                ["Left"] = Holding("A"),
                ["Right"] = Holding("B"),
            },
            Procedure("s.p", new IrResult(IrEncoding.Json, new IrUnion([new IrRef("Left"), new IrRef("Right")]), [])));

        Assert.Equal(
            "haruspex: error HAR5011: s.p returns one of several objects, of which only some have a key named constructor, and every object inherits a member of that name, so a value without the key is checked as if it held that member; name it otherwise in the SQL.",
            Refused(document));
    }

    private static readonly IrUnknownType Unknown = new(IrUnknownReason.UnsupportedExpression);

    /// <summary>
    /// A key always written, whose type takes any value, takes the function an object without the key inherits. So a sibling's
    /// <c>{"id":1}</c> would be taken for this object and given back with that function in it. The sibling lists no such key: it is open, a map or any JSON.
    /// </summary>
    [Theory]
    [InlineData("unknown", "open")]
    [InlineData("import", "map")]
    [InlineData("a union with an unknown", "any JSON")]
    [InlineData("unknown", "any JSON below")]
    public void A_key_of_a_union_whose_type_would_take_the_inherited_member_is_refused(string kind, string sibling)
    {
        Assert.Equal(
            "haruspex: error HAR5011: s.p returns one of several values, of which one has a key named constructor that any value is accepted for, and every object inherits a member of that name, so another of them without the key could be taken for it, with that member added; name it otherwise in the SQL.",
            Refused(Beside(
                kind switch { "import" => new IrImport("Own", "./own"), "unknown" => Unknown, _ => new IrUnion([Number, Unknown]) },
                sibling switch { "open" => new IrRef("Open"), "map" => new IrRecord(Number, []), _ => new IrAnyJson() },
                below: sibling == "any JSON below")));
    }

    /// <summary>A type that refuses a function refuses the object without the key, and beside a scalar no other object can be taken for it.</summary>
    [Fact]
    public void A_key_of_a_union_that_no_other_value_could_be_taken_for_is_ordinary()
    {
        Assert.Equal(["Card", "s.p"], Order(Plan(Beside(new IrAnyJson(), new IrAnyJson()))));
        Assert.Equal(["Card", "s.p"], Order(Plan(Beside(Unknown, Number))));
    }

    /// <summary>A procedure that returns a <c>Card</c>, with an always written key <c>constructor</c>, or <paramref name="sibling"/>.</summary>
    private static IrDocument Beside(IrType constructor, IrType sibling, bool below = false)
    {
        var types = new Dictionary<string, IrObjectType> { ["Card"] = new([new IrField("id", Number, IrPresence.Optional, []), new IrField("constructor", constructor, IrPresence.Always, [])]) };
        if (sibling is IrRef open)
            types[open.Name] = new([new IrField("id", Number, IrPresence.Optional, [])]) { Open = true };
        if (below)
            types["Outer"] = new([new IrField("card", new IrArray(new IrRef("Card")), IrPresence.Always, [])]);
        return Document(types, Procedure("s.p", new IrResult(IrEncoding.Json, new IrUnion([new IrRef(below ? "Outer" : "Card"), sibling]), [])));
    }

    /// <summary>A key left out when null whose value is never null is always written, and <c>prototype</c> is no inherited member.</summary>
    [Theory]
    [InlineData("constructor", IrPresence.Always)]
    [InlineData("constructor", IrPresence.OmittedWhenNull)]
    [InlineData("prototype", IrPresence.Optional)]
    public void A_key_of_json_always_written_or_named_as_no_inherited_member_is_ordinary(string key, IrPresence presence) =>
        Assert.Equal(["Card", "s.p"], Order(Plan(Document(new() { ["Card"] = new([new IrField(key, Number, presence, [])]) }, Procedure("s.p", new IrResult(IrEncoding.Json, new IrRef("Card"), []))))));

    [Fact]
    public void A_procedure_whose_results_cannot_be_listed_is_planned_alone()
    {
        var unlisted = new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], null);

        Assert.Equal(["s.p"], Order(Plan(Document([], unlisted))));
    }
}

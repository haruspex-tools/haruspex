using Haruspex.Collections;
using Haruspex.Emit.Mssql;
using Haruspex.Emit.Types;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.TypeScript;

/// <summary>
/// Every place an emitter writes text of the database's or the project's, given text that would break it there: a quote of either
/// kind, a backslash, what ends a comment, and what an editor reads as a tag. <see cref="TypeScriptTextTests"/> holds what makes such
/// text safe; these hold that each place asks for it, in all the modules written from one document. That the
/// modules compile is the emit check's, which writes the same document's.
/// </summary>
public class AwkwardNamesTests
{
    private const string Hazards = "Ends */ here, it's \"quoted\".\n@deprecated not a tag";

    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static readonly IrNullReason NoRows = new(IrNullRule.EmptySubquery, "p.sql:3:9");

    private static readonly IrFactSource Check = new(IrFactSourceKind.Check, "ck");

    private static readonly IrFactSource Declared = new(IrFactSourceKind.Type, "t");

    private static IrField Field(string name, IrType type, IrPresence presence = IrPresence.Always) =>
        new(name, type, presence, presence == IrPresence.Always ? [] : [NoRows]) { Description = Hazards };

    private static IrScalar Text(IrValueMatch match, IrFold? fold) => new(IrScalarKind.String, null, "varchar(9)")
    {
        Facets = new IrFacets(Values: new IrValueSet([new IrValue("5\" it's \\", IsString: true)], match, [Check], fold is null ? null : "it's \"folded\"")),
    };

    /// <summary>A procedure with a field of <paramref name="imported"/>, its recursive JSON, its table type and its query file, with awkward text in each place a name or a description goes. A parameter's name can't hold a quote in T-SQL, and nothing in the IR says so.</summary>
    internal static IrDocument Document(IrType imported)
    {
        var fold = new IrFold("\"", new Dictionary<string, string> { ["it's \"a\""] = "\"'" }.ToEquatableMap(f => f.Key, f => f.Value));
        var tree = new IrObjectType(
        [
            Field("its \"own\" key", Int),
            Field("its \"kids\"", new IrArray(new IrRef("Tree")), IrPresence.OmittedWhenNull),
            Field("it's \"either\"", new IrUnion([new IrArray(new IrRef("Tree")), new IrRef("Leaf"), new IrRef("Bud")]), IrPresence.OmittedWhenNull),
            Field("mixed", new IrUnion([new IrArray(new IrRef("Tree")), Text(IrValueMatch.Canonical, fold)]), IrPresence.OmittedWhenNull),
            Field("exact", Text(IrValueMatch.Exact, null)),
            Field("folded", Text(IrValueMatch.Canonical, fold)),
            Field("padded", Text(IrValueMatch.Padded, null)),
            Field("imported", imported),
        ])
        {
            Recursive = true,
        };
        var leaf = new IrObjectType([Field("a \"leaf\"", Int)]);
        var bud = new IrObjectType([Field("a \"bud\"", Int)]);
        var card = new IrObjectType([new IrField("a \"card\"", Int, IrPresence.Always, [])]);
        var row = new IrObjectType([new IrField("it's a \"column\"", Int, IrPresence.Always, [])])
        {
            Identity = new IrTypeIdentity(IrTypeOwner.TableType, "o'shop.it's a \"list\"", "<o'shop.it's a \"list\">"),
        };
        var get = new IrObject(
            "o'shop.it's */ a \"tree\"", "Get", IrObjectKind.Procedure, "p.sql:1:1",
            [
                new IrParameter("@odd'#name", Int, false, new IrPassedIn()) { Description = Hazards },
                new IrParameter("@odd'#out", new IrScalar(IrScalarKind.Number, IrFormat.Decimal, "decimal(38,2)", new IrFacets(Digits: new IrDigits(38, 2, Declared))), false, new IrPassedOut()),
                new IrParameter("@odd'#xml", new IrScalar(IrScalarKind.Xml, null, "xml"), HasDefault: true, new IrPassedOut()),
                new IrParameter("@lines", new IrArray(new IrRef("ListRow")), HasDefault: true, Passing: new IrPassedTable("o'shop.it's a \"list\"")),
            ],
            [new IrResult(IrEncoding.Json, new IrArray(new IrRef("Tree")), [])])
        {
            Description = Hazards,
        };
        var query = new IrObject("sql/it's.sql", "Its", IrObjectKind.Query, "sql/it's.sql:1:1", [new IrParameter("@odd'#id", Int, false, new IrPassedIn())], [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("CardRow")), [])])
        {
            Text = "SELECT 1 AS [a \"card\"] /* it's */ WHERE @odd'#id > 0;\n",
        };
        return new IrDocument(new IrSource("tsql"), [get, query], new Dictionary<string, IrObjectType> { ["Tree"] = tree, ["Leaf"] = leaf, ["Bud"] = bud, ["CardRow"] = card, ["ListRow"] = row }, [])
        {
            Folds = new Dictionary<string, IrFold> { ["it's \"folded\""] = fold }.ToEquatableMap(f => f.Key, f => f.Value),
            TableTypes = new Dictionary<string, IrTableType>
            {
                ["o'shop.it's a \"list\""] = new("o'shop", "it's a \"list\"", [new IrTableColumn("it's a \"column\"", "int", false) { Type = Int }], "t.sql:1:1"),
            }.ToEquatableMap(t => t.Key, t => t.Value),
        };
    }

    /// <summary>The document's modules, by the emitter that writes each.</summary>
    private static readonly Dictionary<string, string> Modules = new()
    {
        ["zod"] = ZodEmitter.Emit(Document(new IrImport("ASchema", "./it's"))).Expected(),
        ["valibot"] = ValibotEmitter.Emit(Document(new IrImport("ASchema", "./it's"))).Expected(),
        ["types"] = TypesEmitter.Emit(Document(new IrImport("ASchema", "./it's"))).Expected(),
        ["mssql"] = MssqlEmitter.Emit(Document(new IrImport("ASchema", "./it's")), new MssqlOptions { SchemaModule = "./it's.js", IsReserved = TypeScriptNames.IsReserved }).Expected(),
    };

    [Theory]
    [InlineData("import { ASchema } from './it\\'s'\n")]
    [InlineData("""  "it's \"folded\"": {""" + "\n")]
    [InlineData("""    ignored: "\u0022",""" + "\n")]
    [InlineData("""    classes: [["it's \"a\"", "\u0022'"]],""" + "\n")]
    [InlineData("""  "its \"own\" key": z.int32().describe("Ends */ here, it's \"quoted\".\n@deprecated not a tag"),""" + "\n")]
    [InlineData("""  get "its \"kids\""() { return z.array(TreeSchema).optional()""")]
    [InlineData("""LeafSchema.extend({ "a \"bud\"": z.never().optional() })""")]
    [InlineData("""  exact: z.enum(["5\" it's \\"])""")]
    [InlineData("""  folded: z.preprocess(canonicalOf(folds["it's \"folded\""], ["5\" it's \\"]), z.enum(["5\" it's \\"]))""")]
    [InlineData("""  padded: z.string().regex(/^(?:5\u0022\u0020it\u0027s\u0020\u005c)\u0020*$/)""")]
    [InlineData("""  "odd'#out": z.number()""")]
    public void A_zod_module_quotes_each_name_and_value_where_it_writes_it(string written) =>
        Assert.Contains(written, Modules["zod"], StringComparison.Ordinal);

    [Theory]
    [InlineData("import { ASchema } from './it\\'s'\n")]
    [InlineData("""  "it's \"folded\"": {""" + "\n")]
    [InlineData("""    ignored: "\u0022",""" + "\n")]
    [InlineData("""    classes: [["it's \"a\"", "\u0022'"]],""" + "\n")]
    [InlineData("""v.description("Ends */ here, it's \"quoted\".\n@deprecated not a tag")),""" + "\n")]
    [InlineData("""  "its \"own\" key": v.pipe(""")]

    // A recursive type's own fields are written twice, in its type and in its schema, and a key refused inside one is part of the type.
    [InlineData("""  "its \"kids\""?: Tree[] | undefined""" + "\n")]
    [InlineData("""(v.InferOutput<typeof LeafSchema> & { "a \"bud\""?: never | undefined })""")]
    [InlineData("""  mixed?: (Tree[] | "5\" it's \\")""")]
    [InlineData("""  "its \"kids\"": v.pipe(v.optional(v.array(v.lazy(() => TreeSchema)))""")]
    [InlineData("""  "a \"bud\"": v.optional(v.never()),""" + "\n")]
    [InlineData("""  exact: v.pipe(v.picklist(["5\" it's \\"])""")]
    [InlineData("""v.transform(canonicalOf(folds["it's \"folded\""], ["5\" it's \\"])), v.picklist(["5\" it's \\"]))""")]
    [InlineData("""  padded: v.pipe(v.string(), v.regex(/^(?:5\u0022\u0020it\u0027s\u0020\u005c)\u0020*$/)""")]
    [InlineData("""  "odd'#out": v.nullable(""")]
    public void A_valibot_module_quotes_each_name_and_value_where_it_writes_it(string written) =>
        Assert.Contains(written, Modules["valibot"], StringComparison.Ordinal);

    [Theory]
    [InlineData("import type { ASchema } from './it\\'s'\n")]
    [InlineData("""  "its \"own\" key": number""" + "\n")]
    [InlineData("""  "its \"kids\""?: Tree[] | undefined""" + "\n")]
    [InlineData("""{ "a \"leaf\"": number; "a \"bud\""?: undefined }""")]
    [InlineData("""  exact: "5\" it's \\""" + "\"\n")]
    [InlineData("""   * It is one of "5\" it's \\", as the database compares strings""")]
    [InlineData("""  "odd'#out": number | null""" + "\n")]
    public void A_module_of_types_quotes_each_name_and_value_where_it_writes_it(string written) =>
        Assert.Contains(written, Modules["types"], StringComparison.Ordinal);

    [Theory]
    [InlineData("import type * as types from './it\\'s.js'\n")]
    [InlineData("} from './it\\'s.js'\n")]
    [InlineData("""params: types.GetParams & { 'odd\'#xml'?: never }""")]
    [InlineData("""new ParameterError('o\'shop.it\'s */ a "tree"', issues))""")]
    [InlineData("""  if (p['odd\'#xml'] !== undefined) throw new ParameterError('o\'shop.it\'s */ a "tree"', [""")]
    [InlineData("""Omit<types.GetOutput, 'odd\'#xml'>""")]
    [InlineData("""path: ['odd\'#xml'] }])""" + "\n")]
    [InlineData("""  request.input('odd\'#name', sql.Int, p['odd\'#name'])""" + "\n")]
    [InlineData("""table('o\'shop', 'it\'s a "list"', [['it\'s a "column"', sql.Int]], p.lines))""" + "\n")]
    [InlineData("""'odd\'#out': fromDecimalText(response.output['odd\'#out'])""")]
    [InlineData("""request.execute('o\'shop.it\'s */ a "tree"')""" + "\n")]
    [InlineData("""new ResultError('o\'shop.it\'s */ a "tree"', 'the results'""")]
    [InlineData("""new ResultError('o\'shop.it\'s */ a "tree"', 'the OUTPUT parameters'""")]
    [InlineData("""'SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SELECT 1 AS [a "card"] /* it\'s */ WHERE @odd\'#id > 0;\n')""" + "\n")]
    [InlineData("""  request.input('params', sql.NVarChar(sql.MAX), '@odd\'#id int')""" + "\n")]
    public void A_module_of_functions_quotes_each_name_where_it_writes_it(string written) =>
        Assert.Contains(written, Modules["mssql"], StringComparison.Ordinal);

    /// <summary>
    /// A description heads the comment of what it describes: a field, a parameter, a procedure's parameters and its results, and its
    /// function. The text it is given again as a value, in <c>describe</c>, is the database's own.
    /// </summary>
    [Theory]
    [InlineData("zod", "  ", "\n  \"its \\\"own\\\" key\"")]
    [InlineData("zod", "  ", "\n  \"odd'#name\"")]
    [InlineData("zod", "", "o'shop.it's *\\/ a \"tree\": its parameters, checked before anything is sent.")]
    [InlineData("zod", "", "o'shop.it's *\\/ a \"tree\": returns JSON.")]
    [InlineData("valibot", "  ", "\n  \"its \\\"own\\\" key\"")]
    [InlineData("valibot", "  ", "\n  \"odd'#name\"")]
    [InlineData("valibot", "", "o'shop.it's *\\/ a \"tree\": its parameters, checked before anything is sent.")]
    [InlineData("valibot", "", "o'shop.it's *\\/ a \"tree\": returns JSON.")]
    [InlineData("types", "  ", "\n  \"its \\\"own\\\" key\"")]
    [InlineData("types", "", "o'shop.it's *\\/ a \"tree\": its parameters. Nothing here checks them.")]
    [InlineData("types", "", "o'shop.it's *\\/ a \"tree\": returns JSON.")]
    [InlineData("mssql", "", "Calls o'shop.it's *\\/ a \"tree\".")]
    public void A_description_can_neither_end_the_comment_it_heads_nor_write_a_tag(string module, string indent, string then)
    {
        var description = $"{indent}/**\n{indent} * Ends *\\/ here, it's \"quoted\".\n{indent} * \\@deprecated not a tag\n";
        var follows = then[0] == '\n' ? $"{indent} */{then}" : $"{indent} * {then}\n";

        Assert.Contains(description + follows, Modules[module], StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?m)^\s*\*.*(?<!\\)@deprecated", Modules[module]);
    }

    /// <summary>A package is named by its file, whose name may hold a line break where the file system lets it, and the header names it.</summary>
    [Fact]
    public void A_package_s_name_can_t_end_the_line_of_the_header_that_names_it()
    {
        var document = Document(Int) with { Source = new IrSource("tsql") { Builds = ["a\nb\u2028c.dacpac"] } };

        foreach (var module in Emitted(document))
            Assert.Contains("\n// Its types assume that a b c.dacpac was built from a project", module, StringComparison.Ordinal);
    }

    /// <summary>So does the baseline's, which has a line of its own in the header.</summary>
    [Fact]
    public void A_baseline_s_package_name_can_t_end_the_line_of_the_header_that_names_it()
    {
        var document = Document(Int) with { Source = new IrSource("tsql") { Baseline = new IrSource("tsql") { Package = new IrPackage("a\nb\u2028c.dacpac", new string('d', 64)) } } };

        foreach (var module in Emitted(document))
            Assert.Contains("\n// Combined with a baseline (a b c.dacpac): results accept", module, StringComparison.Ordinal);
    }

    /// <summary>
    /// A procedure's, a query file's, a type's or a column's name may hold an <c>@</c> after a space, or start with one, as a JSON key
    /// <c>@type</c> does. TypeScript reads a tag there, and an editor strikes out what <c>@deprecated</c> is on, so a name's is written
    /// as a description's is. In the <c>haruspex explain</c> command the name must stay the one a shell gives, so it is quoted apart.
    /// </summary>
    [Fact]
    public void A_name_in_a_comment_writes_no_tag()
    {
        var row = new IrObjectType([new IrField("@type", Int, IrPresence.OmittedWhenNull, [NoRows]), new IrField("note @deprecated use text", Int, IrPresence.OmittedWhenNull, [NoRows])])
        {
            Identity = new IrTypeIdentity(IrTypeOwner.Procedure, "crew.purge @deprecated rows", "results[0][]"),
        };
        var purge = new IrObject("crew.purge @deprecated rows", "Purge", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@id", Int, false, new IrPassedIn())], [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PurgeRow")), [])]);
        var query = new IrObject("sql/old @deprecated.sql", "Old", IrObjectKind.Query, "sql/old @deprecated.sql:1:1", [], [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PurgeRow")), [])]) { Text = "SELECT 1;" };

        var modules = Emitted(new IrDocument(new IrSource("tsql"), [purge, query], new Dictionary<string, IrObjectType> { ["PurgeRow"] = row }, []));

        foreach (var module in modules)
        {
            Assert.DoesNotMatch(@"(?m)^\s*(?:/\*)?\*.*\s@", module);
            Assert.Matches(@"crew\.purge \\@deprecated rows\b", module);
        }

        foreach (var module in modules.SkipLast(1))
        {
            Assert.Contains("   * Why: haruspex explain 'crew.purge '\"@\"'deprecated rows' '[\"@type\"]'\n", module, StringComparison.Ordinal);
            Assert.Contains("   * Why: haruspex explain 'crew.purge '\"@\"'deprecated rows' '[\"note '\"@\"'deprecated use text\"]'\n", module, StringComparison.Ordinal);
        }
    }

    /// <summary>Every emitter's module of one document, that of the functions last.</summary>
    private static string[] Emitted(IrDocument document) =>
    [
        ZodEmitter.Emit(document).Expected(),
        ValibotEmitter.Emit(document).Expected(),
        TypesEmitter.Emit(document).Expected(),
        MssqlEmitter.Emit(document, new MssqlOptions { SchemaModule = "./s.js", IsReserved = TypeScriptNames.IsReserved }).Expected(),
    ];
}

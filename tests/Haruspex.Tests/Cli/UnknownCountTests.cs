using System.Text.Json;
using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// What the count of unknowns counts: each place in the generated output whose claim rests on an unknown, through its type or
/// only through its nullability, and nothing the output doesn't show (decision 0223). For each kind, the IR lists the unknowns,
/// the text summary and the JSON report count the same ones, and the JSON report's reasons add up to its count.
/// </summary>
public class UnknownCountTests
{
    private const string Tables = """
        CREATE SCHEMA kit;
        GO
        CREATE TABLE kit.part (id int NOT NULL, label nvarchar(40) NULL, spec nvarchar(max) NULL);
        GO

        """;

    /// <summary>One kind of unknown: the procedure's body, or a query file's text, and the unknowns the IR must list for it.</summary>
    private sealed record Kind(string Name, string? Procedure, string? Query, EquatableArray<(string Path, IrUnknownReason Reason)> Unknowns);

    private static readonly Kind[] All =
    [
        // A place whose type is unknown: counted before decision 0223 too.
        new Kind("a result column", "SELECT p.nope FROM kit.part AS p;", null, [("results[0][].nope", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a column of JSON a column holds", "SELECT (SELECT p.nope FROM kit.part AS p FOR JSON PATH) AS j;", null, [("results[0][].j<json>[].nope", IrUnknownReason.UnresolvedColumn)]),
        new Kind("JSON whose shape isn't built here", "SELECT JSON_QUERY(p.spec) AS j FROM kit.part AS p;", null, [("results[0][].j", IrUnknownReason.JsonShapeUnknown)]),
        new Kind("whole result sets", "EXEC ('SELECT 1');", null, [("results", IrUnknownReason.DynamicSql)]),
        new Kind("a query file's parameter, selected", null, "SELECT @x AS x;", [("parameters.@x", IrUnknownReason.UndecidedParameter), ("results[0][].x", IrUnknownReason.UndecidedParameter)]),
        new Kind("a column read twice", "SELECT p.nope AS a, p.nope AS b FROM kit.part AS p;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn), ("results[0][].b", IrUnknownReason.UnresolvedColumn)]),

        // A place whose type is known and whose nullability rests on an unknown: a variable of a declared type assigned one.
        new Kind("a variable assigned by SELECT", "DECLARE @a int; SELECT @a = MAX(p.nope) FROM kit.part AS p; SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a variable assigned by SET", "DECLARE @a int; SET @a = (SELECT MAX(p.nope) FROM kit.part AS p); SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a variable given a value where it is declared", "DECLARE @a int = (SELECT MAX(p.nope) FROM kit.part AS p); SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn)]),
        // A compound assignment is typed as its operation (decisions 0224 and 0227), so the unknown is its operand's, a column's
        // as a variable's.
        new Kind("a compound assignment", "DECLARE @a int = 0; SELECT @a += p.nope FROM kit.part AS p; SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a variable set from a column's compound assignment", "DECLARE @a int = 0; UPDATE kit.part SET @a = id += nope; SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a variable assigned from one assigned an unknown", "DECLARE @a int, @b int; SELECT @a = MAX(p.nope) FROM kit.part AS p; SET @b = @a + 1; SELECT @b AS b;", null, [("results[0][].b", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a variable assigned from a table not in the project", "DECLARE @a int; SELECT @a = MAX(g.id) FROM kit.gone AS g; SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnresolvedTable)]),
        new Kind("JSON of unknown shape kept as text", "DECLARE @t nvarchar(max); SELECT @t = JSON_QUERY(p.spec) FROM kit.part AS p; SELECT @t AS t;", null, [("results[0][].t", IrUnknownReason.JsonShapeUnknown)]),
        new Kind("a variable selected twice", "DECLARE @a int; SELECT @a = MAX(p.nope) FROM kit.part AS p; SELECT @a AS a, @a AS b;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn), ("results[0][].b", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a variable assigned in a loop", "DECLARE @a int, @i int = 0; WHILE @i < 3 BEGIN SELECT @a = MAX(p.nope) FROM kit.part AS p; SET @i += 1; END; SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a variable fetched twice from a cursor not known here", "DECLARE @a int; FETCH NEXT FROM elsewhere INTO @a; FETCH NEXT FROM elsewhere INTO @a; SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnsupportedStatement)]),
        new Kind("a variable assigned from another in the same statement", "DECLARE @a int, @b int; SELECT @a = p.nope, @b = @a FROM kit.part AS p WHERE p.id = 1; SELECT @a AS a, @b AS b;", null, [("results[0][].a", IrUnknownReason.UnresolvedColumn), ("results[0][].b", IrUnknownReason.UnresolvedColumn)]),
        new Kind("a value of a type not modelled, assigned to text", "DECLARE @v sql_variant = 1; DECLARE @a nvarchar(100); SET @a = CAST(@v AS nvarchar(100)); SELECT @a AS a;", null, [("results[0][].a", IrUnknownReason.UnsupportedSqlType)]),
        new Kind("a query file's variable", null, "DECLARE @a int; SELECT @a = MAX(p.nope) FROM kit.part AS p; SELECT @a AS a;", [("results[0][].a", IrUnknownReason.UnresolvedColumn)]),

        // An unknown that changes no claim in the output: not counted.
        new Kind("a column in WHERE", "SELECT p.id FROM kit.part AS p WHERE p.nope = 1;", null, []),
        new Kind("a column counted", "SELECT COUNT(p.nope) AS n FROM kit.part AS p;", null, []),
        new Kind("a variable never read", "DECLARE @a int; SELECT @a = MAX(p.nope) FROM kit.part AS p; SELECT p.id FROM kit.part AS p;", null, []),
        new Kind("a variable read through ISNULL", "DECLARE @a int; SET @a = (SELECT MAX(p.nope) FROM kit.part AS p); SELECT ISNULL(@a, 0) AS a;", null, []),
    ];

    public static TheoryData<string> Kinds { get; } = [.. All.Select(k => k.Name)];

    private static Kind Named(string name) => All.Single(k => k.Name == name);

    private static TempDirectory Project(Kind kind)
    {
        var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        if (kind.Procedure is { } body)
            folder.File("db/procedure.sql", $"CREATE PROCEDURE kit.probe AS\nBEGIN\n{body}\nEND;\n");
        var queries = "";
        if (kind.Query is { } text)
        {
            folder.File("queries/probe.sql", text + "\n");
            queries = """, "queries": ["queries/*.sql"]""";
        }

        var schemas = kind.Procedure is null ? "" : """, "schemas": { "kit": { "include": ["*"] } }""";
        folder.File("haruspex.json", $$"""{ "source": "db", "out": "out"{{schemas}}{{queries}} }""");
        return folder;
    }

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path);
        return (exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path));
    }

    private static string Counted(int count) => count switch { 0 => "no unknowns", 1 => "1 unknown", _ => $"{count} unknowns" };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_IR_lists_each_place_an_unknown_reaches_once(string name)
    {
        var kind = Named(name);
        using var folder = Project(kind);

        var (exitCode, _, error) = Run(folder, "generate");

        Assert.True(exitCode == 0, error);
        var document = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName)));
        Assert.Equal(
            kind.Unknowns.Select(u => (u.Path, u.Reason)).Order(),
            document.Unknowns.Select(u => (u.Path, u.Reason)).Order());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_text_summary_and_the_json_report_count_the_unknowns_the_IR_lists(string name)
    {
        var kind = Named(name);
        using var folder = Project(kind);

        var (_, text, _) = Run(folder, "generate");
        var (_, json, _) = Run(folder, "check", "--format", "json");

        var expected = kind.Unknowns.Count;
        Assert.Contains($", {Counted(expected)}.", text.Split('\n')[0], StringComparison.Ordinal);
        var unknowns = JsonDocument.Parse(json).RootElement.GetProperty("modules")[0].GetProperty("unknowns");
        Assert.Equal(expected, unknowns.GetProperty("count").GetInt32());
        Assert.Equal(expected, unknowns.GetProperty("byReason").EnumerateArray().Sum(r => r.GetProperty("count").GetInt32()));
        foreach (var group in kind.Unknowns.GroupBy(u => u.Reason))
        {
            var reason = unknowns.GetProperty("byReason").EnumerateArray().Single(r => r.GetProperty("reason").GetString() == IrWireNames.Of(group.Key));
            Assert.Equal(group.Count(), reason.GetProperty("count").GetInt32());
        }
    }

    [Fact]
    public void An_unknown_that_reaches_a_place_only_through_its_nullability_keeps_its_reason_detail_and_place()
    {
        using var folder = Project(new Kind("assigned", "DECLARE @a int;\nSELECT @a = MAX(p.nope) FROM kit.part AS p;\nSELECT @a AS a;", null, []));

        var (_, _, error) = Run(folder, "generate", "--verbose");

        var document = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName)));
        var unknown = Assert.Single(document.Unknowns);
        Assert.Equal(new IrUnknown("kit.probe", "results[0][].a", IrUnknownReason.UnresolvedColumn, "Its type is known, and it may be null because of an unknown here: The table kit.part has no column nope.", "procedure.sql:4:17"), unknown);
        Assert.Contains("db/procedure.sql:4:17: note HAR2009: kit.probe results[0][].a: Its type is known, and it may be null because of an unknown here: The table kit.part has no column nope.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_that_fails_on_unknowns_fails_on_one_that_reaches_a_place_only_through_its_nullability()
    {
        using var folder = Project(new Kind("assigned", "DECLARE @a int; SELECT @a = MAX(p.nope) FROM kit.part AS p; SELECT @a AS a;", null, []));
        Assert.Equal(0, Run(folder, "generate").ExitCode);
        folder.File("haruspex.json", """{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["*"] } }, "check": { "unknowns": "fail" } }""");

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("haruspex.json: error HAR6017: 1 unknown in the module", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Declaring_the_place_never_null_resolves_an_unknown_that_reaches_it_only_through_its_nullability()
    {
        using var folder = Project(new Kind("assigned", "DECLARE @a int; SELECT @a = MAX(p.nope) FROM kit.part AS p; SELECT @a AS a;", null, []));
        folder.File("haruspex.json", """{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["*"] } }, "procedures": { "kit.probe": { "paths": { "[].a": { "nullable": false, "why": "every part has a count" } } } } }""");

        var (exitCode, text, error) = Run(folder, "generate");

        Assert.True(exitCode == 0, error);
        Assert.Contains(", no unknowns.", text.Split('\n')[0], StringComparison.Ordinal);
        var document = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName)));
        Assert.Empty(document.Unknowns);
    }

    [Fact]
    public void Declaring_a_place_of_unknown_type_never_null_leaves_its_unknown()
    {
        using var folder = Project(new Kind("column", "SELECT p.nope AS a FROM kit.part AS p;", null, []));
        folder.File("haruspex.json", """{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["*"] } }, "procedures": { "kit.probe": { "paths": { "[].a": { "nullable": false, "why": "every part has one" } } } } }""");

        var (exitCode, _, error) = Run(folder, "generate");

        Assert.True(exitCode == 0, error);
        var document = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName)));
        Assert.Equal(("results[0][].a", IrUnknownReason.UnresolvedColumn), document.Unknowns.Select(u => (u.Path, u.Reason)).Single());
    }

    [Fact]
    public void In_every_fixture_a_field_of_known_type_that_names_an_unknown_has_the_unknown_listed()
    {
        // A field whose reasons to be null name an unknown, and whose type is known, rests on that unknown (decision 0223), so
        // the document lists it at the field, from the same place. A route that drops the unknown's reason shows here first.
        var files = Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "tests", "fixtures"), "*.ir.verified.json", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        var missing = new List<string>();
        foreach (var file in files)
        {
            var document = IrJsonReader.Read(File.ReadAllText(file));
            foreach (var type in document.Types.Values)
            {
                if (type.Identity is not { Owner: IrTypeOwner.Procedure or IrTypeOwner.Query } identity)
                    continue;
                foreach (var field in type.Fields.Where(f => f.Name is not null && f.Type is not IrUnknownType))
                {
                    var path = identity.Path + IrPath.Key(field.Name!);
                    foreach (var reason in field.NullableBecause.Where(r => r.Rule == IrNullRule.Unknown))
                    {
                        if (!document.Unknowns.Any(u => u.Object == identity.Object && u.Path == path && u.At == reason.At))
                            missing.Add($"{Path.GetFileName(file)}: {identity.Object} {path} names the unknown at {reason.At}");
                    }
                }
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void One_place_that_rests_on_several_unknowns_is_one_unknown_naming_the_others()
    {
        using var folder = Project(Named("a variable fetched twice from a cursor not known here"));

        Run(folder, "generate");

        var unknown = Assert.Single(IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName))).Unknowns);
        Assert.Equal("procedure.sql:3:17", unknown.At);
        Assert.EndsWith(" It rests on the unknown at procedure.sql:3:52 too.", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Whether_the_type_at_an_unknowns_place_is_known_is_told_from_the_document()
    {
        bool[] Known(string name)
        {
            using var folder = Project(Named(name));
            Run(folder, "generate");
            var document = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName)));
            return [.. document.Unknowns.Select(u => IrUnknownPlaces.TypeIsKnown(document, u))];
        }

        Assert.Equal([true], Known("a variable assigned by SELECT"));
        Assert.Equal([true], Known("a value of a type not modelled, assigned to text"));
        Assert.Equal([false], Known("a result column"));
        Assert.Equal([false], Known("a column of JSON a column holds"));
        Assert.Equal([false], Known("whole result sets"));
        Assert.Equal([false, false], Known("a query file's parameter, selected"));
    }

    [Fact]
    public void Explain_says_what_a_place_of_known_type_may_be_null_for()
    {
        using var folder = Project(Named("a variable assigned by SELECT"));
        Run(folder, "generate");

        var (exitCode, output, error) = Run(folder, "explain", "kit.probe", "a");

        Assert.True(exitCode == 0, error);
        Assert.Contains("\n  may be null for an unknown (unresolved-column): ", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("Its type is known, and it may be null because of an unknown here: The table kit.part has no column nope.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_a_call_not_followed_leaves_null_only_is_told_to_be_declared_never_null_not_typed()
    {
        using var folder = Project(new Kind("after a call", "DECLARE @s nvarchar(40);\nCREATE TABLE #t (label nvarchar(40) NOT NULL);\nINSERT INTO #t (label) EXEC (N'SELECT label FROM kit.part;');\nSELECT @s = t.label FROM #t AS t;\nSELECT @s AS label;", null, []));

        var (exitCode, output, error) = Run(folder, "generate");

        Assert.True(exitCode == 0, error);
        Assert.Contains(", 1 unknown.", output.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains("warning HAR4205: kit.probe: results[0][].label: Its type is known, and it may be null because of an unknown here: #t may be changed by the call at procedure.sql:5:1", error, StringComparison.Ordinal);
        Assert.Contains("override its path under \"paths\" with \"nullable\": false and why.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("\"import\"", error, StringComparison.Ordinal);
    }
}

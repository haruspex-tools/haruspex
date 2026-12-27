using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A view, function, procedure or trigger of the project that SQL Server refuses to create gets a warning of its own (HAR2109),
/// whether or not anything reads it, with the error the server gives and a remedy that creates it (observed:
/// <c>RefusedObjectObservationTests</c>). A module the server creates gets none, and neither does one a collation only may refuse.
/// </summary>
public partial class RefusedObjectTests
{
    private const string Tables = """
        CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, label nvarchar(10) NULL, qty int NOT NULL DEFAULT 0);
        GO
        CREATE TABLE dbo.audit (id int NOT NULL);
        GO
        """;

    private const string CteTwice = "WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item) SELECT * FROM a";
    private const string CteWhy = "its WITH names the CTE a twice, which SQL Server refuses (error 239)";

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS " + CteTwice + ";", "dbo.v: " + CteWhy + ", so the view cannot be created; rename one of the two.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id FROM dbo.item;", "dbo.v: two of its columns are named id, which SQL Server refuses (error 4506), so the view cannot be created; give one of the two another name with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, ID FROM dbo.item;", "dbo.v: two of its columns are named ID, which SQL Server refuses (error 4506), so the view cannot be created; give one of the two another name with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id AS x, qty AS x FROM dbo.item;", "dbo.v: two of its columns are named x, which SQL Server refuses (error 4506), so the view cannot be created; give one of the two another name with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT * FROM dbo.item AS a JOIN dbo.item AS b ON a.id = b.id;", "dbo.v: two of its columns are named id, which SQL Server refuses (error 4506), so the view cannot be created; give one of the two another name with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id FROM dbo.item UNION ALL SELECT 1, 2;", "dbo.v: two of its columns are named id, which SQL Server refuses (error 4506), so the view cannot be created; give one of the two another name with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v (x, x) AS SELECT id, qty FROM dbo.item;", "dbo.v: its column list names x twice, which SQL Server refuses (error 8156), so the view cannot be created; name each column once.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, qty + 1 FROM dbo.item;", "dbo.v: its column 2 has no name, which SQL Server refuses (error 4511), so the view cannot be created; name it with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v (a) AS SELECT id, qty FROM dbo.item;", "dbo.v: its query has 2 columns and its column list names 1, which SQL Server refuses (error 8158), so the view cannot be created; name each of the query's 2 columns in the list.")]
    [InlineData("CREATE VIEW dbo.v (a, b, c) AS SELECT id, qty FROM dbo.item;", "dbo.v: its query has 2 columns and its column list names 3, which SQL Server refuses (error 8159), so the view cannot be created; name each of the query's 2 columns in the list.")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN " + CteTwice + ";", "dbo.f: " + CteWhy + ", so the function cannot be created; rename one of the two.")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, id FROM dbo.item;", "dbo.f: two of its columns are named id, which SQL Server refuses (error 4506), so the function cannot be created; give one of the two another name with AS.")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT 1 AS a, 2 AS A;", "dbo.f: two of its columns are named A, which SQL Server refuses (error 4506), so the function cannot be created; give one of the two another name with AS.")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT * FROM dbo.item AS a JOIN dbo.item AS b ON a.id = b.id;", "dbo.f: two of its columns are named id, which SQL Server refuses (error 4506), so the function cannot be created; give one of the two another name with AS.")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, qty + 1 FROM dbo.item;", "dbo.f: its column 2 has no name, which SQL Server refuses (error 4514), so the function cannot be created; name it with AS.")]
    [InlineData("CREATE VIEW dbo.v (a, b) AS SELECT id FROM dbo.item;", "dbo.v: its query has 1 column and its column list names 2, which SQL Server refuses (error 8159), so the view cannot be created; name the query's column in the list.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id AS x, qty AS [x ] FROM dbo.item;", "dbo.v: two of its columns are named x, which SQL Server refuses (error 4506), so the view cannot be created; give one of the two another name with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v ([ x], [ x  ]) AS SELECT id, qty FROM dbo.item;", "dbo.v: its column list names [ x] twice, which SQL Server refuses (error 8156), so the view cannot be created; name each column once.")]
    public void A_view_or_inline_function_sql_server_refuses_to_create_is_warned_of_with_its_error_and_remedy(string definition, string message)
    {
        // Each refusal observed at compatibility 160 and 170: RefusedObjectObservationTests.Each_view_or_inline_function_is_refused_with_its_error.
        var outcome = Inferred("Latin1_General_100_CI_AS", definition);

        var warning = Assert.Single(Refusals(outcome));
        Assert.Equal(message, warning.Message);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Code.Severity);
        Assert.Equal(("defined.sql", 1, 1), Where(warning));
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v, v FROM a;", "(error 239)")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id, qty + 1 FROM dbo.item;", "(error 4506)")]
    [InlineData("CREATE VIEW dbo.v AS SELECT qty + 1, id, id FROM dbo.item;", "(error 4506)")]
    [InlineData("CREATE VIEW dbo.v (x, x, y) AS SELECT id, qty FROM dbo.item;", "(error 8159)")]
    [InlineData("CREATE VIEW dbo.v (x) AS SELECT id, qty + 1 FROM dbo.item;", "(error 8158)")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v, v FROM a;", "(error 239)")]
    public void Where_several_refusals_apply_the_warning_names_the_one_sql_server_reports(string definition, string error) =>
        // The server's order (observed: RefusedObjectObservationTests.Where_several_refusals_apply_the_server_reports_one_first): 239 first;
        // a column list's length before a name twice in it; two columns of one name before a column with none, wherever it stands.
        Assert.Contains(error, Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", definition))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v AS WITH a AS (SELECT id FROM dbo.item), b AS (SELECT qty FROM dbo.item) SELECT * FROM b;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v AS SELECT id, id AS id2 FROM dbo.item;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v (x, y) AS SELECT id, id FROM dbo.item;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v AS SELECT id, qty + 1 AS q1 FROM dbo.item;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v (i, q) AS SELECT id, qty + 1 FROM dbo.item;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v (a, b) AS SELECT id, qty FROM dbo.item;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v AS SELECT id, qty FROM dbo.item UNION ALL SELECT 1, 2;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, id AS id2 FROM dbo.item;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, qty + 1 AS q1 FROM dbo.item;")]
    [InlineData("Latin1_General_100_CS_AS", "CREATE VIEW dbo.v AS SELECT id AS x, qty AS X FROM dbo.item;")]
    [InlineData("Latin1_General_100_CS_AS", "CREATE VIEW dbo.v AS WITH a AS (SELECT id FROM dbo.item), A AS (SELECT qty FROM dbo.item) SELECT * FROM a;")]
    [InlineData("Latin1_General_100_BIN2", "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT 1 AS a, 2 AS A;")]
    public void A_view_or_inline_function_sql_server_creates_is_not_warned_of(string collation, string definition) =>
        // Each one created: RefusedObjectObservationTests.Each_remedy_is_created.
        Assert.Empty(Refusals(Inferred(collation, definition)));

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS WITH a AS (SELECT id FROM dbo.item), A AS (SELECT qty FROM dbo.item) SELECT * FROM a;")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id AS x, qty AS X FROM dbo.item;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN WITH a AS (SELECT 1 AS v), A AS (SELECT 2 AS v) INSERT @t SELECT v FROM a; RETURN; END;")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT 1 AS v), A AS (SELECT 2 AS v) SELECT v FROM a;")]
    public void A_module_a_collation_only_may_refuse_is_not_warned_of(string definition) =>
        // Under a collation neither the project nor the config file names, a and A may be one name or two, so the server may create it.
        Assert.Empty(Refusals(Inferred(null, definition)));

    [Fact]
    public void A_view_whose_names_are_not_known_is_not_warned_of() =>
        // Its star reads a table the project lacks: its columns aren't known, so nothing is said of them.
        Assert.Empty(Refusals(Inferred("Latin1_General_100_CI_AS", "CREATE VIEW dbo.v AS SELECT *, * FROM dbo.nowhere;")));

    [Theory]
    // SQL Server resolves a view's or inline function's names first: a table, function or column it lacks is the error (208, 4121, 207).
    [InlineData("CREATE VIEW dbo.v AS WITH a AS (SELECT id FROM dbo.nowhere), a AS (SELECT 2 AS id) SELECT id FROM a;")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id FROM dbo.nowhere;")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id, absent FROM dbo.item;")]
    [InlineData("CREATE VIEW dbo.v AS WITH a AS (SELECT dbo.vanished() AS v), a AS (SELECT 2 AS v) SELECT v FROM a;")]
    [InlineData("CREATE VIEW dbo.v AS SELECT i.id, i.id, i.absent FROM dbo.item AS i;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN WITH a AS (SELECT id FROM dbo.nowhere), a AS (SELECT 2 AS id) SELECT id FROM a;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, id FROM dbo.item AS i CROSS JOIN dbo.nowhere AS n;")]
    // A procedure, trigger, or multi-statement or scalar function is created over what it lacks (deferred name resolution).
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT id FROM dbo.nowhere), a AS (SELECT 2 AS id) SELECT id FROM a;")]
    [InlineData("CREATE PROCEDURE dbo.q AS CREATE TABLE #t (v int); WITH a AS (SELECT v FROM #t), a AS (SELECT 2 AS v) SELECT v FROM a;")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT dbo.vanished() AS v), a AS (SELECT 2 AS v) SELECT v FROM a;")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT id FROM elsewhere.dbo.item), a AS (SELECT 2 AS id) SELECT id FROM a;")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT absent FROM dbo.item), a AS (SELECT 2 AS v) SELECT v FROM a;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN WITH a AS (SELECT id FROM dbo.nowhere), a AS (SELECT 2 AS id) INSERT @t SELECT id FROM a; RETURN; END;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @x int; WITH a AS (SELECT id FROM dbo.nowhere), a AS (SELECT 2 AS id) SELECT @x = id FROM a; RETURN @x; END;")]
    [InlineData("CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS BEGIN WITH a AS (SELECT id FROM dbo.nowhere), a AS (SELECT 2 AS id) SELECT id FROM a; END;")]
    // The server refuses these with 239 all the same (observed), but a name missing anywhere leaves the warning out: never one untrue.
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a CROSS JOIN dbo.nowhere AS n;")]
    [InlineData("CREATE PROCEDURE dbo.q AS SELECT id FROM dbo.nowhere; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a;")]
    public void A_module_that_names_what_the_project_lacks_is_not_warned_of(string definition) =>
        Assert.Empty(Refusals(Inferred("Latin1_General_100_CI_AS", definition)));

    [Theory]
    [InlineData("CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS BEGIN WITH a AS (SELECT id FROM inserted), a AS (SELECT 2 AS id) SELECT id FROM a; END;", "dbo.t", "trigger")]
    [InlineData("CREATE TRIGGER dbo.t ON dbo.audit AFTER DELETE AS BEGIN WITH a AS (SELECT d.id FROM deleted AS d), a AS (SELECT 2 AS id) SELECT id FROM a; END;", "dbo.t", "trigger")]
    [InlineData("CREATE PROCEDURE dbo.q AS DECLARE @t TABLE (v int); WITH a AS (SELECT v FROM @t), a AS (SELECT 2 AS v) SELECT v FROM a;", "dbo.q", "procedure")]
    [InlineData("CREATE PROCEDURE dbo.q AS EXEC dbo.vanished; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a;", "dbo.q", "procedure")]
    [InlineData("CREATE VIEW dbo.w AS SELECT id, label FROM dbo.item;\nGO\nCREATE PROCEDURE dbo.q AS WITH a AS (SELECT w.label FROM dbo.w AS w), a AS (SELECT i.qty AS label FROM item AS i) SELECT label FROM a;", "dbo.q", "procedure")]
    [InlineData("CREATE FUNCTION dbo.g() RETURNS TABLE AS RETURN SELECT id FROM dbo.item;\nGO\nCREATE FUNCTION dbo.h(@x int) RETURNS int AS BEGIN RETURN @x; END;\nGO\nCREATE PROCEDURE dbo.q AS WITH a AS (SELECT dbo.h(g.id) AS v FROM dbo.g() AS g), a AS (SELECT 2 AS v) SELECT v FROM a;", "dbo.q", "procedure")]
    [InlineData("CREATE VIEW dbo.v AS SELECT i.id, j.id FROM dbo.item AS i JOIN dbo.item AS j ON i.qty = j.qty;", "dbo.v", "view")]
    public void A_module_that_names_only_what_the_project_creates_is_warned_of(string definitions, string name, string kind)
    {
        var warning = Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", definitions)));
        Assert.Matches($@"^{System.Text.RegularExpressions.Regex.Escape(name)}: .*\(error (239|4506)\), so the {kind} cannot be created; ", warning.Message);
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id FROM dbo.nowhere;", "dbo.v")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id, absent FROM dbo.item;", "dbo.v")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, id FROM dbo.item AS i CROSS JOIN dbo.nowhere AS n;", "dbo.f()")]
    public void What_reads_a_view_or_function_over_what_the_project_lacks_is_not_told_it_is_refused_for_its_columns(string definition, string source)
    {
        var doc = Inferred("Latin1_General_100_CI_AS", definition, $"SELECT * FROM {source};").Expected();
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p1");
        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.Contains("cannot be created", StringComparison.Ordinal));
    }

    [Fact]
    public void A_view_over_a_refused_view_is_not_warned_of_itself()
    {
        // The server refuses it with 208 only because the inner view doesn't exist; fixing the inner one, which is warned of, creates both.
        var warning = Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", "CREATE VIEW dbo.inner_v AS SELECT id, id FROM dbo.item;\nGO\nCREATE VIEW dbo.outer_v AS SELECT * FROM dbo.inner_v;")));
        Assert.StartsWith("dbo.inner_v:", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) INSERT @t SELECT v FROM a; RETURN; END;", "dbo.f", "function")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN INSERT @t VALUES (1); RETURN; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) INSERT @t SELECT v FROM a; RETURN; END;", "dbo.f", "function")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @x int; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT @x = v FROM a; RETURN @x; END;", "dbo.f", "function")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a;", "dbo.q", "procedure")]
    [InlineData("CREATE PROCEDURE dbo.q AS SELECT 1 AS one; RETURN; WITH a AS (SELECT 1 AS v), [a ] AS (SELECT 2 AS v) SELECT v FROM a;", "dbo.q", "procedure")]
    [InlineData("CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS BEGIN WITH a AS (SELECT 1 AS v), A AS (SELECT 2 AS v) SELECT v FROM a; END;", "dbo.t", "trigger")]
    public void A_function_procedure_or_trigger_whose_body_names_a_cte_twice_is_warned_of(string definition, string name, string kind)
    {
        // Observed refused (239) wherever the WITH stands: RefusedObjectObservationTests.Each_body_that_names_a_cte_twice_is_refused.
        var warning = Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", definition)));

        Assert.Matches($@"^{System.Text.RegularExpressions.Regex.Escape(name)}: its WITH names the CTE (a|A) twice, which SQL Server refuses \(error 239\), so the {kind} cannot be created; rename one of the two\.$", warning.Message);
        Assert.Equal(("defined.sql", 1, 1), Where(warning));
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "CREATE PROCEDURE dbo.q AS WITH a AS (SELECT 1 AS v), A AS (SELECT 2 AS v) SELECT v FROM a;")]
    [InlineData("Latin1_General_100_CS_AS", "CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS BEGIN WITH a AS (SELECT 1 AS v), A AS (SELECT 2 AS v) SELECT v FROM a; END;")]
    [InlineData("Latin1_General_100_CI_AS", "CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS BEGIN WITH a AS (SELECT 1 AS v), b AS (SELECT 2 AS v) SELECT v FROM b; END;")]
    public void A_procedure_or_trigger_sql_server_creates_is_not_warned_of(string collation, string definition) => Assert.Empty(Refusals(Inferred(collation, definition)));

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id FROM dbo.item;", "dbo.v", "dbo.v: two of its columns are named id, which SQL Server refuses (error 4506), so the view cannot be created; give one of the two another name with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v (x, x) AS SELECT id, qty FROM dbo.item;", "dbo.v", "dbo.v: its column list names x twice, which SQL Server refuses (error 8156), so the view cannot be created; name each column once.")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, qty + 1 FROM dbo.item;", "dbo.v", "dbo.v: its column 2 has no name, which SQL Server refuses (error 4511), so the view cannot be created; name it with AS, or list the view's columns.")]
    [InlineData("CREATE VIEW dbo.v (a) AS SELECT id, qty FROM dbo.item;", "dbo.v", "dbo.v: its query has 2 columns and its column list names 1, which SQL Server refuses (error 8158), so the view cannot be created; name each of the query's 2 columns in the list.")]
    [InlineData("CREATE VIEW dbo.v (a, b, c) AS SELECT id, qty FROM dbo.item;", "dbo.v", "dbo.v: its query has 2 columns and its column list names 3, which SQL Server refuses (error 8159), so the view cannot be created; name each of the query's 2 columns in the list.")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, id FROM dbo.item;", "dbo.f()", "dbo.f: two of its columns are named id, which SQL Server refuses (error 4506), so the function cannot be created; give one of the two another name with AS.")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, qty + 1 FROM dbo.item;", "dbo.f()", "dbo.f: its column 2 has no name, which SQL Server refuses (error 4514), so the function cannot be created; name it with AS.")]
    public void What_reads_a_refused_view_or_inline_function_is_unknown_with_its_error_and_remedy(string definition, string source, string why)
    {
        // The reason a reader gets is the warning's: it names the error and what creates the object.
        var doc = Inferred("Latin1_General_100_CI_AS", definition, $"SELECT * FROM {source};").Expected();

        Assert.IsType<IrUnknownType>(Assert.Single(Results(doc, "dbo.p1")).Type);
        Assert.Equal(why, Assert.Single(doc.Unknowns, u => u.Object == "dbo.p1").Detail);
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    public void A_view_is_warned_of_exactly_where_its_columns_are_not_listed(string collation)
    {
        // The warning and the binder's listing (BoundQuery.Listed) must agree: a view whose columns aren't listed is refused, and one
        // whose columns are is created, wherever every column it names is the table's. Every column list of up to three names over every query of one or two columns from a small set.
        string[][] lists = [[], ["x"], ["x", "y"], ["x", "x"], ["x", "X"], ["x", "y", "z"]];
        string[] columns = ["id", "ID", "qty + 1", "label", "id AS x"];
        var queries = columns.Select(c => new[] { c }).Concat(columns.SelectMany(a => columns.Select(b => new[] { a, b }))).ToList();
        var views = lists.SelectMany(l => queries.Select(q => (List: l, Query: q))).ToList();
        var definitions = string.Join("\nGO\n", views.Select((v, i) =>
            $"CREATE VIEW dbo.v{i}{(v.List.Length > 0 ? $" ({string.Join(", ", v.List)})" : "")} AS SELECT {string.Join(", ", v.Query)} FROM dbo.item;"));
        var outcome = Inferred(collation, definitions, [.. views.Select((_, i) => $"SELECT * FROM dbo.v{i};")]);
        var doc = outcome.Expected();
        var warned = Refusals(outcome).Select(w => w.Message[..w.Message.IndexOf(':', StringComparison.Ordinal)]).ToHashSet();

        Assert.NotEmpty(warned);
        Assert.All(views.Select((v, i) => (v, i)), view =>
        {
            // Under a collation that heeds case, ID is a column dbo.item lacks: the server refuses the view for that (207), before
            // its columns' names, and it is not warned of.
            var resolves = !collation.Contains("_CS_", StringComparison.Ordinal) || !view.v.Query.Contains("ID");
            var unlisted = Assert.Single(Results(doc, $"dbo.p{view.i + 1}")).Type is IrUnknownType;
            Assert.True((unlisted && resolves) == warned.Contains($"dbo.v{view.i}"), $"dbo.v{view.i} ({string.Join(", ", view.v.List)}) AS SELECT {string.Join(", ", view.v.Query)}: unlisted {unlisted}, resolves {resolves}");
        });
    }

    [Fact]
    public void A_view_defined_twice_is_not_warned_of_as_refused()
    {
        // HAR1002 says so already; which definition stands is unknown.
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        dir.File("a.sql", "CREATE VIEW dbo.v AS SELECT id, id FROM dbo.item;");
        dir.File("b.sql", "CREATE VIEW dbo.v AS SELECT id FROM dbo.item;");
        dir.File("p0.sql", "CREATE PROCEDURE dbo.p0 AS SELECT 1 AS one;");
        var project = SqlProject.Load(dir.Path, "Latin1_General_100_CI_AS");
        var outcome = project.Infer(project.Select([ObjectPattern.Parse("dbo.p*")]).Procedures, HaruspexConfig.None("."));

        Assert.Empty(Refusals(outcome));
    }

    private static EquatableArray<IrResult> Results(IrDocument doc, string id) => Object(doc, id).Results!;

    private static List<Diagnostic> Refusals(Outcome<IrDocument> outcome) => [.. outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject)];

    private static (string File, int Line, int Column) Where(Diagnostic warning)
    {
        var at = Assert.IsType<SourceLocation>(warning.At);
        return (Path.GetFileName(at.File), at.Line, at.Column);
    }

    /// <summary>
    /// Inference over the standard tables, <paramref name="definitions"/> and a procedure <c>dbo.p1</c>, <c>dbo.p2</c> and so on for
    /// each of <paramref name="reads"/> (<c>dbo.p0</c> when there are none), under <paramref name="collation"/>.
    /// </summary>
    private static Outcome<IrDocument> Inferred(string? collation, string definitions, params string[] reads)
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        dir.File("defined.sql", definitions);
        dir.File("p0.sql", "CREATE PROCEDURE dbo.p0 AS SELECT 1 AS one;");
        for (var i = 0; i < reads.Length; i++)
            dir.File($"p{i + 1}.sql", $"CREATE PROCEDURE dbo.p{i + 1} AS {reads[i]}");
        var project = SqlProject.Load(dir.Path, collation);
        Assert.Empty(project.Diagnostics);
        return project.Infer(project.Select([ObjectPattern.Parse("dbo.p*")]).Procedures, HaruspexConfig.None("."));
    }
}

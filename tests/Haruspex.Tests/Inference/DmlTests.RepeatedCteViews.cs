using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A view, function or procedure whose definition holds a WITH that names a CTE twice, which SQL Server refuses to create (observed:
// A_view_or_inline_function_whose_with_names_a_cte_twice_is_refused_at_create, error 239). A view's or table function's columns
// aren't listed, as for a view whose columns aren't each named once (BoundQuery.Listed), so a star over it lists none, and what
// reads it, a scalar function's call included, is unknown with a reason that names it. A pair the collation may take for one name
// is unknown in words that don't say it is refused.
public partial class DmlTests
{
    private const string WithA = "WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item) SELECT * FROM a";
    private const string WithCaseA = "WITH a AS (SELECT id FROM dbo.item), A AS (SELECT qty FROM dbo.item) SELECT * FROM a";
    private const string WithSpacedA = "WITH a AS (SELECT id FROM dbo.item), [a ] AS (SELECT qty FROM dbo.item) SELECT * FROM a";
    private const string WithVw = "WITH v AS (SELECT id FROM dbo.item), w AS (SELECT qty FROM dbo.item) SELECT * FROM v";

    [Theory]
    [InlineData("view", WithA, "Latin1_General_100_CI_AS", "a")]
    [InlineData("view", WithCaseA, "Latin1_General_100_CI_AS", "A")]
    [InlineData("view", WithSpacedA, "Latin1_General_100_CI_AS", "a")]
    [InlineData("view", WithSpacedA, "Latin1_General_100_CS_AS", "a")]
    [InlineData("function", WithA, "Latin1_General_100_CI_AS", "a")]
    [InlineData("function", WithCaseA, "Latin1_General_100_CI_AS", "A")]
    [InlineData("function", WithSpacedA, "Latin1_General_100_CI_AS", "a")]
    [InlineData("function", WithSpacedA, "Latin1_General_100_CS_AS", "a")]
    public void What_reads_a_view_or_inline_function_whose_with_names_a_cte_twice_lists_none_of_its_columns(string kind, string with, string collation, string twice)
    {
        // Every column used to be listed from the later CTE, a column of the earlier one was "not in scope" (HAR2009), and a star over
        // it listed the later one's columns, of an object that never exists.
        var (name, source) = Refused(kind);
        var why = $"{name}: its WITH names the CTE {twice} twice, which SQL Server refuses (error 239), so the {kind} cannot be created; rename one of the two.";
        var doc = Reading(collation, Definition(kind, with), $"SELECT * FROM {source};", $"SELECT d.*, i.label FROM {source} AS d CROSS JOIN dbo.item AS i;", $"SELECT id FROM {source};", $"SELECT qty FROM {source};");

        Assert.Equal(why, UnlistedResult(doc, "dbo.p1"));
        Assert.Equal(why, UnlistedResult(doc, "dbo.p2"));
        Assert.Equal(why, UnknownField(doc, "dbo.p3", "id"));
        Assert.Equal(why, UnknownField(doc, "dbo.p4", "qty"));
        Assert.DoesNotContain(doc.Unknowns, u => u.Reason == IrUnknownReason.UnresolvedColumn);
    }

    [Theory]
    [InlineData("view")]
    [InlineData("function")]
    public void A_view_over_one_whose_with_names_a_cte_twice_lists_none_of_its_columns(string kind)
    {
        // SQL Server refuses the view over it too (208), so no column of either is listed.
        var (name, source) = Refused(kind);
        var doc = Reading("Latin1_General_100_CI_AS", Definition(kind, WithA) + "\nGO\nCREATE VIEW dbo.over_view AS SELECT * FROM " + source + ";", "SELECT * FROM dbo.over_view;", "SELECT id FROM dbo.over_view;");

        Assert.Contains($"{name}: its WITH names the CTE a twice", UnlistedResult(doc, "dbo.p1"), StringComparison.Ordinal);
        Assert.Contains($"{name}: its WITH names the CTE a twice", UnknownField(doc, "dbo.p2", "id"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("view", WithCaseA, null, "a and A", "a database collation that neither the project nor the config file names", true)]
    [InlineData("function", WithCaseA, null, "a and A", "a database collation that neither the project nor the config file names", true)]
    [InlineData("view", WithVw, "Finnish_Swedish_100_CI_AS", "v and w", "the collation Finnish_Swedish_100_CI_AS", false)]
    [InlineData("function", WithVw, "Finnish_Swedish_100_CI_AS", "v and w", "the collation Finnish_Swedish_100_CI_AS", false)]
    public void What_reads_a_view_or_inline_function_whose_ctes_may_be_one_name_is_unknown_without_saying_it_is_refused(string kind, string with, string? collation, string pair, string under, bool renamed)
    {
        // Whether the server creates it depends on whether the collation takes the two for one name, which isn't known. Names of ASCII
        // characters that differ in more than case are two under every collation haruspex models, so renaming settles it there; under
        // one it doesn't model, no name does, and no remedy is offered.
        var (name, source) = Refused(kind);
        var why = $"{name}: its WITH names the CTEs {pair}, which may be one name under {under}, which SQL Server refuses (error 239), or two, which is not modelled"
            + (renamed ? "; rename one so that the two are names of ASCII characters that differ in more than case and trailing spaces." : ".");
        var doc = Reading(collation, Definition(kind, with), $"SELECT * FROM {source};", $"SELECT id FROM {source};");

        Assert.Equal(why, UnlistedResult(doc, "dbo.p1"));
        Assert.Equal(why, UnknownField(doc, "dbo.p2", "id"));
    }

    [Theory]
    [InlineData("view", "Latin1_General_100_CS_AS")]
    [InlineData("view", "Latin1_General_100_BIN2")]
    [InlineData("function", "Latin1_General_100_CS_AS")]
    [InlineData("function", "Latin1_General_100_BIN2")]
    public void A_view_or_inline_function_whose_ctes_differ_only_in_case_is_listed_and_typed_where_the_collation_counts_case(string kind, string collation)
    {
        // The server creates it and reads the first CTE (observed: A_view_or_inline_function_whose_ctes_differ_only_in_case_is_created_where_the_collation_counts_case).
        var (_, source) = Refused(kind);
        var doc = Reading(collation, Definition(kind, WithCaseA), $"SELECT * FROM {source};");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p1");
        var id = Assert.Single(Fields(doc, Assert.Single(Results(doc, "dbo.p1")).Type));
        Assert.Equal("id", id.Name);
        Assert.Equal("int", Assert.IsType<IrScalar>(id.Type).Sql);
    }

    [Theory]
    [InlineData("multi", "a", "Latin1_General_100_CI_AS", false, "a")]
    [InlineData("multi", "A", "Latin1_General_100_CI_AS", false, "A")]
    [InlineData("multi", "[a ]", "Latin1_General_100_CS_AS", false, "a")]
    [InlineData("multi", "a", "Latin1_General_100_CI_AS", true, "a")]
    [InlineData("scalar", "a", "Latin1_General_100_CI_AS", false, "a")]
    [InlineData("scalar", "A", "Latin1_General_100_CI_AS", false, "A")]
    [InlineData("scalar", "[a ]", "Latin1_General_100_CS_AS", false, "a")]
    [InlineData("scalar", "a", "Latin1_General_100_CI_AS", true, "a")]
    public void What_reads_a_function_whose_body_names_a_cte_twice_is_unknown_with_why(string kind, string second, string collation, bool afterReturn, string twice)
    {
        // SQL Server refuses to create the function wherever the WITH stands, after a RETURN too (observed:
        // A_function_or_procedure_whose_body_names_a_cte_twice_is_refused_at_create), so its declared columns or return type describe nothing.
        var (name, read) = Body(kind, second, afterReturn);
        var why = $"{name}: its WITH names the CTE {twice} twice, which SQL Server refuses (error 239), so the function cannot be created; rename one of the two.";

        Assert.Equal(why, ReadBody(kind, collation, read));
    }

    [Theory]
    [InlineData("multi", "A", null, "a and A", "a database collation that neither the project nor the config file names", true)]
    [InlineData("multi", "A", "Turkish_100_CI_AS", "a and A", "the collation Turkish_100_CI_AS", false)]
    [InlineData("scalar", "A", null, "a and A", "a database collation that neither the project nor the config file names", true)]
    [InlineData("scalar", "A", "Turkish_100_CI_AS", "a and A", "the collation Turkish_100_CI_AS", false)]
    public void What_reads_a_function_whose_body_names_ctes_that_may_be_one_name_is_unknown_without_saying_it_is_refused(string kind, string second, string? collation, string pair, string under, bool renamed)
    {
        var (name, read) = Body(kind, second, afterReturn: false);
        var why = $"{name}: its WITH names the CTEs {pair}, which may be one name under {under}, which SQL Server refuses (error 239), or two, which is not modelled"
            + (renamed ? "; rename one so that the two are names of ASCII characters that differ in more than case and trailing spaces." : ".");

        Assert.Equal(why, ReadBody(kind, collation, read));
    }

    [Theory]
    [InlineData("multi", "Latin1_General_100_CS_AS")]
    [InlineData("multi", "Latin1_General_100_BIN2")]
    [InlineData("scalar", "Latin1_General_100_CS_AS")]
    [InlineData("scalar", "Latin1_General_100_BIN2")]
    public void A_function_whose_ctes_differ_only_in_case_is_typed_where_the_collation_counts_case(string kind, string collation)
    {
        var (_, read) = Body(kind, "A", afterReturn: false);
        var doc = Reading(collation, read.Definition, read.Select);

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p1");
        var field = Assert.Single(Fields(doc, Assert.Single(Results(doc, "dbo.p1")).Type));
        Assert.Equal("int", Assert.IsType<IrScalar>(field.Type).Sql);
    }

    [Theory]
    [InlineData("a", "Latin1_General_100_CI_AS", "dbo.p: its WITH names the CTE a twice, which SQL Server refuses (error 239), so the procedure cannot be created; rename one of the two.")]
    [InlineData("A", "Latin1_General_100_CI_AS", "dbo.p: its WITH names the CTE A twice, which SQL Server refuses (error 239), so the procedure cannot be created; rename one of the two.")]
    [InlineData("[a ]", "Latin1_General_100_CS_AS", "dbo.p: its WITH names the CTE a twice, which SQL Server refuses (error 239), so the procedure cannot be created; rename one of the two.")]
    [InlineData("A", null, "dbo.p: its WITH names the CTEs a and A, which may be one name under a database collation that neither the project nor the config file names, which SQL Server refuses (error 239), or two, which is not modelled; rename one so that the two are names of ASCII characters that differ in more than case and trailing spaces.")]
    [InlineData("A", "Turkish_100_CI_AS", "dbo.p: its WITH names the CTEs a and A, which may be one name under the collation Turkish_100_CI_AS, which SQL Server refuses (error 239), or two, which is not modelled.")]
    public void A_procedure_whose_with_names_a_cte_twice_where_the_walk_never_reaches_it_is_unknown_with_why(string second, string? collation, string why)
    {
        // SQL Server compiles the whole body at CREATE, so a WITH after the RETURN refuses the procedure too (observed:
        // A_function_or_procedure_whose_body_names_a_cte_twice_is_refused_at_create), though the walk stops before it. Its results
        // used to be typed. A caller that runs it fails (2812), so the caller's results are unknown for the same reason.
        var doc = Reading(collation, $"CREATE PROCEDURE dbo.p AS BEGIN SELECT 1 AS x; RETURN; WITH a AS (SELECT id FROM dbo.item), {second} AS (SELECT qty FROM dbo.item) SELECT * FROM a; END;", "EXEC dbo.p;");

        Assert.Equal(why, ResultsUnknown(doc, "dbo.p").Detail);
        Assert.Equal($"dbo.p is called at p1.sql:1:28: {why}", ResultsUnknown(doc, "dbo.p1").Detail);
    }

    [Theory]
    [InlineData("SELECT 1 AS x; WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item) SELECT * FROM a;", "SELECT")]
    [InlineData("SELECT 1 AS x; SELECT label FROM dbo.item; WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item) UPDATE a SET id = id;", "UPDATE")]
    [InlineData("DECLARE @k int = 1; IF @k = 1 SELECT 1 AS x; ELSE BEGIN; WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item) SELECT * FROM a; END;", "SELECT")]
    public void A_procedure_whose_walk_reaches_a_with_that_names_a_cte_twice_lists_no_result_set_even_one_before_it(string body, string keyword)
    {
        // The procedure is never created, so a result set it would return before the statement, or on another path, isn't listed
        // either: the walk's block withdraws every one (Walker.Blocked), and its reason names the statement.
        var doc = Reading("Latin1_General_100_CI_AS", $"CREATE PROCEDURE dbo.p AS BEGIN {body} END;");

        Assert.Equal($"{keyword} is not typed: its WITH names the CTE a twice, which SQL Server refuses (error 239), so the procedure's result sets cannot be listed.", ResultsUnknown(doc, "dbo.p").Detail);
    }

    [Theory]
    [InlineData("multi", true)]
    [InlineData("multi", false)]
    [InlineData("procedure", true)]
    [InlineData("procedure", false)]
    public void A_with_that_names_a_cte_twice_decides_wherever_it_stands_beside_one_that_does_not(string kind, bool first)
    {
        // Any WITH that repeats a name refuses the whole definition, whether a WITH that names each once comes before it or after.
        const string Clean = "WITH b AS (SELECT id FROM dbo.item) ";
        const string Twice = "WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item) ";
        var (one, two) = first ? (Twice, Clean) : (Clean, Twice);
        static string Name(string cte) => cte == Twice ? "a" : "b";
        var why = $"its WITH names the CTE a twice, which SQL Server refuses (error 239), so the {(kind == "multi" ? "function" : "procedure")} cannot be created; rename one of the two.";

        if (kind == "multi")
        {
            var doc = Reading("Latin1_General_100_CI_AS", $"CREATE FUNCTION dbo.f_multi() RETURNS @t TABLE (x int) AS BEGIN {one}INSERT @t SELECT id FROM {Name(one)}; {two}INSERT @t SELECT id FROM {Name(two)}; RETURN; END;", "SELECT * FROM dbo.f_multi();");
            Assert.Equal($"dbo.f_multi: {why}", UnlistedResult(doc, "dbo.p1"));
        }
        else
        {
            var doc = Reading("Latin1_General_100_CI_AS", $"CREATE PROCEDURE dbo.p AS BEGIN SELECT 1 AS x; RETURN; {one}SELECT id FROM {Name(one)}; {two}SELECT id FROM {Name(two)}; END;");
            Assert.Equal($"dbo.p: {why}", ResultsUnknown(doc, "dbo.p").Detail);
        }
    }

    [Theory]
    [InlineData("WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT * FROM a;")]
    [InlineData("WITH b AS (SELECT 1 AS v) SELECT * FROM b; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT * FROM a;")]
    [InlineData("WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT * FROM a; WITH b AS (SELECT 1 AS v) SELECT * FROM b;")]
    public void A_query_file_whose_with_names_a_cte_twice_where_the_walk_never_reaches_it_is_unknown_with_why(string after)
    {
        // sp_executesql compiles the whole text, so the WITH after the RETURN refuses it (239) and no result set comes back (observed:
        // A_query_file_whose_with_names_a_cte_twice_after_a_return_returns_nothing); the file's function used to claim one row.
        var doc = InferQuery.Infer(InferQuery.Shop, $"SELECT 1 AS one; RETURN; {after}");

        Assert.Null(doc.Query().Results);
        Assert.Equal(
            "queries/q.sql: its WITH names the CTE a twice, which SQL Server refuses (error 239), so the file cannot be run; rename one of the two.",
            Assert.Single(doc.Unknowns, u => u.Path == "results").Detail);
    }

    [Fact]
    public void A_query_file_whose_walk_reaches_a_with_that_names_a_cte_twice_names_that_statement_not_the_file()
    {
        // The walk's block names the statement that stops it, and says whose result sets can't be listed: the file's. The file-wide
        // reason is only for a WITH the walk never reached.
        var doc = InferQuery.Infer(InferQuery.Shop, "SELECT 1 AS one; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT * FROM a;");

        Assert.Null(doc.Query().Results);
        Assert.Equal(
            "SELECT is not typed: its WITH names the CTE a twice, which SQL Server refuses (error 239), so the file's result sets cannot be listed.",
            Assert.Single(doc.Unknowns, u => u.Path == "results").Detail);
    }

    [Fact]
    public void A_query_file_whose_walk_stops_at_a_jump_back_says_the_file_s_result_sets_cannot_be_listed()
    {
        var doc = InferQuery.Infer(InferQuery.Shop, "DECLARE @n int = 0;\nagain:\nSET @n = @n + 1;\nIF @n < 2 GOTO again;\nSELECT @n AS n;");

        Assert.Null(doc.Query().Results);
        Assert.EndsWith(", so the file's result sets cannot be listed.", Assert.Single(doc.Unknowns, u => u.Path == "results").Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_query_file_whose_insert_nests_a_write_says_the_file_s_result_sets_cannot_be_listed()
    {
        var doc = InferQuery.Infer(InferQuery.Shop, "INSERT INTO shop.orders (order_id, customer_id, placed, total, qty) SELECT d.order_id, d.customer_id, d.placed, d.total, d.qty FROM (DELETE FROM shop.orders OUTPUT deleted.order_id, deleted.customer_id, deleted.placed, deleted.total, deleted.qty) AS d;\nSELECT 1 AS one;");

        Assert.Null(doc.Query().Results);
        Assert.Equal(
            "An INSERT whose rows come from a write nested in it is not modelled yet, so the file's result sets cannot be listed.",
            Assert.Single(doc.Unknowns, u => u.Path == "results").Detail);
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AS")]
    [InlineData("Latin1_General_100_BIN2")]
    public void A_procedure_whose_ctes_differ_only_in_case_is_typed_where_the_collation_counts_case(string collation)
    {
        var doc = Reading(collation, "CREATE PROCEDURE dbo.p AS BEGIN SELECT 1 AS x; RETURN; WITH a AS (SELECT id FROM dbo.item), A AS (SELECT qty FROM dbo.item) SELECT * FROM a; END;");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal("x", Assert.Single(Fields(doc, Assert.Single(Results(doc, "dbo.p")).Type)).Name);
    }

    /// <summary>
    /// A multi-statement or scalar function whose body's WITH names <c>a</c> and <paramref name="second"/>, before or after its
    /// <c>RETURN</c>, and the procedure body that reads it.
    /// </summary>
    private static (string Name, (string Definition, string Select) Read) Body(string kind, string second, bool afterReturn)
    {
        var with = $"WITH a AS (SELECT id FROM dbo.item), {second} AS (SELECT qty FROM dbo.item)";
        return kind == "multi"
            ? ("dbo.f_multi", (afterReturn
                ? $"CREATE FUNCTION dbo.f_multi() RETURNS @t TABLE (x int) AS BEGIN INSERT @t VALUES (1); RETURN; {with} INSERT @t SELECT id FROM a; RETURN; END;"
                : $"CREATE FUNCTION dbo.f_multi() RETURNS @t TABLE (x int) AS BEGIN {with} INSERT @t SELECT id FROM a; RETURN; END;", "SELECT * FROM dbo.f_multi();"))
            : ("dbo.f_scalar", (afterReturn
                ? $"CREATE FUNCTION dbo.f_scalar() RETURNS int AS BEGIN DECLARE @x int = 1; IF @x = 1 RETURN @x; {with} SELECT @x = id FROM a; RETURN @x; END;"
                : $"CREATE FUNCTION dbo.f_scalar() RETURNS int AS BEGIN DECLARE @x int; {with} SELECT @x = id FROM a; RETURN @x; END;", "SELECT dbo.f_scalar() AS s;"));
    }

    /// <summary>
    /// The reason a procedure reading the function gets: for a multi-statement one, its result unlisted by <c>SELECT *</c> and its
    /// column unknown by name, both for the same reason; for a scalar one, the column its call gives.
    /// </summary>
    private static string ReadBody(string kind, string? collation, (string Definition, string Select) read)
    {
        if (kind == "scalar")
            return UnknownField(Reading(collation, read.Definition, read.Select), "dbo.p1", "s");
        var doc = Reading(collation, read.Definition, read.Select, "SELECT x FROM dbo.f_multi();");
        var why = UnlistedResult(doc, "dbo.p1");
        Assert.Equal(why, UnknownField(doc, "dbo.p2", "x"));
        return why;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("SQL_Latin1_General_CP1_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    [InlineData("Latin1_General_100_BIN2")]
    [InlineData("Latin1_General_100_CI_AI")]
    public void The_rename_the_unsure_remedy_asks_for_gives_two_names_the_comparison_shows_to_be_two(string? collation)
    {
        // The remedy is given only where renaming settles it: every pair it allows, names of ASCII characters that differ in more than
        // case and trailing spaces, NameComparison calls Different. a and [a ] differ in more than case, but the server takes them for
        // one (observed: A_query_file_whose_with_names_a_cte_twice_after_a_return_returns_nothing), so the wording leaves them out. So too
        // a and á: they differ in more than case, but an _AI collation takes them for one, so the wording allows only ASCII characters.
        var names = NameComparison.For(collation);
        var detail = new RepeatedCte(new CommonTableExpression(), "its WITH names the CTEs a and A, which may be one", Refused: false).Detail("dbo.v", "the view cannot be created", names);

        Assert.EndsWith("; rename one so that the two are names of ASCII characters that differ in more than case and trailing spaces.", detail, StringComparison.Ordinal);
        (string, string)[] allowed = [("a", "b"), ("ab", "a-b"), ("ab", "a'b"), ("a", "ab"), ("a b", "ab")];
        (string, string)[] notAllowed = [("a", "a "), ("a", "a   "), ("ab ", "ab")];
        Assert.All(allowed, pair => Assert.Equal(NameMatch.Different, names.Compare(pair.Item1, pair.Item2)));
        Assert.All(notAllowed, pair => Assert.NotEqual(NameMatch.Different, names.Compare(pair.Item1, pair.Item2)));
        if (collation?.Contains("_AI", StringComparison.Ordinal) == true)
            Assert.NotEqual(NameMatch.Different, names.Compare("a", "\u00e1"));
    }

    [Theory]
    [InlineData("Turkish_100_CI_AS")]
    [InlineData("Not_A_Collation")]
    public void No_remedy_is_given_under_a_collation_where_no_rename_settles_whether_two_names_are_one(string collation)
    {
        var names = NameComparison.For(collation);
        var detail = new RepeatedCte(new CommonTableExpression(), "its WITH names the CTEs v and w, which may be one", Refused: false).Detail("dbo.v", "the view cannot be created", names);

        Assert.False(names.TellsAsciiNamesApart);
        Assert.Equal("dbo.v: its WITH names the CTEs v and w, which may be one.", detail);
    }

    private static (string Name, string Source) Refused(string kind) => kind == "view" ? ("dbo.dup_view", "dbo.dup_view") : ("dbo.dup_fn", "dbo.dup_fn()");

    private static string Definition(string kind, string with) => kind == "view"
        ? $"CREATE VIEW dbo.dup_view AS {with};"
        : $"CREATE FUNCTION dbo.dup_fn() RETURNS TABLE AS RETURN {with};";

    /// <summary>The detail of the unknown that leaves <paramref name="id"/>'s one result set unlisted: a rowset whose columns aren't named.</summary>
    private static string UnlistedResult(IrDocument doc, string id)
    {
        Assert.IsType<IrUnknownType>(Assert.Single(Results(doc, id)).Type);
        return Assert.Single(doc.Unknowns, u => u.Object == id).Detail;
    }

    /// <summary>The detail of the unknown that leaves <paramref name="column"/>, <paramref name="id"/>'s one column, unknown.</summary>
    private static string UnknownField(IrDocument doc, string id, string column)
    {
        var field = Assert.Single(Fields(doc, Assert.Single(Results(doc, id)).Type));
        Assert.Equal(column, field.Name);
        Assert.IsType<IrUnknownType>(field.Type);
        return Assert.Single(doc.Unknowns, u => u.Object == id).Detail;
    }

    /// <summary>
    /// The document of <c>dbo.p1</c>, <c>dbo.p2</c> and so on, one for each of <paramref name="reads"/>, over the standard tables and
    /// <paramref name="definitions"/>, and of any procedure of <c>dbo</c> those define, under <paramref name="collation"/>, which
    /// the database compares its names by too.
    /// </summary>
    private static IrDocument Reading(string? collation, string definitions, params string[] reads)
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        dir.File("defined.sql", definitions);
        for (var i = 0; i < reads.Length; i++)
            dir.File($"p{i + 1}.sql", $"CREATE PROCEDURE dbo.p{i + 1} AS {reads[i]}");
        var project = SqlProject.Load(dir.Path, collation, catalogCollation: CatalogCollations.DatabaseDefault);
        Assert.Empty(project.Diagnostics);
        return project.Infer(project.Select([ObjectPattern.Parse("dbo.p*")]).Procedures, HaruspexConfig.None(".")).Expected();
    }
}

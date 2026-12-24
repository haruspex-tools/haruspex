using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A WITH that names a CTE twice, which SQL Server refuses (observed: A_with_that_names_a_cte_twice_is_refused, error 239): no
// statement with one is typed, and none stops the run. Two names are one as the database's collation compares them, so a pair
// that differs in case or holds a character outside ASCII is refused, typed or left unknown by the collation (CommonTables,
// NameComparison).
public partial class DmlTests
{
    private const string Twice = "WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item)";

    [Theory]
    [InlineData(Twice + " SELECT * FROM a;")]
    [InlineData(Twice + " SELECT qty FROM a;")]
    [InlineData("WITH a AS (SELECT id FROM dbo.item), [a ] AS (SELECT qty FROM dbo.item) SELECT * FROM a;")]
    [InlineData("DECLARE @x int; " + Twice + " SELECT @x = qty FROM a; SELECT @x AS x;")]
    [InlineData("DECLARE @x int = 1; IF @x = 1 BEGIN; " + Twice + " SELECT @x = qty FROM a; END; SELECT @x AS x;")]
    public void A_select_after_a_with_that_names_a_cte_twice_leaves_the_results_unknown_with_why(string query)
    {
        // The later CTE of the name used to win without a word, typing a procedure no server holds; one that only assigned a
        // variable left it its declared type, claimed of a procedure the server refuses.
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {query}"));

        Assert.Equal("SELECT is not typed: its WITH names the CTE a twice, which SQL Server refuses (error 239), so the procedure's result sets cannot be listed.", ResultsUnknown(doc).Detail);
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.dup_view AS " + Twice + " SELECT * FROM a;", "SELECT * FROM dbo.dup_view;")]
    [InlineData("CREATE FUNCTION dbo.dup_fn() RETURNS TABLE AS RETURN " + Twice + " SELECT * FROM a;", "SELECT * FROM dbo.dup_fn();")]
    public void A_procedure_reading_a_view_or_inline_function_whose_with_names_a_cte_twice_leaves_its_result_unknown_with_why(string definition, string read)
    {
        // The server refuses to create either (239), and the procedure's own statement is not blocked, so the reading of the view or
        // function (Typer.NotCreated) keeps the later CTE's column from being typed, and binding lists none of its columns
        // (DmlTests.RepeatedCteViews).
        var doc = Doc(("defined", definition), ("p", $"CREATE PROCEDURE dbo.p AS {read}"));

        Assert.IsType<IrUnknownType>(Assert.Single(Results(doc)).Type);
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains("names the CTE a twice, which SQL Server refuses (error 239)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.dup_view AS " + Twice + " SELECT * FROM a;", "dbo.dup_view")]
    [InlineData("CREATE FUNCTION dbo.dup_fn() RETURNS TABLE AS RETURN " + Twice + " SELECT * FROM a;", "dbo.dup_fn()")]
    public void A_variable_assigned_from_a_view_or_inline_function_whose_with_names_a_cte_twice_lists_the_unknown_where_it_reaches(string definition, string source)
    {
        // The variable keeps its declared type, so the unknown reaches the result only as a reason it may be null, and the IR lists
        // it there with the view's or function's reason (decision 0223).
        var doc = Doc(("defined", definition), ("p", $"CREATE PROCEDURE dbo.p AS BEGIN DECLARE @x int; SELECT @x = qty FROM {source}; SELECT @x AS x; END"));

        Assert.IsNotType<IrUnknownType>(Field(doc, "x").Type);
        Assert.True(Field(doc, "x").Nullable);
        var unknown = Assert.Single(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.StartsWith("Its type is known, and it may be null because of an unknown here: ", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains("names the CTE a twice, which SQL Server refuses (error 239)", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void An_assigning_select_after_a_with_that_names_a_cte_twice_records_no_assigned_unknown()
    {
        // The walk stops at the statement before it assigns, so the results are unknown with the reason, and no variable carries an
        // unknown of its own to a later result.
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS BEGIN DECLARE @x int; {Twice} SELECT @x = qty FROM a; SELECT @x AS x; END"));

        Assert.StartsWith("SELECT is not typed: its WITH names the CTE a twice", ResultsUnknown(doc).Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.StartsWith("Its type is known", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Twice + " UPDATE a SET id = id;", "UPDATE")]
    [InlineData(Twice + " UPDATE a SET id = id OUTPUT inserted.id;", "UPDATE")]
    [InlineData(Twice + " DELETE a;", "DELETE")]
    [InlineData(Twice + " INSERT a (id) VALUES (1);", "INSERT")]
    [InlineData(Twice + " INSERT a (id) EXEC dbo.other;", "INSERT")]
    [InlineData(Twice + " MERGE a USING (SELECT 1 AS k) AS s ON a.id = s.k WHEN MATCHED THEN DELETE;", "MERGE")]
    public void A_write_after_a_with_that_names_a_cte_twice_leaves_the_results_unknown_with_why(string write, string keyword)
    {
        // Such a write stopped the whole run with an internal error, naming neither the file nor the line.
        var doc = Doc(("other", "CREATE PROCEDURE dbo.other AS SELECT 1 AS id;"), ("p", $"CREATE PROCEDURE dbo.p AS BEGIN {write} SELECT qty FROM dbo.item; END"));

        Assert.Equal($"{keyword} is not typed: its WITH names the CTE a twice, which SQL Server refuses (error 239), so the procedure's result sets cannot be listed.", ResultsUnknown(doc).Detail);
    }

    [Theory]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", "names the CTE A twice, which SQL Server refuses (error 239)")]
    [InlineData("Latin1_General_100_CI_AI", "names the CTE A twice, which SQL Server refuses (error 239)")]
    [InlineData(null, "names the CTEs a and A, which may be one name under a database collation that neither the project nor the config file names, which SQL Server refuses (error 239), or two, which is not modelled")]
    [InlineData("Turkish_100_CI_AS", "names the CTEs a and A, which may be one name under the collation Turkish_100_CI_AS, which SQL Server refuses (error 239), or two, which is not modelled")]
    public void A_with_whose_ctes_differ_only_in_case_is_refused_or_unknown_by_the_collation(string? collation, string why)
    {
        // Observed: A_with_whose_ctes_differ_only_in_case_or_accent_is_refused_or_two_by_the_collation. Where the collation isn't
        // known, or compares ASCII names by more than case, whether they are one isn't known either.
        var doc = Under(collation, "WITH a AS (SELECT id FROM dbo.item), A AS (SELECT qty FROM dbo.item) SELECT * FROM a;");

        Assert.Equal($"SELECT is not typed: its WITH {why}, so the procedure's result sets cannot be listed.", ResultsUnknown(doc).Detail);
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "a", "id")]
    [InlineData("Latin1_General_100_CS_AS", "A", "qty")]
    [InlineData("Latin1_General_100_BIN2", "a", "id")]
    [InlineData("Latin1_General_100_BIN2", "A", "qty")]
    public void A_with_whose_ctes_differ_only_in_case_is_two_ctes_bound_apart_where_the_collation_counts_case(string collation, string read, string column)
    {
        // The server takes them for two and reads each by its own name (observed:
        // A_with_whose_ctes_differ_only_in_case_or_accent_is_refused_or_two_by_the_collation).
        var doc = Under(collation, $"WITH a AS (SELECT id FROM dbo.item), A AS (SELECT qty FROM dbo.item) SELECT * FROM {read};");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal(column, Assert.Single(Fields(doc, Assert.Single(Results(doc)).Type)).Name);
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "a", "á")]
    [InlineData("Latin1_General_100_CI_AS", "strasse", "straße")]
    [InlineData("Finnish_Swedish_100_CI_AS", "v", "w")]
    [InlineData("Not_A_Collation", "a", "b")]
    public void A_with_whose_ctes_may_be_one_name_under_the_collation_is_unknown_with_why(string collation, string first, string second)
    {
        // á isn't a under a collation that heeds accents, but whether a character outside ASCII stands for others there isn't
        // modelled (under one that ignores them, see DmlTests.Accents.cs); and straße is strasse under one that doesn't. Under a collation whose ASCII names compare by more than case, or one not known,
        // even two ASCII names may be one.
        var doc = Under(collation, $"WITH {first} AS (SELECT id FROM dbo.item), {second} AS (SELECT qty FROM dbo.item) SELECT * FROM {first};");

        var detail = ResultsUnknown(doc).Detail;
        Assert.StartsWith($"SELECT is not typed: its WITH names the CTEs {first} and {second}, which may be one name under the collation {collation}", detail, StringComparison.Ordinal);
        Assert.EndsWith(", which SQL Server refuses (error 239), or two, which is not modelled, so the procedure's result sets cannot be listed.", detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SQL_Latin1_General_CP1_CI_AS")]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    [InlineData(null)]
    public void A_with_whose_ctes_have_two_ascii_names_is_typed_under_a_plain_or_unknown_collation(string? collation)
    {
        var doc = Under(collation, "WITH a AS (SELECT id FROM dbo.item), b AS (SELECT qty FROM dbo.item) SELECT a.id, b.qty FROM a CROSS JOIN b;");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal(2, Fields(doc, Results(doc)[0].Type).Count);
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "a", "A")]
    [InlineData("Latin1_General_100_CI_AI", "a", "á")]
    public void A_with_whose_ctes_may_be_one_name_under_the_catalog_s_collation_alone_is_unknown_with_why(string collation, string first, string second)
    {
        // Two names under the one and one under the other, and nothing says which the database compares its names by.
        var doc = Under(collation, $"WITH {first} AS (SELECT id FROM dbo.item), {second} AS (SELECT qty FROM dbo.item) SELECT * FROM {first};", null);

        Assert.StartsWith(
            $"SELECT is not typed: its WITH names the CTEs {first} and {second}, which may be one name under the collation {collation}, or the collation SQL_Latin1_General_CP1_CI_AS if the database was created with it for its catalog,",
            ResultsUnknown(doc).Detail,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The document of <c>dbo.p</c>, whose body is <paramref name="query"/>, over the standard tables, under <paramref name="collation"/>,
    /// where the database compares its names by <paramref name="catalog"/>: its own unless given, and not known when null.
    /// </summary>
    private static IrDocument Under(string? collation, string query, string? catalog = CatalogCollations.DatabaseDefault)
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p AS {query}");
        var project = SqlProject.Load(dir.Path, collation, catalogCollation: catalog);
        Assert.Empty(project.Diagnostics);
        return project.Infer(project.Select([ObjectPattern.Parse("dbo.p")]).Procedures, HaruspexConfig.None(".")).Expected();
    }
}

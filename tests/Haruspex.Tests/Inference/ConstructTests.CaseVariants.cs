using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// Names that differ only in case: two columns of a table, or two variables or temporary tables of a body, stop the run (HAR1022,
// decision 0119), so inference meets such names only where no reader sees them: the columns of a derived table, a CTE or a view,
// and of a temporary table SELECT … INTO makes from them. Only a database that compares names by case takes those (one that
// ignores case refuses them, 8156 and 4506), so a reference in one's own case is read as that one where the collation is not
// known (decision 0220), and the relation is unknown where it ignores case.
public partial class ConstructTests
{
    /// <summary>
    /// Columns Code and code, and qty and Qty, that differ only in case, as a query on a database of Latin1_General_100_CS_AS may
    /// name them. Matched ignoring case, code would be read as Code's varchar(10) and Qty as qty's int that is never null.
    /// </summary>
    private const string CaseVariantRow = "SELECT CAST('x' AS varchar(10)) AS Code, CAST(NULL AS int) AS code, 2 AS qty, CAST(NULL AS int) AS Qty";

    [Theory]
    [InlineData($"SELECT d.code, d.Qty FROM ({CaseVariantRow}) AS d;")]
    [InlineData($"WITH d AS ({CaseVariantRow}) SELECT code, Qty FROM d;")]
    [InlineData($"SELECT x.code, x.Qty FROM (SELECT * FROM ({CaseVariantRow}) AS d) AS x;")]
    public void A_column_whose_name_another_differs_from_only_in_case_is_read_in_its_own_case(string query)
    {
        // A database that compares by case reads code as the int that may be null, and Qty so too; one whose collation is not
        // known is assumed to settle ASCII names one way or the other, and only one that compares by case takes the relation.
        foreach (var collation in (string?[])["Latin1_General_100_CS_AS", null])
        {
            var doc = InferProcedure.InferUnder(collation, "*.*", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{query}"));
            foreach (var name in new[] { "code", "Qty" })
            {
                var field = Fields(doc).Single(f => f.Name == name);
                Assert.True(IsInt(field), $"{collation}: {name} is {field.Type}");
                Assert.True(field.Nullable);
            }
        }
    }

    [Theory]
    [InlineData($"SELECT d.code, d.Qty FROM ({CaseVariantRow}) AS d;")]
    [InlineData($"WITH d AS ({CaseVariantRow}) SELECT code, Qty FROM d;")]
    [InlineData($"SELECT x.code, x.Qty FROM (SELECT * FROM ({CaseVariantRow}) AS d) AS x;")]
    public void A_relation_whose_columns_differ_only_in_case_is_refused_where_case_is_ignored(string query)
    {
        // SQL Server refuses the procedure for the derived table or CTE (8156), so it never exists and returns nothing (decision 0232).
        var doc = InferProcedure.InferUnder("Latin1_General_100_CI_AS", "*.*", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{query}"));

        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Path == "results" && u.Detail.Contains("names code twice, which SQL Server refuses (error 8156)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_temporary_table_made_from_columns_that_differ_only_in_case_is_unknown()
    {
        var doc = Infer(("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT * INTO #i FROM ({CaseVariantRow}) AS d; SELECT code, Qty FROM #i;"));

        foreach (var name in new[] { "code", "Qty" })
            Assert.IsType<IrUnknownType>(Fields(doc).Single(f => f.Name == name).Type);
    }

    [Fact]
    public void A_column_added_beside_one_that_differs_from_it_only_in_case_is_unknown()
    {
        // ALTER TABLE … ADD isn't applied to the model, so the table it changes is unknown, and its pair is never matched.
        var doc = Infer(
            ("tables.sql", "CREATE TABLE dbo.item (id int NOT NULL, Code varchar(10) NOT NULL);\nGO\nALTER TABLE dbo.item ADD code int NULL;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT code FROM dbo.item;"));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
    }

    [Fact]
    public void A_view_whose_columns_differ_only_in_case_is_read_by_case_and_unknown_where_case_is_ignored()
    {
        // A view's columns are listed by name: two that differ only in case are listed where the database tells them apart, and
        // a database that ignores case refuses the view (4506), so every column read from it is unknown there.
        foreach (var collation in (string?[])["Latin1_General_100_CS_AS", null])
        {
            var doc = InferProcedure.InferUnder(collation, "*.*", ("tables.sql", $"CREATE VIEW dbo.v AS {CaseVariantRow};"), ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT code, Qty, qty FROM dbo.v;"));
            Assert.All(Fields(doc), f => Assert.IsType<IrScalar>(f.Type));
        }

        var ignoring = InferProcedure.InferUnder("Latin1_General_100_CI_AS", "*.*", ("tables.sql", $"CREATE VIEW dbo.v AS {CaseVariantRow};"), ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT code, Qty, qty FROM dbo.v;"));
        Assert.All(Fields(ignoring), f => Assert.IsType<IrUnknownType>(f.Type));
    }

    [Theory]
    // A callee that creates #T and reads #t reads its own #T on a case-insensitive server and its caller's #t on a case-sensitive
    // one, so the call is followed neither way (decision 0119). A callee that only reads #T, or creates #t, is followed as before.
    [InlineData("CREATE TABLE #T (y varchar(5) NULL); INSERT #T VALUES ('in'); SELECT * FROM #t;", true)]
    [InlineData("SELECT 1 AS one INTO #T; SELECT * FROM #t;", true)]
    [InlineData("CREATE TABLE #t (y varchar(5) NULL); INSERT #t VALUES ('in'); SELECT * FROM #t;", false)]
    [InlineData("SELECT * FROM #T;", false)]
    public void A_callee_that_creates_a_temporary_table_whose_name_differs_only_in_case_from_its_caller_s_is_not_followed(string inner, bool unknown)
    {
        var doc = InferProcedure.Infer(
            "dbo.outer_p",
            ("inner.sql", $"CREATE PROCEDURE dbo.inner_p AS\n{inner}"),
            ("outer.sql", "CREATE PROCEDURE dbo.outer_p AS\nCREATE TABLE #t (x int NOT NULL); INSERT #t VALUES (1); EXEC dbo.inner_p;"));

        Assert.Equal(unknown, doc.Unknowns.Any(u => u.Detail.Contains("differs only in case from the caller's #t", StringComparison.Ordinal)));
        if (!unknown)
            Assert.NotEmpty(Fields(doc));
    }
}

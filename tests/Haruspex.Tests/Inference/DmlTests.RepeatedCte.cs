using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// A WITH that names a CTE twice, which SQL Server refuses (observed: A_with_that_names_a_cte_twice_is_refused, error 239): no
// statement with one is typed, and none stops the run.
public partial class DmlTests
{
    private const string Twice = "WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item)";

    [Theory]
    [InlineData(Twice + " SELECT * FROM a;")]
    [InlineData(Twice + " SELECT qty FROM a;")]
    [InlineData("WITH a AS (SELECT id FROM dbo.item), A AS (SELECT qty FROM dbo.item) SELECT * FROM a;")]
    public void A_select_after_a_with_that_names_a_cte_twice_is_unknown_with_why(string query)
    {
        // The later CTE of the name used to win without a word, typing a procedure no server holds.
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {query}"));

        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains("names the CTE a twice, which SQL Server refuses (error 239)", StringComparison.OrdinalIgnoreCase));
        Assert.IsType<IrUnknownType>(Assert.Single(Results(doc)).Type);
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
}

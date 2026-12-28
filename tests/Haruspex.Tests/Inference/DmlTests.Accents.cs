using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// Under a collation that ignores accents, a letter is its base where every such collation of its designator takes it for it
// (NameComparison's accent table, decision 0226): so a WITH naming a and á is refused there, as the server refuses it, and a CTE á
// is the one a reference a reads. Observed: NameComparisonObservationTests.Accents.cs.
public partial class DmlTests
{
    [Theory]
    [InlineData("Latin1_General_100_CI_AI", "a", "á")]
    [InlineData("Latin1_General_CI_AI", "a", "á")]
    [InlineData("SQL_Latin1_General_CP1_CI_AI", "e", "é")]
    [InlineData("Japanese_XJIS_140_CI_AI", "e", "é")]
    [InlineData("Latin1_General_100_CS_AI", "a", "á")]
    [InlineData("Latin1_General_100_CI_AI_SC_UTF8", "a", "á")]
    [InlineData("Greek_100_CI_AI", "α", "ά")]
    public void A_with_whose_ctes_differ_only_by_accents_is_refused_under_a_collation_that_folds_them(string collation, string first, string second)
    {
        var doc = Under(collation, $"WITH {first} AS (SELECT id FROM dbo.item), {second} AS (SELECT qty FROM dbo.item) SELECT * FROM {first};");

        Assert.Equal($"SELECT is not typed: its WITH names the CTE {second} twice, which SQL Server refuses (error 239), so the procedure's result sets cannot be listed.", ResultsUnknown(doc).Detail);
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "a", "á")]
    [InlineData("Greek_100_CI_AS", "α", "ά")]
    [InlineData("Icelandic_100_CI_AI", "a", "á")]
    [InlineData("Hungarian_Technical_100_CS_AI", "A", "À")]
    [InlineData("Latin1_General_100_CI_AI", "á", "a\u0301")]
    public void A_with_whose_ctes_differ_only_by_accents_is_unknown_with_why_where_the_fold_is_not_modelled(string collation, string first, string second)
    {
        // The server takes the first four for two CTEs and the last for one, but none is a letter every collation of its
        // designator folds, and a combining sequence is settled only against itself.
        var doc = Under(collation, $"WITH {first} AS (SELECT id FROM dbo.item), {second} AS (SELECT qty FROM dbo.item) SELECT * FROM {first};");

        Assert.StartsWith($"SELECT is not typed: its WITH names the CTEs {first} and {second}, which may be one name under the collation {collation}", ResultsUnknown(doc).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AI", "A", "id")]
    [InlineData("Latin1_General_100_CS_AI", "á", "qty")]
    public void A_with_whose_ctes_differ_by_case_and_accent_is_two_ctes_under_a_collation_that_counts_case_and_ignores_accents(string collation, string read, string column)
    {
        var doc = Under(collation, $"WITH A AS (SELECT id FROM dbo.item), á AS (SELECT qty FROM dbo.item) SELECT * FROM {read};");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal(column, Assert.Single(Fields(doc, Assert.Single(Results(doc)).Type)).Name);
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AI", "A")]
    [InlineData("Latin1_General_100_CI_AI", "a")]
    [InlineData("Greek_100_CI_AI", "α")]
    public void A_cte_named_with_an_accent_is_read_by_its_base_under_a_collation_that_folds_it(string collation, string read)
    {
        var cte = collation.StartsWith("Greek", StringComparison.Ordinal) ? "ά" : "á";
        var doc = Under(collation, $"WITH {cte} AS (SELECT qty FROM dbo.item) SELECT * FROM {read};");

        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal("qty", Assert.Single(Fields(doc, Assert.Single(Results(doc)).Type)).Name);
    }
}

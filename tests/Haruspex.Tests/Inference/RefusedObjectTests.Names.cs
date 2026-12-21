namespace Haruspex.Tests.Inference;

// How a derived table's or CTE's column is named, where that decides whether SQL Server refuses it: IDENTITYCOL and ROWGUIDCOL are
// named after the column they read, which the server takes; an empty alias is refused with an error of its own (1038), which isn't
// modelled, so nothing is said of it; and a name twice is shown as the server names it, its trailing spaces kept.
// Why: docs/decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md.
public partial class RefusedObjectTests
{
    private const string Identities = "CREATE TABLE dbo.ti (id int IDENTITY NOT NULL); CREATE TABLE dbo.tg (g uniqueidentifier ROWGUIDCOL NOT NULL);";

    /// <summary>Each form whose derived table or CTE reads IDENTITYCOL or ROWGUIDCOL without an alias, in each kind.</summary>
    public static TheoryData<string, string, string> NamedAfterTheirColumn { get; } = Crossed(
    [
        ("", "SELECT 5 AS z FROM (SELECT IDENTITYCOL FROM dbo.ti) AS d"),
        ("", "SELECT 5 AS z FROM (SELECT t.IDENTITYCOL FROM dbo.ti AS t) AS d"),
        ("", "SELECT 5 AS z FROM (SELECT ROWGUIDCOL FROM dbo.tg) AS d"),
        ("WITH c AS (SELECT IDENTITYCOL FROM dbo.ti)", "SELECT 5 AS z FROM c"),
    ]);

    [Theory]
    [MemberData(nameof(NamedAfterTheirColumn))]
    public void A_derived_table_reading_identitycol_or_rowguidcol_is_not_taken_for_one_with_an_unnamed_column(string kind, string with, string query)
    {
        // Created and run, named after the column (reported by review, 21 Dec 2026, on SQL Server 2025).
        var (outcome, reader) = InKind(kind, with, query, null, null, Identities);

        Assert.Empty(Refusals(outcome));
        Assert.All(outcome.Expected().Unknowns.Where(u => u.Object == reader), u => Assert.DoesNotContain("refuse", u.Detail, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("view")]
    [InlineData("procedure")]
    public void A_derived_table_with_an_empty_alias_is_not_said_to_be_refused_for_an_unnamed_column(string kind)
    {
        // Refused with 1038, "an object or column name is missing or empty", not 8155; that error isn't modelled.
        var (outcome, reader) = InKind(kind, "", "SELECT 5 AS z FROM (SELECT 1 AS '') AS d", null, null);

        Assert.Empty(Refusals(outcome));
        Assert.All(outcome.Expected().Unknowns.Where(u => u.Object == reader), u => Assert.DoesNotContain("8155", u.Detail, StringComparison.Ordinal));
    }

    [Theory]
    // As the server names it in the error, a select list's and a column list's alike (observed: 'B ', '  ', 'a', 'A ').
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS [b], 2 AS [B ]) AS d", "its derived table d names [B ] twice", "give one of the two another name with AS, or list the derived table's columns")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS [ ], 2 AS [  ]) AS d", "its derived table d names [  ] twice", "give one of the two another name with AS, or list the derived table's columns")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS [a ], 2 AS [a]) AS d", "its derived table d names a twice", "give one of the two another name with AS, or list the derived table's columns")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1, 2) AS d ([b], [B ])", "the column list of its derived table d names [B ] twice", "name each column once")]
    public void A_name_twice_is_shown_as_sql_server_names_it(string query, string why, string remedy) =>
        Assert.Equal(
            $"dbo.m: {why}, which SQL Server refuses (error 8156), so the view cannot be created; {remedy}.",
            Assert.Single(Refusals(InKind("view", "", query, "Latin1_General_100_CI_AS", null).Outcome)).Message);

    [Theory]
    // A name twice in one relation is twice in each star over it, and the server names the innermost first (observed:
    // A_name_twice_is_reported_for_the_innermost_relation_first).
    [InlineData("", "SELECT 5 AS z FROM (SELECT * FROM (SELECT 1 AS a, 2 AS a) AS i) AS o", "derived table")]
    // The outer one has a name twice of its own as well.
    [InlineData("", "SELECT 5 AS z FROM (SELECT 3 AS b, 4 AS b FROM (SELECT 1 AS a, 2 AS a) AS i) AS o", "derived table")]
    [InlineData("", "SELECT 5 AS z FROM (SELECT i.* FROM (SELECT 1 AS a, 2 AS a) AS i) AS o", "derived table")]
    [InlineData("", "SELECT 5 AS z FROM (SELECT * FROM (SELECT * FROM (SELECT 1 AS a, 2 AS a) AS i) AS m) AS o", "derived table")]
    [InlineData("WITH i AS (SELECT 1 AS a, 2 AS a)", "SELECT 5 AS z FROM (SELECT * FROM i) AS o", "CTE")]
    [InlineData("WITH i AS (SELECT 1 AS a, 2 AS a), m AS (SELECT * FROM i)", "SELECT 5 AS z FROM (SELECT * FROM m) AS o", "CTE")]
    public void A_name_twice_is_said_of_the_innermost_relation(string with, string query, string relation)
    {
        foreach (var kind in new[] { "view", "procedure" })
            Assert.Contains($"its {relation} i names a twice, which SQL Server refuses (error 8156)", Assert.Single(Refusals(InKind(kind, with, query, "Latin1_General_100_CI_AS", 170).Outcome)).Message, StringComparison.Ordinal);
    }
}

using Haruspex.Diagnostics;

namespace Haruspex.Tests.Inference;

// A built-in rowset function the declared level doesn't have, wherever it stands: a view or inline function over it is never created
// (208), so what reads it is unknown and it is warned of; in any other kind the statement fails when it runs, so a call ends there
// (observed: RefusedObjectObservationTests.Rowsets). Why: docs/decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md.
public partial class RefusedObjectTests
{
    private static readonly (string Query, int From, string Name)[] RowsetQueries =
    [
        ("SELECT 5 AS z FROM STRING_SPLIT(N'a,b', N',')", 130, "STRING_SPLIT"),
        ("SELECT 5 AS z WHERE EXISTS (SELECT * FROM OPENJSON(N'[1]'))", 130, "OPENJSON"),
        ("SELECT (SELECT COUNT(*) FROM GENERATE_SERIES(1, 3)) AS z", 160, "GENERATE_SERIES"),
        ("SELECT 5 AS z FROM dbo.item AS i CROSS APPLY REGEXP_SPLIT_TO_TABLE(i.label, N',') AS s", 170, "REGEXP_SPLIT_TO_TABLE"),
        ("SELECT s.value AS z FROM STRING_SPLIT(N'a,b', N',') AS s", 130, "STRING_SPLIT"),
    ];

    /// <summary>Each rowset in each place, as a query of column z, the least level that has it, and its name.</summary>
    public static TheoryData<string, string, int, string> RowsetsInQueries { get; } = RowsetsCrossed();

    [Theory]
    [MemberData(nameof(RowsetsInQueries))]
    public void A_view_or_inline_function_over_a_rowset_its_level_lacks_is_unknown_and_warned_of(string kind, string query, int from, string name)
    {
        var (module, noun) = Named(kind);
        var (belowOutcome, belowReader) = InKind(kind, "", query, null, from - 10);
        var detail = $"{module}: {name} needs compatibility level {from}; at the config file's compatibilityLevel, {from - 10}, SQL Server doesn't find it (error 208), so the {noun}; raise the database's compatibility level to {from}, or write it without {name}.";

        Assert.Contains(belowOutcome.Expected().Unknowns, u => u.Object == belowReader && u.Detail == detail);
        Assert.Equal(detail, Assert.Single(Refusals(belowOutcome)).Message);
        Assert.Empty(Refusals(InKind(kind, "", query, null, from).Outcome));
    }

    [Theory]
    [InlineData("view")]
    [InlineData("inline")]
    public void A_view_over_a_rowset_its_level_lacks_and_a_table_the_project_lacks_is_unknown_and_not_warned_of(string kind)
    {
        var (outcome, reader) = InKind(kind, "", "SELECT 5 AS z FROM dbo.nowhere CROSS JOIN STRING_SPLIT(N'a', N',')", null, 120);

        Assert.Empty(Refusals(outcome));
        Assert.Contains("either way the", Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader).Detail, StringComparison.Ordinal);
    }

    [Theory]
    // The server's order (observed: Where_a_rowset_and_a_derived_table_are_refused_the_server_reports_one_first).
    [InlineData("SELECT 5 AS z FROM STRING_SPLIT(N'a', N',') AS s CROSS JOIN (SELECT 1) AS d", "208")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d CROSS JOIN STRING_SPLIT(N'a', N',') AS s", "8155")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d WHERE EXISTS (SELECT * FROM STRING_SPLIT(N'a', N','))", "8155")]
    [InlineData("SELECT (SELECT COUNT(*) FROM STRING_SPLIT(N'a', N',')) AS z FROM (SELECT 1 AS k) AS d WHERE EXISTS (SELECT * FROM (SELECT 1) AS e)", "8155")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS k) AS d WHERE EXISTS (SELECT * FROM STRING_SPLIT(N'a', N',')) AND EXISTS (SELECT * FROM (SELECT 1) AS e)", "208")]
    public void Where_a_rowset_and_a_derived_table_are_refused_the_warning_names_the_one_sql_server_reports(string query, string error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind("view", "", query, null, 120).Outcome)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_rowset_the_level_lacks_that_names_the_project_s_function_is_not_refused()
    {
        var (outcome, _) = InKind("view", "", "SELECT 5 AS z FROM STRING_SPLIT(N'a', N',')", null, 120, "CREATE FUNCTION dbo.STRING_SPLIT(@s nvarchar(10), @d nchar(1)) RETURNS TABLE AS RETURN SELECT N'own' AS value;");

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("procedure")]
    [InlineData("file")]
    public void A_call_reaching_a_rowset_its_level_lacks_fails_there(string kind)
    {
        // Created, and a call that reaches the statement fails there; one that doesn't succeeds.
        var always = InKind(kind, "", "SELECT 1 AS first; SELECT 5 AS z FROM STRING_SPLIT(N'a', N','); SELECT 2 AS second", null, 120).Outcome.Expected();
        var guarded = InKind(kind, "", "SELECT 1 AS first; IF EXISTS (SELECT * FROM OPENJSON(N'[1]')) SELECT 3 AS third; SELECT 2 AS second", null, 120).Outcome.Expected();
        var maybe = InKind(kind, "", "DECLARE @p int = 1; SELECT 1 AS first; IF @p = 1 SELECT 5 AS z FROM STRING_SPLIT(N'a', N','); SELECT 2 AS second", null, 120).Outcome.Expected();
        var at = InKind(kind, "", "SELECT 1 AS first; SELECT 5 AS z FROM STRING_SPLIT(N'a', N','); SELECT 2 AS second", null, 130).Outcome.Expected();

        Assert.Empty(always.Unknowns);
        Assert.Empty(IrNavigation.Results(always));
        Assert.Empty(IrNavigation.Results(guarded));
        Assert.Equal(2, IrNavigation.Results(maybe).Count);
        Assert.Equal(3, IrNavigation.Results(at).Count);
    }

    [Theory]
    [InlineData("STRING_SPLIT(w.vm, ',')", 130)]
    [InlineData("OPENJSON(w.vm)", 130)]
    [InlineData("GENERATE_SERIES(1, 5)", 160)]
    [InlineData("REGEXP_MATCHES('a', 'a')", 170)]
    [InlineData("REGEXP_SPLIT_TO_TABLE('a', 'a')", 170)]
    public void What_is_refused_beside_a_rowset_function_is_warned_of_from_the_level_that_has_it(string call, int from)
    {
        // Observed: What_refuses_a_statement_that_reads_a_rowset_function_the_level_has_is_said.
        List<Diagnostic> At(int? level, string more = "") =>
            Refusals(InKind("procedure", "", $"SELECT ABS(w.x) AS z FROM dbo.w AS w CROSS APPLY {call} AS q{more}", "Latin1_General_100_CI_AS", level, Typed).Outcome);

        Assert.Contains("(error 206)", Assert.Single(At(from)).Message, StringComparison.Ordinal);
        Assert.Single(At(170));
        Assert.Empty(At(from - 10));

        // Without a declared level the function may not be there, and beside a table that isn't there the statement is put off at every level.
        Assert.Empty(At(null));
        Assert.Empty(At(170, " CROSS JOIN dbo.nowhere AS o"));
    }

    private static TheoryData<string, string, int, string> RowsetsCrossed()
    {
        var data = new TheoryData<string, string, int, string>();
        foreach (var kind in new[] { "view", "inline" })
        {
            foreach (var (query, from, name) in RowsetQueries)
                data.Add(kind, query, from, name);
        }

        return data;
    }
}

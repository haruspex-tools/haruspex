using Haruspex.Cli;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

// What a module is refused for because of two names, where one is another spelling of the other: it is refused only where they surely are one name, or surely are two
// (observed: NameCollationObservationTests; docs/decisions/0248).
public partial class RefusedObjectTests
{
    private const string Latin1 = "Latin1_General_100_CI_AS";
    private const string AccentInsensitive = "Latin1_General_100_CI_AI";
    private const string CaseSensitive = "Latin1_General_100_CS_AS";

    /// <summary>A name in ORDER BY is the select list's before a table's, so a query sorted by one that may be is refused for nothing the table's column would be.</summary>
    [Theory]
    [InlineData(AccentInsensitive, "cafe", "[café]", false)]
    [InlineData(null, "cafe", "[café]", false)]
    [InlineData(Latin1, "CAFE", "cafe", false)]
    [InlineData(null, "CAFE", "cafe", false)]
    [InlineData(CaseSensitive, "CAFE", "cafe", true)]
    [InlineData(CaseSensitive, "other", "cafe", true)]
    [InlineData(Latin1, "other", "cafe", true)]
    public void A_query_is_refused_for_the_column_it_sorts_by_only_where_that_surely_is_not_one_it_selects(string? collation, string alias, string by, bool refused)
    {
        const string T = "CREATE TABLE dbo.t (cafe int NOT NULL, j int NOT NULL);";
        (string Sql, string Error)[] queries =
        [
            ($"SELECT MAX(j) AS {alias} FROM dbo.t GROUP BY j ORDER BY {by}", "8127"),
            ($"SELECT DISTINCT j AS {alias} FROM dbo.t ORDER BY {by}", "145"),
        ];
        foreach (var (sql, error) in queries)
        {
            var said = RefusalsOf(collation, T, $"CREATE PROCEDURE dbo.p AS {sql};");
            if (refused)
                Assert.Contains($"(error {error})", Assert.Single(said), StringComparison.Ordinal);
            else
                Assert.Empty(said);
        }
    }

    /// <summary>What it sorts by has the type of the column it selects: an <c>int</c> here, where the table's own is <c>xml</c>, which can't be sorted by (305).</summary>
    [Theory]
    [InlineData(AccentInsensitive, "cafe", "[café]", false)]
    [InlineData(Latin1, "CAFE", "cafe", false)]
    [InlineData(null, "CAFE", "cafe", false)]
    [InlineData(CaseSensitive, "CAFE", "cafe", true)]
    public void A_query_sorts_by_the_type_of_the_column_it_selects_where_the_name_may_be_that_one(string? collation, string alias, string by, bool refused) =>
        Assert.Equal(refused ? 1 : 0, RefusalsOf(collation, "CREATE TABLE dbo.t (cafe xml NULL, j int NOT NULL);", $"CREATE PROCEDURE dbo.p AS SELECT j AS {alias} FROM dbo.t ORDER BY {by};").Count);

    /// <summary>The server's collation compares a table variable's columns, and no source says which that is. The table a function returns is refused by the database's too.</summary>
    [Theory]
    [InlineData(AccentInsensitive, "cafe int, [café] int", false, true)]
    [InlineData(Latin1, "cafe int, [café] int", false, false)]
    [InlineData(null, "cafe int, [café] int", false, false)]
    [InlineData(CaseSensitive, "a int, [a ] int", true, true)]
    [InlineData(null, "a int, a int", true, true)]
    public void A_table_variable_is_refused_only_where_every_server_takes_two_of_its_columns_for_one(string? collation, string columns, bool variable, bool returned)
    {
        Assert.Equal(variable ? 1 : 0, RefusalsOf(collation, $"CREATE PROCEDURE dbo.p AS DECLARE @t TABLE ({columns}); SELECT 1 AS v;").Count);
        Assert.Equal(returned ? 1 : 0, RefusalsOf(collation, $"CREATE FUNCTION dbo.f() RETURNS @r TABLE ({columns}) AS BEGIN RETURN END;", "CREATE PROCEDURE dbo.p AS SELECT 1 AS v FROM dbo.f();").Count);
    }

    /// <summary>A write that names two of a table variable's columns names one twice only where they are written alike.</summary>
    [Theory]
    [InlineData("UPDATE @t SET cafe = 1, [café] = 2", 0)]
    [InlineData("INSERT @t (cafe, [café]) VALUES (1, 2)", 0)]
    [InlineData("DELETE @t OUTPUT 1, 2 INTO @t (cafe, [café])", 0)]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS i) AS s ON t.cafe = s.i WHEN MATCHED THEN UPDATE SET cafe = 1, [café] = 2 WHEN NOT MATCHED THEN INSERT (cafe, [café]) VALUES (1, 2)", 0)]
    [InlineData("UPDATE @t SET cafe = 1, [cafe ] = 2", 1)]
    [InlineData("INSERT @t (cafe, cafe) VALUES (1, 2)", 1)]
    public void A_table_variables_column_is_written_twice_only_where_every_server_takes_the_names_for_one(string write, int refusals) =>
        Assert.Equal(refusals, RefusalsOf(AccentInsensitive, $"CREATE PROCEDURE dbo.p AS DECLARE @t TABLE (cafe int, [café] int); {write}; SELECT 1 AS v;").Count);

    /// <summary>An UPDATE of a temporary table ends the call only where it sets a column twice by every server's collation. A procedure whose every call ends so is given no results.</summary>
    [Theory]
    [InlineData("[café]", 2)]
    [InlineData("[cafe ]", 0)]
    public void A_temporary_tables_column_is_set_twice_only_where_every_server_takes_the_names_for_one(string second, int results)
    {
        var document = InferProcedure.InferUnder(AccentInsensitive, "dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p AS CREATE TABLE #t (cafe int, [café] int); SELECT 1 AS v; UPDATE #t SET cafe = 1, {second} = 2; SELECT 2 AS w;"));

        Assert.Equal(results, Results(document, "dbo.p").Count);
    }

    private static List<string> RefusalsOf(string? collation, params string[] scripts)
    {
        using var dir = new TempDirectory();
        foreach (var (i, script) in scripts.Index())
            dir.File($"s{i}.sql", script);
        var project = SqlProject.Load(dir.Path, collation, catalogCollation: CatalogCollations.DatabaseDefault);
        Assert.Empty(project.Diagnostics);
        return [.. Refusals(project.Infer(project.Select([ObjectPattern.Parse("dbo.p")]).Procedures, HaruspexConfig.None("."))).Select(d => d.Message)];
    }
}

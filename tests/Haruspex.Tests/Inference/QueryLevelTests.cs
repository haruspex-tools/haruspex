using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The level a query is optimised at, which its hints may set apart from the database's, and the two rules that follow it. The server's
/// side is <c>FoldingObservationTests.QueryLevel</c> in the differential tests.
/// </summary>
public class QueryLevelTests
{
    // cspell:disable (the server's names for its hints)
    private const string Tables = "CREATE TABLE dbo.crate (id int NOT NULL PRIMARY KEY, code varchar(5) NOT NULL, label varchar(20) NOT NULL);";
    private const string Folds = "JSON_OBJECT('j': CASE WHEN c.id IS NOT NULL THEN JSON_OBJECT('id': c.id) END)";
    private const string Level140 = "OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_140'))";

    /// <summary>What <c>dbo.p</c>'s column <c>v</c> holds under <c>j</c>, or its type: <c>text</c>, a SQL type, or why it is unknown.</summary>
    private static string V(int? level, params string[] modules)
    {
        (string, string)[] files = [("tables.sql", Tables), ("two.sql", "CREATE FUNCTION dbo.two(@x int) RETURNS int AS BEGIN RETURN 2; END"), .. modules.Select((m, i) => ($"m{i}.sql", m))];
        var doc = level is { } known ? InferProcedure.InferAtLevel(known, files) : InferProcedure.Infer("dbo.p", files);
        var type = Field(doc, "v").Type;
        if (type is IrJsonText { Content: { } content })
            type = Fields(doc, content).Single(f => f.Name == "j").Type;
        return type switch
        {
            IrJsonText => "text",
            IrScalar { Sql: { } sql } => sql,
            _ => string.Join("; ", doc.Unknowns.Select(u => u.Detail)),
        };
    }

    private static string Query(string hint) => $"CREATE PROCEDURE dbo.p AS SELECT {Folds} AS v FROM dbo.crate AS c {hint};";

    [Theory]
    [InlineData(170, "OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_140'))", "the query's hint sets it to 140")]
    [InlineData(170, "OPTION (RECOMPILE, USE HINT('DISABLE_OPTIMIZER_ROWGOAL', N'query_optimizer_compatibility_level_150'))", "the query's hint sets it to 150")]
    [InlineData(170, "OPTION (USE HINT('A_HINT_TO_COME'))", "haruspex doesn't know what the query's hint A_HINT_TO_COME does to it")]
    [InlineData(170, "OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_160', 'A_HINT_TO_COME'))", "A_HINT_TO_COME")]
    [InlineData(170, "OPTION (QUERYTRACEON 9999)", "haruspex doesn't know what the query's hint 9999 does to it")]
    [InlineData(140, "OPTION (USE HINT('DISABLE_OPTIMIZER_ROWGOAL'))", "the project's level is 140")]
    public void Is_not_null_over_json_is_unknown_where_the_level_of_the_query_is_below_160_or_not_known(int level, string hint, string why) =>
        Assert.Contains(why, V(level, Query(hint)), StringComparison.Ordinal);

    [Theory]
    [InlineData(140, "OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_160'))")]
    [InlineData(null, "OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_170'))")]
    [InlineData(170, "OPTION (RECOMPILE, USE HINT('DISABLE_OPTIMIZER_ROWGOAL', 'FORCE_LEGACY_CARDINALITY_ESTIMATION'), QUERYTRACEON 9481)")]
    [InlineData(170, "OPTION (USE HINT('DISABLE_TSQL_SCALAR_UDF_INLINING'))")]
    [InlineData(170, "OPTION (MAXDOP 1)")]
    public void Is_not_null_over_json_is_text_where_the_level_of_the_query_is_160_or_above(int? level, string hint) => Assert.Equal("text", V(level, Query(hint)));

    [Fact]
    public void A_bodys_level_is_not_known_where_a_query_hinted_with_another_level_may_read_it()
    {
        const string View = $"CREATE VIEW dbo.crates AS SELECT {Folds} AS v FROM dbo.crate AS c";
        const string Over = "CREATE VIEW dbo.stack AS SELECT s.v FROM dbo.crates AS s";
        const string Function = $"CREATE FUNCTION dbo.packed() RETURNS TABLE AS RETURN SELECT {Folds} AS v FROM dbo.crate AS c";
        const string Unknown = ", and a query whose hints may set another level reads this";
        Assert.Contains(Unknown, V(170, View, $"CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.crates AS s {Level140};"), StringComparison.Ordinal);
        Assert.Contains(Unknown, V(170, View, Over, $"CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.stack AS s {Level140};"), StringComparison.Ordinal);
        Assert.Contains(Unknown, V(170, View, "CREATE SYNONYM dbo.boxes FOR dbo.crates;", $"CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.boxes AS s {Level140};"), StringComparison.Ordinal);
        Assert.Contains(Unknown, V(170, Function, $"CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.packed() AS s {Level140};"), StringComparison.Ordinal);

        Assert.Contains(Unknown, V(170, View, $"CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.[crates ] AS s {Level140};"), StringComparison.Ordinal);
        Assert.Contains(Unknown, V(170, View, "CREATE SYNONYM dbo.boxes FOR dbo.[crates ];", $"CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.[boxes ] AS s {Level140};"), StringComparison.Ordinal);

        // The body is read once, so another procedure's hint counts too.
        const string Plain = "CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.crates AS s;";
        Assert.Contains(Unknown, V(170, View, Plain, $"CREATE PROCEDURE dbo.q AS SELECT s.v FROM dbo.crates AS s {Level140};"), StringComparison.Ordinal);

        // Not a hint on a query that doesn't read it, nor one that names the database's own level.
        Assert.Equal("text", V(170, View, Plain, $"CREATE PROCEDURE dbo.q AS SELECT c.id FROM dbo.crate AS c {Level140};"));
        Assert.Equal("text", V(170, View, "CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.crates AS s OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_170'));"));
    }

    [Theory]
    [InlineData(170, "", false)]
    [InlineData(140, "", true)]
    [InlineData(null, "", false)]
    [InlineData(170, "OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_140'))", true)]
    [InlineData(140, "OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_150'))", false)]
    [InlineData(170, "OPTION (USE HINT('DISABLE_TSQL_SCALAR_UDF_INLINING'))", true)]
    [InlineData(140, "OPTION (USE HINT('A_HINT_TO_COME'))", false)]
    [InlineData(140, "OPTION (QUERYTRACEON 9999)", false)]
    public void A_function_is_inlined_by_the_level_of_the_query_that_calls_it(int? level, string hint, bool typed)
    {
        var type = V(level, $"CREATE PROCEDURE dbo.p AS SELECT CASE WHEN dbo.two(c.id) = 2 THEN c.code ELSE c.label END AS v FROM dbo.crate AS c {hint};");
        Assert.Equal(typed, type == "varchar(20)");
    }

    [Fact]
    public void A_function_a_view_calls_is_inlined_by_the_databases_level_whoever_reads_the_view()
    {
        const string View = "CREATE VIEW dbo.crates AS SELECT CASE WHEN dbo.two(c.id) = 2 THEN c.code ELSE c.label END AS v FROM dbo.crate AS c";
        Assert.StartsWith("CASE WHEN", V(170, View, $"CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.crates AS s {Level140};"), StringComparison.Ordinal);
        Assert.Equal("varchar(20)", V(140, View, "CREATE PROCEDURE dbo.p AS SELECT s.v FROM dbo.crates AS s OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_170'));"));
    }

    // cspell:enable
}

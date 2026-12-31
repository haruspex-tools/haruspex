using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Semantics;

/// <summary>How deep a project's objects go in each other (docs/decisions/0274-sql-that-is-too-deep-is-an-error.md): one that is missed would overflow the stack.</summary>
public class ObjectChainsTests
{
    private static (string[] Objects, int Levels)? Past(int most, params string[] scripts)
    {
        var chain = ObjectChains.Find(SchemaFactsTests.Model(string.Join("\nGO\n", scripts)), most);
        return chain is null ? null : ([.. chain.Objects.Select(o => o.Name.ToString())], chain.Levels);
    }

    /// <summary>The names in a chain past a limit that anything passes, which is the deepest there is.</summary>
    private static string[] Deepest(params string[] scripts) => Past(0, scripts)?.Objects ?? [];

    [Fact]
    public void A_view_is_as_deep_as_the_views_it_reads_and_its_own_text()
    {
        string[] scripts = ["CREATE TABLE dbo.t (x int)", "CREATE VIEW dbo.a AS SELECT x + 1 + 1 AS x FROM dbo.t", "CREATE VIEW dbo.b AS SELECT x FROM dbo.a", "CREATE VIEW dbo.c AS SELECT (x) AS x FROM b"];

        // The table, a, b and c, and two operators and a bracket.
        var levels = (4 * ObjectChains.ForEach) + 2 + 1;
        var (objects, found) = Past(levels - 1, scripts)!.Value;
        Assert.Equal(["dbo.c", "dbo.b", "dbo.a", "dbo.t"], objects);
        Assert.Equal(levels, found);
        Assert.Null(Past(levels, scripts));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.a AS SELECT 1 AS x", "CREATE PROCEDURE dbo.b AS EXEC dbo.a")]
    [InlineData("CREATE PROCEDURE dbo.a AS SELECT 1 AS x", "CREATE PROCEDURE dbo.b AS DECLARE @t TABLE (x int); INSERT INTO @t EXEC a")]
    [InlineData("CREATE FUNCTION dbo.a() RETURNS int AS BEGIN RETURN 1 END", "CREATE PROCEDURE dbo.b AS SELECT dbo.a() AS x")]
    [InlineData("CREATE FUNCTION dbo.a() RETURNS TABLE AS RETURN SELECT 1 AS x", "CREATE PROCEDURE dbo.b AS SELECT x FROM dbo.a()")]
    [InlineData("CREATE FUNCTION dbo.a() RETURNS @t TABLE (x int) AS BEGIN RETURN END", "CREATE FUNCTION dbo.b() RETURNS @t TABLE (x int) AS BEGIN INSERT INTO @t SELECT x FROM dbo.a(); RETURN END")]
    [InlineData("CREATE FUNCTION dbo.a() RETURNS int AS BEGIN RETURN 1 END", "CREATE TABLE dbo.b (x AS dbo.a())")]
    [InlineData("CREATE FUNCTION dbo.a() RETURNS int AS BEGIN RETURN 1 END", "CREATE TABLE dbo.b (x int CHECK (x > dbo.a()))")]
    public void What_an_object_names_is_in_its_chain(string used, string user) => Assert.Equal(["dbo.b", "dbo.a"], Deepest(used, user));

    [Fact]
    public void A_bare_call_of_a_built_in_rowset_function_joins_two_chains_wherever_it_may_be_the_project_s()
    {
        // Each half is under the limit: the function with what it reads, and what reads the caller.
        string[] below = ["CREATE VIEW dbo.a AS SELECT 1 AS x", "CREATE VIEW dbo.b AS SELECT x FROM dbo.a", "CREATE FUNCTION dbo.string_split(@s nvarchar(9), @d nchar(1)) RETURNS TABLE AS RETURN SELECT x FROM dbo.b"];
        string[] above = ["CREATE VIEW dbo.c AS SELECT x FROM string_split(N'a', N',')", "CREATE VIEW dbo.d AS SELECT x FROM dbo.c"];
        const int Most = 4 * ObjectChains.ForEach;

        static ObjectChain? At(int? level, params string[] scripts) => ObjectChains.Find(SchemaFactsTests.Model(string.Join("\nGO\n", scripts)).WithDeclaredLevel(level), Most);

        Assert.Null(At(null, below));
        Assert.Null(At(null, above));
        foreach (var level in new int?[] { null, 120 })
            Assert.Equal(["dbo.d", "dbo.c", "dbo.string_split", "dbo.b", "dbo.a"], At(level, [.. below, .. above])!.Objects.Select(o => o.Name.ToString()));

        // From the level that has it, the call is SQL Server's own function's, which is no object of the project.
        Assert.Null(At(130, [.. below, .. above]));
    }

    [Fact]
    public void A_write_reaches_the_table_s_triggers() =>
        Assert.Equal(
            ["dbo.p", "dbo.t", "dbo.r", "dbo.u"],
            Deepest("CREATE TABLE dbo.t (x int)", "CREATE TABLE dbo.u (x int)", "CREATE TRIGGER dbo.r ON dbo.t AFTER UPDATE AS DELETE FROM dbo.u", "CREATE PROCEDURE dbo.p AS UPDATE dbo.t SET x = 1"));

    [Fact]
    public void A_synonym_is_what_it_stands_for() =>
        Assert.Equal(["dbo.v", "dbo.s", "dbo.t"], Deepest("CREATE TABLE dbo.t (x int)", "CREATE SYNONYM dbo.s FOR dbo.t", "CREATE VIEW dbo.v AS SELECT x FROM dbo.s"));

    [Fact]
    public void Objects_that_reach_each_other_count_as_all_of_them()
    {
        var (objects, levels) = Past(0, "CREATE PROCEDURE dbo.a AS EXEC dbo.b", "CREATE PROCEDURE dbo.b AS EXEC dbo.c; EXEC dbo.a", "CREATE PROCEDURE dbo.c AS EXEC dbo.a; EXEC dbo.d", "CREATE PROCEDURE dbo.d AS EXEC dbo.d", "CREATE PROCEDURE dbo.e AS EXEC dbo.c")!.Value;

        Assert.Equal(["dbo.a", "dbo.b", "dbo.c", "dbo.d", "dbo.e"], objects.Order(StringComparer.Ordinal));
        Assert.Equal(("dbo.e", "dbo.d"), (objects[0], objects[^1]));
        Assert.Equal(5 * ObjectChains.ForEach, levels);
    }

    [Fact]
    public void Of_two_chains_the_deeper_is_found_whatever_their_order() =>
        Assert.Equal(
            ["dbo.z", "dbo.b"],
            Deepest("CREATE VIEW dbo.a AS SELECT 1 AS x", "CREATE VIEW dbo.b AS SELECT ((((1)))) AS x", "CREATE VIEW dbo.c AS SELECT 1 AS x", "CREATE VIEW dbo.z AS SELECT a.x FROM dbo.a, dbo.b, dbo.c"));

    [Fact]
    public void A_project_without_an_object_has_no_chain() => Assert.Empty(Deepest("PRINT 'nothing';"));

    [Fact]
    public void A_long_chain_is_named_by_its_ends()
    {
        var chain = ObjectChains.Find(SchemaFactsTests.Model(string.Join("\nGO\n", Enumerable.Range(0, 9).Select(i => i == 0 ? "CREATE VIEW dbo.v0 AS SELECT 1 AS x" : $"CREATE VIEW dbo.v{i} AS SELECT x FROM dbo.v{i - 1}"))), 0);

        Assert.StartsWith("These objects use each other in too deep a chain: dbo.v8, which uses dbo.v7, which uses dbo.v6, and so on to dbo.v0, 9 objects in all. Their SQL is 18 levels deep added up, and haruspex reads 25000. That is a limit of haruspex's own", chain!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_short_chain_is_named_whole() =>
        Assert.Contains(
            ": dbo.b, which uses dbo.a. ",
            ObjectChains.Find(SchemaFactsTests.Model("CREATE VIEW dbo.a AS SELECT 1 AS x\nGO\nCREATE VIEW dbo.b AS SELECT x FROM dbo.a"), 0)!.Message,
            StringComparison.Ordinal);
}

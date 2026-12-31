using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// What SQL Server refuses at CREATE for a variable set beside a column it can't hold, a column set twice and a variable set beside a
// column in a MERGE, in every kind of module that can hold them and in a batch; the order it reports them in beside a derived
// table's; and when it waits until the statement runs instead. The errors and the order of HAR2109 for them
// (RefusedObjectTests.Assignments).
public partial class RefusedObjectObservationTests
{
    /// <summary>Each kind of module that can write a table variable, and a batch.</summary>
    public static TheoryData<string> WritingKinds { get; } = ["multi", "scalar", "procedure", "trigger", "batch"];

    /// <summary>Each body over a table variable, and what every kind gives at 160 and 170.</summary>
    private static readonly (string Body, string Outcome)[] TableVariableBodies =
    [
        ("DECLARE @t TABLE (n int NOT NULL); DECLARE @v decimal(5,2); UPDATE @t SET @v = n += 1", "! 425"),
        ("DECLARE @t TABLE (s nvarchar(10) NULL); DECLARE @v nvarchar(5); UPDATE @t SET @v = s = s", "! 426"),
        ("DECLARE @t TABLE (d decimal(9,2) NULL); DECLARE @v decimal(5,2); UPDATE @t SET @v = d = d", "! 4187"),
        ("DECLARE @t TABLE (s nvarchar(5) COLLATE Latin1_General_100_CS_AS NULL); DECLARE @v nvarchar(5); UPDATE @t SET @v = s = s", "! 549"),
        ("DECLARE @t TABLE (n int NULL); UPDATE @t SET n = 1, n = 2", "! 264"),
        ("DECLARE @t TABLE (k int NULL, n int NULL); DECLARE @v int; MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET @v = n = 1;", "! 10723"),
        ("DECLARE @t TABLE (c nvarchar(max) NULL); DECLARE @v json; UPDATE @t SET @v = c = NULL", "! 425"),
        ("DECLARE @t TABLE (c json NULL); DECLARE @v vector(3); UPDATE @t SET @v = c = NULL", "! 425"),
        ("DECLARE @t TABLE (c vector(4) NULL); DECLARE @v vector(3); UPDATE @t SET @v = c = NULL", "! 42204"),
        ("DECLARE @t TABLE (c geometry NULL); DECLARE @v geography; UPDATE @t SET @v = c = NULL", "! 425"),
        ("DECLARE @t TABLE (c int NULL); DECLARE @v sql_variant; UPDATE @t SET @v = c = NULL", "! 425"),
        ("DECLARE @t TABLE (n int NOT NULL); DECLARE @v int; UPDATE @t SET @v = n += 1", ""),
        ("DECLARE @t TABLE (c vector(3) NULL); DECLARE @v vector(3); UPDATE @t SET @v = c = NULL", ""),
        ("DECLARE @t TABLE (c json NULL); DECLARE @v json; UPDATE @t SET @v = c = NULL", ""),
        ("DECLARE @t TABLE (c geometry NULL); DECLARE @v geometry; UPDATE @t SET @v = c = NULL", ""),
        ("DECLARE @t TABLE (n int NULL); UPDATE @t SET n = 1", ""),
    ];

    [Theory]
    [MemberData(nameof(WritingKinds))]
    public async Task A_variable_set_beside_a_table_variable_s_column_it_can_not_hold_or_a_column_set_twice_is_refused_at_create(string kind)
    {
        await Server.RequireAsync();
        foreach (var level in Server.Levels(160, 170))
            Assert.Equal([.. TableVariableBodies.Select(b => $"{b.Body}: {Server.OrRefused(b.Body, b.Outcome, "! ")}")], await EachBodyCreated(level, kind, TableVariableBodies.Select(b => b.Body)));
    }

    [Theory]
    // A permanent table's names are resolved at CREATE: refused there. A MERGE's 10723 is refused at CREATE over a temporary table too.
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1", "! 425")]
    [InlineData("UPDATE dbo.item SET qty = 1, qty = 2", "! 264")]
    [InlineData("CREATE TABLE #m (k int NULL, n int NULL); DECLARE @v int; MERGE #m AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET @v = n = 1;", "! 10723")]
    public async Task A_variable_set_beside_a_permanent_table_s_column_it_can_not_hold_is_refused_at_create(string body, string outcome)
    {
        foreach (var kind in new[] { "procedure", "trigger", "batch" })
            Assert.Equal([$"{body}: {outcome}"], await EachBodyCreated(await Server.TopLevelAsync(), kind, [body]));
    }

    [Theory]
    // The order: a statement's FROM and WHERE before its SET, statements in order; a variable a SET clause can't hold before a column
    // set twice, wherever the two stand, in an UPDATE; in a MERGE, a column set twice after its USING and before what its SET's
    // values hold; and a MERGE's variable before anything that is bound, its USING's derived table and an earlier statement's
    // included.
    [InlineData("DECLARE @v decimal(5,2); UPDATE i SET @v = qty += 1 FROM dbo.item AS i CROSS JOIN (SELECT 1) AS d", "! 8155")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1 WHERE EXISTS (SELECT * FROM (SELECT 1) AS d)", "! 8155")]
    [InlineData("UPDATE dbo.item SET qty = (SELECT COUNT(*) FROM (SELECT 1) AS d), qty = 2", "! 8155")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1; SELECT 5 AS z FROM (SELECT 1) AS d", "! 425")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d; DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1", "! 8155")]
    [InlineData("DECLARE @v int; MERGE dbo.item AS t USING (SELECT 1) AS s ON t.id = 1 WHEN MATCHED THEN UPDATE SET @v = qty = 1;", "! 10723")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d; DECLARE @v int; MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET @v = qty = 1;", "! 10723")]
    [InlineData("MERGE dbo.item AS t USING (SELECT 1) AS s ON t.id = 1 WHEN MATCHED THEN UPDATE SET qty = 1, qty = 2;", "! 8155")]
    [InlineData("MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET qty = (SELECT COUNT(*) FROM (SELECT 1) AS d), qty = 2;", "! 264")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1, qty = 2", "! 425")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET qty = 2, @v = qty += 1", "! 425")]
    public async Task Where_an_assignment_and_a_derived_table_are_refused_the_server_reports_one_first(string body, string outcome) =>
        Assert.Equal([$"{body}: {outcome}"], await EachBodyCreated(await Server.TopLevelAsync(), "procedure", [body]));

    [Theory]
    // A missing table the UPDATE reads first defers the statement: created, and the call fails there. One elsewhere doesn't.
    [InlineData("DECLARE @v decimal(5,2); UPDATE i SET @v = qty += 1 FROM dbo.item AS i JOIN dbo.nowhere AS n ON n.id = i.id", "run ! 208")]
    [InlineData("UPDATE i SET qty = 1, qty = 2 FROM dbo.item AS i JOIN dbo.nowhere AS n ON n.id = i.id", "run ! 208")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1 WHERE EXISTS (SELECT 1 FROM dbo.nowhere)", "run ! 208")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1; SELECT a FROM dbo.nowhere", "! 425")]
    public async Task An_assignment_after_a_missing_table_is_refused_for_that_or_fails_when_it_runs(string body, string outcome) =>
        Assert.Equal([$"{body}: {outcome}"], await EachBodyCreated(await Server.TopLevelAsync(), "procedure", [body]));

    /// <summary>Each refused write that calls no function, over what <see cref="WrittenTo"/> declares, and its error.</summary>
    private static readonly (string Write, string Error)[] BesideAFunction =
    [
        ("UPDATE @t SET a = 1, a = 2", "264"),
        ("INSERT INTO @t (a, a) VALUES (1, 2)", "264"),
        ("DELETE dbo.item OUTPUT deleted.id, 1 INTO @t (a, a)", "264"),
        ("MERGE @t AS t USING (SELECT 1 AS k) AS s ON s.k = t.a WHEN MATCHED THEN UPDATE SET a = 1, a = 2;", "264"),
        ("UPDATE @t SET @i = a = 5", "425"),
        ("UPDATE @t SET @s = c = NULL", "426"),
        ("UPDATE @t SET @d = n = NULL", "4187"),
        ("UPDATE @t SET @o = b = NULL", "549"),
        ("UPDATE @t SET @w = v = NULL", "42204"),
        ("UPDATE dbo.item SET @i = qty = 5", "425"),
    ];

    private const string WrittenTo = "DECLARE @i tinyint, @s varchar(5), @d decimal(5,2), @o varchar(10), @w vector(4), @r int; DECLARE @t TABLE (a int, c varchar(10), n decimal(9,2), v vector(3), b varchar(10) COLLATE Latin1_General_BIN2); ";

    [Theory]
    [InlineData("procedure")]
    [InlineData("trigger")]
    [InlineData("batch")]
    public async Task A_refused_assignment_is_refused_whether_or_not_a_function_another_statement_calls_is_there(string kind)
    {
        await Server.RequireAsync();
        var cases = BesideAFunction.Where(b => Server.Has(ServerFeature.VectorType) || b.Error != "42204").SelectMany(b => new[] { $"SET @r = dbo.gone(1); {b.Write}", $"{b.Write}; SET @r = dbo.gone(1)", $"IF dbo.gone(1) = 1 {b.Write}" }.Select(body => (Body: Server.WithTypesItHas(WrittenTo) + body, b.Error))).ToList();
        foreach (var level in Server.Levels(160, 170))
            Assert.Equal([.. cases.Select(c => $"{c.Body}: ! {c.Error}")], await EachBodyCreated(level, kind, cases.Select(c => c.Body)));
    }

    [Theory]
    // In its own statement a missing function has the statement wait; in a table variable's declaration it refuses that (4105).
    [InlineData("UPDATE @t SET a = dbo.gone(1), a = 2", "run ! 4121")]
    [InlineData("UPDATE @t SET a = 1, a = 2 WHERE a = dbo.gone(1)", "run ! 4121")]
    [InlineData("DECLARE @u TABLE (a int DEFAULT dbo.gone(1)); UPDATE @u SET a = 1, a = 2", "! 4105")]
    public async Task A_missing_function_a_refused_assignment_or_its_table_calls_comes_first(string body, string outcome)
    {
        await Server.RequireAsync();
        var whole = Server.WithTypesItHas(WrittenTo) + body;
        Assert.Equal([$"{whole}: {outcome}"], await EachBodyCreated(await Server.TopLevelAsync(), "procedure", [whole]));
    }

    /// <summary>Calls of <c>dbo.takes</c>, which takes one <c>int</c>, that the server refuses, and the error.</summary>
    private static readonly (string Call, string Error)[] WrongCalls = [("dbo.takes(1, 2)", "8144"), ("dbo.takes()", "313"), ("dbo.takes(@x)", "206")];

    [Fact]
    public async Task A_wrong_call_in_a_cte_or_a_merge_before_a_refused_assignment_is_the_only_error_given()
    {
        await using var scratch = await Server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.kept (id int);", TestContext.Current.CancellationToken);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.takes(@i int) RETURNS int AS BEGIN RETURN @i END", TestContext.Current.CancellationToken);
        const string Write = "UPDATE @t SET a = 1, a = 2";
        foreach (var (call, error) in WrongCalls)
        {
            foreach (var before in new[] { $"WITH e AS (SELECT {call} AS z) SELECT z FROM e", $"WITH e AS (SELECT {call} AS z) DELETE dbo.kept FROM e", $"MERGE dbo.kept AS t USING (SELECT {call} AS k) AS s ON s.k = t.id WHEN MATCHED THEN DELETE", $"MERGE dbo.kept AS t USING (SELECT 1 AS k) AS s ON s.k = t.id WHEN MATCHED THEN UPDATE SET id = {call}" })
            {
                Assert.Equal((before, error), (before, await Errors($"{before}; {Write};")));
                Assert.Equal((before, $"264 {error}"), (before, await Errors($"{Write}; {before};")));
            }

            foreach (var before in new[] { $"SELECT {call} AS y", $"SET @r = {call}", $"IF {call} = 1 SET @r = 1", $"WITH e AS (SELECT 1 AS z) SELECT z, {call} AS y FROM e" })
                Assert.Equal((before, $"{error} 264"), (before, await Errors($"{before}; {Write};")));
        }

        async Task<string> Errors(string body)
        {
            var refused = await Assert.ThrowsAsync<SqlException>(() => scratch.ExecuteAsync($"CREATE PROCEDURE dbo.writes AS DECLARE @r int, @x xml; DECLARE @t TABLE (a int); {body}", TestContext.Current.CancellationToken));
            return string.Join(' ', refused.Errors.Cast<SqlError>().Where(e => e.Class > 10).Select(e => e.Number.ToString(CultureInfo.InvariantCulture)));
        }
    }
}

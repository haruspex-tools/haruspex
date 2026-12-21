namespace Haruspex.DifferentialTests;

// What SQL Server refuses at CREATE for a variable set beside a column it can't hold, a column set twice and a variable set beside a
// column in a MERGE, in every kind of module that can hold them and in a batch; the order it reports them in beside a derived
// table's; and when it waits until the statement runs instead. The errors and the order of HAR2109 for them
// (RefusedObjectTests.Assignments).
public partial class BindingObservationTests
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
        ("DECLARE @t TABLE (n int NOT NULL); DECLARE @v int; UPDATE @t SET @v = n += 1", ""),
        ("DECLARE @t TABLE (n int NULL); UPDATE @t SET n = 1", ""),
    ];

    [Theory]
    [MemberData(nameof(WritingKinds))]
    public async Task A_variable_set_beside_a_table_variable_s_column_it_can_not_hold_or_a_column_set_twice_is_refused_at_create(string kind)
    {
        foreach (var level in new[] { 160, 170 })
            Assert.Equal([.. TableVariableBodies.Select(b => $"{b.Body}: {b.Outcome}")], await EachBodyCreated(level, kind, TableVariableBodies.Select(b => b.Body)));
    }

    [Theory]
    // A permanent table's names are resolved at CREATE: refused there. A MERGE's 10723 is refused at CREATE over a temporary table too.
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1", "! 425")]
    [InlineData("UPDATE dbo.item SET qty = 1, qty = 2", "! 264")]
    [InlineData("CREATE TABLE #m (k int NULL, n int NULL); DECLARE @v int; MERGE #m AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET @v = n = 1;", "! 10723")]
    public async Task A_variable_set_beside_a_permanent_table_s_column_it_can_not_hold_is_refused_at_create(string body, string outcome)
    {
        foreach (var kind in new[] { "procedure", "trigger", "batch" })
            Assert.Equal([$"{body}: {outcome}"], await EachBodyCreated(170, kind, [body]));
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
        Assert.Equal([$"{body}: {outcome}"], await EachBodyCreated(170, "procedure", [body]));

    [Theory]
    // A missing table the UPDATE reads first defers the statement: created, and the call fails there. One elsewhere doesn't.
    [InlineData("DECLARE @v decimal(5,2); UPDATE i SET @v = qty += 1 FROM dbo.item AS i JOIN dbo.nowhere AS n ON n.id = i.id", "run ! 208")]
    [InlineData("UPDATE i SET qty = 1, qty = 2 FROM dbo.item AS i JOIN dbo.nowhere AS n ON n.id = i.id", "run ! 208")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1 WHERE EXISTS (SELECT 1 FROM dbo.nowhere)", "run ! 208")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1; SELECT a FROM dbo.nowhere", "! 425")]
    public async Task An_assignment_after_a_missing_table_is_refused_for_that_or_fails_when_it_runs(string body, string outcome) =>
        Assert.Equal([$"{body}: {outcome}"], await EachBodyCreated(170, "procedure", [body]));

    /// <summary>
    /// What creating each of <paramref name="bodies"/> as a <paramref name="kind"/> (a view's or inline function's query for those) gives, in one database at
    /// <paramref name="level"/>, as <see cref="EachCreated"/> gives it of a query.
    /// </summary>
    private async Task<List<string>> EachBodyCreated(int level, string kind, IEnumerable<string> bodies)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, label nvarchar(10) NULL, qty int NOT NULL); INSERT INTO dbo.item VALUES (7, N'seven', 9); CREATE TABLE dbo.audit (id int NOT NULL);", token);
        await using var session = await scratch.SessionAsync(token);
        var outcomes = new List<string>();
        var i = 0;
        foreach (var body in bodies)
        {
            var name = $"dbo.m{++i}";
            var (create, run) = kind switch
            {
                "view" => ($"CREATE VIEW {name} AS {body};", $"SELECT * FROM {name};"),
                "inline" => ($"CREATE FUNCTION {name}() RETURNS TABLE AS RETURN {body};", $"SELECT * FROM {name}();"),
                "multi" => ($"CREATE FUNCTION {name}() RETURNS @r TABLE (z int) AS BEGIN {body}; RETURN; END;", $"SELECT * FROM {name}();"),
                "scalar" => ($"CREATE FUNCTION {name}() RETURNS int AS BEGIN {body}; RETURN 1; END;", $"SELECT {name}();"),
                "procedure" => ($"CREATE PROCEDURE {name} AS {body};", $"EXEC {name};"),
                "trigger" => ($"CREATE TRIGGER {name} ON dbo.audit AFTER INSERT AS {body};", "INSERT INTO dbo.audit VALUES (1);"),
                _ => (null, $"{body};"),
            };
            var outcome = create is null ? null : await Executed(session, create, token);
            if (outcome is null)
            {
                var ran = await Executed(session, run, token);
                outcome = ran is null ? "" : create is null ? ran : $"run {ran}";
                if (kind == "trigger" && create is not null)
                    _ = await Executed(session, $"DROP TRIGGER {name};", token);
            }

            outcomes.Add($"{body}: {outcome}");
        }

        return outcomes;
    }
}

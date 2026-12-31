using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What an <c>UPDATE</c> sets is read by SQL Server only where its target can take the write. Through any other it creates the module and the call fails for the
/// target, whatever the <c>SET</c> holds, so HAR2109 and HAR2110 say nothing of what is wrong inside it (decisions 0230 and 0234). Each of a list of faults is
/// put in each place of a <c>SET</c> through each kind of target. A warning of a module the server creates fails here, and so does a warning of a kind the
/// decision lists as missed, so that its list stays true.
/// </summary>
public partial class UnreadAssignmentObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, a int NULL, b int NULL);
        GO
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, z int NULL);
        GO
        CREATE TABLE dbo.ver (id int NOT NULL PRIMARY KEY, a int NULL, b int NULL, s datetime2 GENERATED ALWAYS AS ROW START NOT NULL, e datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (s, e)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.ver_history));
        GO
        CREATE TABLE dbo.low (id int NOT NULL PRIMARY KEY CHECK (id < 10), a int NULL, b int NULL);
        GO
        CREATE TABLE dbo.high (id int NOT NULL PRIMARY KEY CHECK (id >= 10), a int NULL, b int NULL);
        GO
        CREATE TABLE dbo.doc (id int NOT NULL PRIMARY KEY, big nvarchar(max) NULL, tags xml NULL, a int NULL);
        GO
        CREATE VIEW dbo.doc_plain AS SELECT id, big, tags, a FROM dbo.doc;
        GO
        CREATE VIEW dbo.doc_checked AS SELECT TOP (5) id, big, tags, a FROM dbo.doc ORDER BY id WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.plain AS SELECT id, a, b FROM dbo.k;
        GO
        CREATE VIEW dbo.topped AS SELECT TOP (5) id, a, b FROM dbo.k ORDER BY id;
        GO
        CREATE VIEW dbo.paged AS SELECT id, a, b FROM dbo.k ORDER BY id OFFSET 0 ROWS;
        GO
        CREATE VIEW dbo.joined AS SELECT k.a, k.b, o.z FROM dbo.k AS k JOIN dbo.o AS o ON o.id = k.id;
        GO
        CREATE VIEW dbo.checked AS SELECT a, b FROM dbo.k WHERE a > 0 WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.checked_top AS SELECT TOP (5) id, a, b FROM dbo.k ORDER BY id WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.checked_page AS SELECT id, a, b FROM dbo.k ORDER BY id OFFSET 0 ROWS WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.checked_over_top AS SELECT id, a, b FROM dbo.topped WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.over_checked_top AS SELECT id, a, b FROM dbo.checked_over_top;
        GO
        CREATE VIEW dbo.checked_beside_top AS SELECT id, a, b FROM dbo.k WHERE id IN (SELECT t.id FROM dbo.topped AS t) WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.top_over_checked AS SELECT TOP (5) a, b FROM dbo.checked ORDER BY a;
        GO
        CREATE VIEW dbo.beside AS SELECT b, a + 1 AS e FROM dbo.k;
        GO
        CREATE VIEW dbo.once AS SELECT DISTINCT a, b FROM dbo.k;
        GO
        CREATE VIEW dbo.over_once AS SELECT a, b FROM dbo.once;
        GO
        CREATE VIEW dbo.grouped AS SELECT a, b FROM dbo.k GROUP BY a, b;
        GO
        CREATE VIEW dbo.totalled AS SELECT MAX(a) AS a, MAX(b) AS b FROM dbo.k;
        GO
        CREATE VIEW dbo.united AS SELECT a, b FROM dbo.k UNION SELECT a, b FROM dbo.low;
        GO
        CREATE VIEW dbo.excepted AS SELECT a, b FROM dbo.k EXCEPT SELECT a, b FROM dbo.low;
        GO
        CREATE VIEW dbo.history AS SELECT a, b FROM dbo.ver FOR SYSTEM_TIME ALL;
        GO
        CREATE VIEW dbo.listed AS SELECT v.a, v.b FROM (VALUES (1, 2)) AS v (a, b);
        GO
        CREATE VIEW dbo.stacked AS SELECT a, b FROM dbo.k UNION ALL SELECT a, b FROM dbo.ver;
        GO
        CREATE VIEW dbo.parts AS SELECT id, a, b FROM dbo.low UNION ALL SELECT id, a, b FROM dbo.high;
        GO
        CREATE VIEW dbo.once_instead AS SELECT DISTINCT a, b FROM dbo.k;
        GO
        CREATE TRIGGER dbo.once_instead_update ON dbo.once_instead INSTEAD OF UPDATE AS RETURN;
        GO
        CREATE FUNCTION dbo.plain_of() RETURNS TABLE AS RETURN SELECT a, b FROM dbo.k;
        GO
        CREATE FUNCTION dbo.once_of() RETURNS TABLE AS RETURN SELECT DISTINCT a, b FROM dbo.k;
        GO
        CREATE SYNONYM dbo.to_table FOR dbo.k;
        GO
        CREATE SYNONYM dbo.to_once FOR dbo.once;
        """;

    /// <summary>What the server does with a fault in a <c>SET</c>, and what haruspex says of it.</summary>
    public enum Outcome
    {
        /// <summary>The server refuses the module for the fault, and haruspex warns of it.</summary>
        Refused,

        /// <summary>The server creates the module, the call fails for the target, and haruspex says nothing.</summary>
        Unread,

        /// <summary>The server refuses the module for the target, and haruspex says nothing.</summary>
        RefusedForTheTarget,

        /// <summary>The server refuses the module for the fault, and haruspex says nothing: what the decisions list as missed.</summary>
        Missed,

        /// <summary>The server creates the module, and the call fails for the fault. haruspex warns of a column it can't find, and of nothing else.</summary>
        AsItRuns,

        /// <summary>The server creates the module, and the call fails for the fault. haruspex says nothing: missed too.</summary>
        MissedAsItRuns,
    }

    /// <summary>Each target, <c>{0}</c> its <c>SET</c>, the column set, and the outcome of a fault in a column's value, a variable's, and a variable's beside a plain column.</summary>
    private static readonly (string Update, string Column, Outcome Value, Outcome Variable, Outcome Beside)[] Targets =
    [
        .. new[]
        {
            "UPDATE dbo.k SET {0}", "UPDATE t SET {0} FROM dbo.k AS t", "UPDATE dbo.ver SET {0}", "DECLARE @t TABLE (id int, a int, b int); UPDATE @t SET {0}",
            "UPDATE dbo.plain SET {0}", "UPDATE t SET {0} FROM dbo.plain AS t JOIN dbo.o AS o ON o.id = t.id", "UPDATE dbo.topped SET {0}", "UPDATE dbo.paged SET {0}", "UPDATE dbo.joined SET {0}",
            "UPDATE dbo.checked SET {0}", "UPDATE dbo.top_over_checked SET {0}", "WITH q AS (SELECT a, b FROM dbo.plain_of()) UPDATE q SET {0}", "WITH q AS (SELECT a, b FROM dbo.plain) UPDATE q SET {0}", "WITH #z AS (SELECT a, b FROM dbo.k) UPDATE #z SET {0}", "UPDATE q SET {0} FROM (SELECT a, b FROM dbo.k) AS q",
        }.Select(t => (t, "a", Outcome.Refused, Outcome.Refused, Outcome.Refused)),
        ("UPDATE dbo.beside SET {0}", "e", Outcome.Unread, Outcome.Refused, Outcome.Refused),
        ("WITH q AS (SELECT b, a + 1 AS e FROM dbo.k) UPDATE q SET {0}", "e", Outcome.Unread, Outcome.Refused, Outcome.Refused),
        .. new[]
        {
            "UPDATE dbo.once SET {0}", "UPDATE t SET {0} FROM dbo.once AS t JOIN dbo.o AS o ON o.id = t.a", "UPDATE dbo.over_once SET {0}", "UPDATE dbo.grouped SET {0}", "UPDATE dbo.totalled SET {0}",
            "UPDATE dbo.united SET {0}", "UPDATE dbo.excepted SET {0}", "UPDATE dbo.history SET {0}", "UPDATE dbo.listed SET {0}", "UPDATE t SET {0} FROM dbo.once_of() AS t",
            "WITH q AS (SELECT DISTINCT a, b FROM dbo.k) UPDATE q SET {0}", "WITH q AS (SELECT a, b FROM dbo.k UNION ALL SELECT a, b FROM dbo.ver) UPDATE q SET {0}",
            "UPDATE dbo.checked_top SET {0}", "UPDATE dbo.checked_page SET {0}", "UPDATE t SET {0} FROM dbo.checked_over_top AS t", "UPDATE dbo.over_checked_top SET {0}", "UPDATE dbo.checked_beside_top SET {0}",
            // A CTE named as a temporary table is, whether or not there is one.
            "WITH #z AS (SELECT DISTINCT a, b FROM dbo.k) UPDATE #z SET {0}", "CREATE TABLE #z (a int, b int); WITH #z AS (SELECT DISTINCT a, b FROM dbo.k) UPDATE t SET {0} FROM #z AS t",
            // What it stands for can't take the write, or may not.
            "UPDATE dbo.to_once SET {0}", "UPDATE dbo.nowhere SET {0}", "CREATE TABLE #z (a int, b int); WITH q AS (SELECT DISTINCT a, b FROM #z) UPDATE q SET {0}",
        }.Select(t => (t, "a", Outcome.Unread, Outcome.Unread, Outcome.Unread)),
        .. new[] { "UPDATE q SET {0} FROM (SELECT DISTINCT a, b FROM dbo.k) AS q", "UPDATE q SET {0} FROM (SELECT a, b FROM dbo.k GROUP BY a, b) AS q", "UPDATE t SET {0} FROM dbo.ver FOR SYSTEM_TIME ALL AS t" }
            .Select(t => (t, "a", Outcome.RefusedForTheTarget, Outcome.RefusedForTheTarget, Outcome.RefusedForTheTarget)),
        .. new[] { "UPDATE dbo.stacked SET {0}", "UPDATE dbo.parts SET {0}", "UPDATE dbo.once_instead SET {0}", "UPDATE dbo.to_table SET {0}" }
            .Select(t => (t, "a", Outcome.Missed, Outcome.Missed, Outcome.Missed)),
        .. new[] { "CREATE TABLE #z (a int, b int); UPDATE #z SET {0}", "CREATE TABLE #z (a int, b int); UPDATE t SET {0} FROM #z AS t" }
            .Select(t => (t, "a", Outcome.AsItRuns, Outcome.AsItRuns, Outcome.AsItRuns)),
        .. new[]
        {
            "CREATE TABLE #z (a int, b int); WITH q AS (SELECT a, b FROM #z) UPDATE q SET {0}", "CREATE TABLE #z (a int, b int); UPDATE q SET {0} FROM (SELECT a, b FROM #z) AS q",
            "CREATE TABLE ##unread_z (a int, b int); UPDATE ##unread_z SET {0}",
        }.Select(t => (t, "a", Outcome.MissedAsItRuns, Outcome.MissedAsItRuns, Outcome.MissedAsItRuns)),
    ];

    /// <summary>Targets that have no column <c>lacking</c>.</summary>
    private static readonly string[] WithoutTheColumn =
    [
        "UPDATE dbo.plain SET {0}", "UPDATE t SET {0} FROM dbo.plain_of() AS t", "WITH q AS (SELECT a FROM dbo.k) UPDATE q SET {0}", "UPDATE q SET {0} FROM (SELECT a FROM dbo.k) AS q",
    ];

    /// <summary>Each fault, and the error it is refused with wherever the server reads it.</summary>
    private static readonly (string Value, string Error)[] Faults =
    [
        ("nope", "207"),
        ("(SELECT MAX(x.nope) FROM dbo.o AS x)", "207"),
        ("(SELECT MAX(id) FROM dbo.o AS x JOIN dbo.low AS y ON y.a = x.z)", "209"),
        ("(SELECT MAX(x.n) FROM (SELECT 1 + 1) AS x (n, m))", "8159"),
        ("(SELECT 1 FROM (SELECT 1 + 1) AS x)", "8155"),
        ("(SELECT 1 FROM (SELECT 1 AS c, 2 AS c) AS x)", "8156"),
        ("(SELECT x.n FROM (SELECT 1, 2) AS x (n))", "8158"),
        ("(SELECT MAX(x.n) FROM (VALUES (1), (2, 3)) AS x (n))", "10709"),
        ("(SELECT x.id AS [n.m], x.z AS n FROM dbo.o AS x FOR JSON PATH)", "13601"),
        ("(SELECT x.id + 1 FROM dbo.o AS x FOR JSON PATH)", "13605"),
        ("(SELECT 1 AS n FOR JSON AUTO)", "13600"),
        ("(SELECT 1 AS n FOR XML AUTO)", "6800"),
        ("CAST(CAST(N'<a/>' AS xml) AS int)", "529"),
    ];

    [Fact]
    public async Task A_fault_in_a_set_refuses_the_module_only_where_the_target_can_take_the_write()
    {
        var cases = Targets.SelectMany(t => Faults.SelectMany(f => new[] { ($"{t.Column} = {f.Value}", t.Value), ($"@v = {f.Value}", t.Variable), ($"b = 1, @v = {f.Value}", t.Beside) }
            .Select(p => new Case($"DECLARE @v nvarchar(max); {string.Format(CultureInfo.InvariantCulture, t.Update, p.Item1)};", f.Error, p.Item2)))).ToList();

        // A name that may be a column of a function that is the target itself isn't warned of.
        cases.AddRange(Faults.Select(f => new Case($"UPDATE t SET a = {f.Value} FROM dbo.plain_of() AS t;", f.Error, f.Value == "nope" || f.Error == "209" ? Outcome.Missed : Outcome.Refused)));

        // Nor is one beside a column set that isn't there.
        cases.AddRange(
            from target in WithoutTheColumn
            from fault in Faults
            where fault.Error == "207"
            select new Case(string.Format(CultureInfo.InvariantCulture, target, $"lacking = {fault.Value}") + ";", fault.Error, Outcome.Missed));

        await Compared(cases, await server.TopLevelAsync());
    }

    /// <summary>
    /// A method in a <c>SET</c> changes its column, so what the server goes by is where that column comes from, and not the first source in the <c>FROM</c>.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_method_that_changes_a_column_counts_as_setting_it(int level)
    {
        const string Write = "big.WRITE(N'a', 0, 1)";
        const string Modify = "tags.modify('delete /a')";
        (string Update, string Method, Outcome Outcome)[] targets =
        [
            .. new[] { Write, Modify }.SelectMany(m => new[]
            {
                ("UPDATE dbo.doc SET {0}", m, Outcome.Refused), ("UPDATE dbo.doc_plain SET {0}", m, Outcome.Refused), ("UPDATE dbo.doc_checked SET {0}", m, Outcome.Unread),
                ("WITH q AS (SELECT d.big, d.tags, d.a FROM (SELECT DISTINCT a FROM dbo.k) AS k JOIN dbo.doc AS d ON d.id = k.a) UPDATE q SET {0}", m, Outcome.Refused),
                ("WITH q AS (SELECT d.big, d.tags, k.a FROM dbo.k AS k JOIN (SELECT id, big, tags FROM dbo.doc UNION ALL SELECT id, big, tags FROM dbo.doc) AS d ON d.id = k.id) UPDATE q SET {0}", m, Outcome.Unread),
                ("WITH q AS (SELECT d.big, d.tags, k.a FROM dbo.k AS k JOIN dbo.doc_checked AS d ON d.id = k.id) UPDATE q SET {0}", m, Outcome.Unread),
            }),
            ("WITH q AS (SELECT d.big + N'a' AS big, d.a FROM dbo.doc AS d) UPDATE q SET {0}", Write, Outcome.Unread),
            ("WITH q AS (SELECT d.big, k.a FROM dbo.k AS k JOIN (SELECT DISTINCT id, big FROM dbo.doc) AS d ON d.id = k.id) UPDATE q SET {0}", Write, Outcome.Unread),
        ];
        await Compared(
            [
                .. targets.SelectMany(t => Faults.Take(3).SelectMany(f => new[] { $"{t.Method}, @v = {f.Value}", $"@v = {f.Value}, {t.Method}" }
                    .Select(set => new Case($"DECLARE @v nvarchar(max); {string.Format(CultureInfo.InvariantCulture, t.Update, set)};", f.Error, t.Outcome)))),
            ],
            level);
    }

    /// <summary>The level counts only where it hasn't the function that is the target: there the statement waits until it runs.</summary>
    [Theory]
    [InlineData(100, false)]
    [InlineData(130, true)]
    [InlineData(160, true)]
    [InlineData(170, true)]
    public async Task A_rowset_function_as_the_target_is_never_warned_through(int level, bool refused) =>
        await Compared(
            [
                .. Faults.Select(f => new Case($"UPDATE q SET value = {f.Value} FROM OPENJSON(N'[]') AS q;", f.Error, refused ? Outcome.RefusedForTheTarget : Outcome.Unread)),
                .. Faults.Take(3).Select(f => new Case($"UPDATE dbo.once SET a = {f.Value};", f.Error, Outcome.Unread)),
                .. Faults.Take(3).Select(f => new Case($"UPDATE dbo.plain SET a = {f.Value};", f.Error, Outcome.Refused)),
            ],
            level);

    /// <summary>A trigger's body is read as a procedure's is. Its changed rows can't be written at all (286).</summary>
    [Theory]
    [InlineData("UPDATE dbo.once SET a = {0}", null)]
    [InlineData("UPDATE t SET a = {0} FROM dbo.once_of() AS t", null)]
    [InlineData("WITH q AS (SELECT DISTINCT a FROM dbo.k) UPDATE q SET a = {0}", null)]
    [InlineData("UPDATE dbo.plain SET a = {0}", "")]
    [InlineData("WITH q AS (SELECT a FROM dbo.k) UPDATE q SET a = {0}", "")]
    [InlineData("UPDATE inserted SET a = {0}", "286")]
    public async Task A_fault_in_a_trigger_s_set_refuses_it_only_where_the_target_can_take_the_write(string update, string? first)
    {
        var token = TestContext.Current.CancellationToken;
        var level = await server.TopLevelAsync();
        await using var scratch = await ScratchAsync(level);
        await using var session = await scratch.SessionAsync(token);
        var triggers = Faults.Select((f, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE TRIGGER dbo.m{i} ON dbo.k AFTER UPDATE AS {string.Format(CultureInfo.InvariantCulture, update, f.Value)};")).ToList();
        var said = Said([.. triggers, "CREATE PROCEDURE dbo.fires AS UPDATE dbo.k SET b = 1;"], level);

        // Without an error of its own for the target, a trigger that is read is refused for the fault.
        foreach (var (i, (_, error)) in Faults.Index())
        {
            Assert.Equal((triggers[i], first is "" ? error : first), (triggers[i], await RefusedModules.FirstError(session, triggers[i], token)));
            Assert.Equal((triggers[i], first is "" ? error : null), (triggers[i], said.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}"))));
        }
    }

    private async Task Compared(IReadOnlyList<Case> cases, int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await ScratchAsync(level);
        await using var session = await scratch.SessionAsync(token);
        var said = Said(cases.Select((c, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.m{i} AS {c.Body}")), level);
        var differences = new List<string>();
        foreach (var (i, (body, fault, outcome)) in cases.Index())
        {
            // A global temporary table outlives the call that makes it, and is then there as the next procedure is created.
            Assert.Null(await RefusedModules.FirstError(session, "DROP TABLE IF EXISTS ##unread_z;", token));
            var refused = await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {body}", token);
            var failed = refused is null ? await RefusedModules.FirstError(session, "EXEC dbo.many;", token) : null;
            var warned = said.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}"));
            var expected = outcome switch
            {
                Outcome.Refused => refused == fault && warned == fault,
                Outcome.Unread => refused is null && failed is "4403" or "4406" or "4426" or "4427" or "208" && warned is null,
                Outcome.RefusedForTheTarget => refused is "4417" or "4418" or "4421" && warned is null,
                Outcome.Missed => refused == fault && warned is null,
                Outcome.AsItRuns => refused is null && failed == fault && warned == (fault is "207" or "209" ? fault : null),
                _ => refused is null && failed == fault && warned is null,
            };
            if (!expected)
                differences.Add($"{outcome}: {body} SQL Server {refused ?? $"creates it, and the call gives {failed ?? "nothing"}"}, haruspex {warned ?? "says nothing"}");
        }

        Assert.True(differences.Count == 0, string.Create(CultureInfo.InvariantCulture, $"{differences.Count} of {cases.Count} differ at {level}:\n") + string.Join('\n', differences));
    }

    private async Task<ScratchDatabase> ScratchAsync(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        return scratch;
    }

    /// <summary>The error HAR2109 or HAR2110 gives of each module, by its name.</summary>
    private static Dictionary<string, string> Said(IEnumerable<string> modules, int level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-unread-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), Schema);
            File.WriteAllText(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", modules));
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: level);
            return project.Infer(project.Select([ObjectPattern.Parse("dbo.*")]).Procedures).Diagnostics
                .Where(d => d.Code == InferenceCodes.RefusedObject || d.Code == InferenceCodes.ColumnNotFound)
                .Select(d => Warning().Match(d.Message))
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [GeneratedRegex(@"(dbo\.m\d+)\b.*?\(error (\d+)")]
    private static partial Regex Warning();

    private sealed record Case(string Body, string Fault, Outcome Outcome);
}

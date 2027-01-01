using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server says of a <c>MERGE</c> whose <c>INSERT</c> reads its target, or whose <c>WHEN NOT MATCHED BY SOURCE</c> reads its source (4104), is what haruspex warns of (docs/decisions/0304).
/// </summary>
public partial class MergeReadObservationTests(SqlServerFixture server)
{
    private const string Date = "CAST('2020-01-01' AS date)", Insert = "WHEN NOT MATCHED THEN INSERT (id, v) VALUES ", Update = "WHEN MATCHED THEN UPDATE SET ", BySource = "WHEN NOT MATCHED BY SOURCE THEN UPDATE SET ";

    private const string Schema = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL, g geometry NULL);
        GO
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, v int NULL, z int NULL, g geometry NULL);
        GO
        CREATE SCHEMA x;
        GO
        CREATE TABLE x.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL);
        GO
        CREATE TABLE dbo.sg (id int NOT NULL PRIMARY KEY, v int NULL, q geometry NULL, k geometry NULL);
        GO
        CREATE TABLE dbo.tg (id int NOT NULL PRIMARY KEY, v int NULL, o geometry NULL);
        GO
        CREATE SYNONYM dbo.unset FOR dbo.gone;
        GO
        CREATE VIEW dbo.kv AS SELECT id, v, w FROM dbo.k;
        GO
        CREATE TABLE dbo.kd (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL, z int NULL, d date NULL, tx xml NULL);
        GO
        CREATE TABLE dbo.od (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL, z int NULL, d date NULL, tx xml NULL);
        GO
        CREATE FUNCTION dbo.f (@a int) RETURNS TABLE AS RETURN (SELECT id, v, z FROM dbo.o WHERE id > @a);
        """;

    /// <summary>What each <c>WHEN</c>, <c>{0}</c>, is of, the target known as <c>q</c> and the source as <c>o</c>.</summary>
    private static readonly string[] Merges =
    [
        "MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {0};", "MERGE dbo.kv AS q USING dbo.f(1) AS o ON o.id = q.id {0};", "MERGE dbo.k AS q USING (SELECT id, v, z FROM dbo.o) AS o ON o.id = q.id {0};",
        "WITH q AS (SELECT id, v, w FROM dbo.k) MERGE q USING dbo.o ON o.id = q.id {0};", "DECLARE @t TABLE (id int, v int, w int); MERGE @t AS q USING dbo.o AS o ON o.id = q.id {0};",
        "MERGE dbo.k AS q USING dbo.o AS o JOIN dbo.tg AS s ON s.id = o.id ON o.id = q.id {0};",
    ];

    private static readonly string[] Whens =
    [
        // An INSERT that reads the target.
        .. new[]
        {
            "(q.id, 1)", "(o.id, q.v)", "(q.nope, 1)", "(dbo.q.id, 1)", "(x.q.id, 1)", "(.q.id, 1)", "(DEFAULT, q.v)", "(ABS(q.id), 1)", "(CASE WHEN q.id = 1 THEN 1 END, 1)", "((SELECT q.id), 1)", "((SELECT MAX(a.id) FROM dbo.o AS a WHERE a.id = q.id), 1)",
            "((SELECT MAX(a.i) FROM (SELECT q.id AS i) AS a), 1)", "((SELECT MAX(a.v) FROM dbo.o AS b CROSS APPLY (SELECT q.v) AS a), 1)", "((SELECT COUNT(*) FROM dbo.o WHERE EXISTS (SELECT 1 FROM dbo.tg AS a WHERE a.id = q.id)), 1)",
            $"(q.id, {Date})", $"({Date}, q.id)", $"(q.id, o.v + {Date})", $"(o.v + {Date}, q.id)", $"(q.v + {Date}, 1)", $"(q.id, CAST({Date} AS int))", $"(CAST({Date} AS int), q.id)", "(q.id)", "(q.id, 1, 2)", "(q.id, w)", "(w, q.id)",
            // And one that doesn't.
            "(o.id, o.v)", "(o.id, z)", "(o.id, v)", "((SELECT MAX(q.id) FROM dbo.o AS q), 1)", $"(o.id, {Date})", $"(o.id, z + {Date})",
        }.Select(v => Insert + v),
        // An action BY SOURCE that reads the source, and one that doesn't.
        .. new[]
        {
            "v = o.v", "v = 1, w = o.v", "v += o.v", "v = (SELECT o.v)", "v = o.nope", $"v = o.v + {Date}", $"v = o.v, w = q.w + {Date}", $"w = q.w + {Date}, v = o.v", $"v = {Date}, w = o.v", "v = q.w", $"v = q.v + {Date}", "v = (SELECT MAX(o.v) FROM dbo.o AS o)",
        }.Select(s => BySource + s),
        // Beside what else may be refused.
        $"{Update}v = o.v + {Date} {Insert}(q.id, 1)", $"{Insert}(q.id, 1) {Update}v = o.v + {Date}", $"{Update}v = {Date} {Insert}(q.id, 1)", $"{Update}v = CAST({Date} AS int) {Insert}(q.id, 1)", $"{Update}o.v = 1 {Insert}(q.id, 1)",
        $"{Update}v = 1, v = 2 {Insert}(q.id, 1)", $"{Update}nope = 1 {Insert}(q.id, 1)", $"{Update}v = o.v + {Date} {BySource}v = o.v", $"{BySource}v = o.v {Update}v = o.v + {Date}", $"{BySource}v = o.v {Insert}(o.v + {Date}, 1)",
        $"{Insert}(o.v + {Date}, 1) {BySource}v = o.v", $"{BySource}v = o.v {Insert}(o.id, {Date})", $"{BySource}v = q.v + {Date} {Insert}(q.id, 1)", $"{BySource}v = o.v {Insert}(q.id, 1)", $"WHEN MATCHED AND q.v = {Date} THEN DELETE {Insert}(q.id, 1)",
        $"WHEN NOT MATCHED AND q.v = 1 THEN INSERT (id, v) VALUES (q.id, 1)", $"WHEN NOT MATCHED AND q.v = 1 THEN INSERT (id, v) VALUES (o.id, {Date})", $"WHEN NOT MATCHED BY SOURCE AND o.v = 1 THEN UPDATE SET v = {Date}", $"{Insert}(q.id, 1) OUTPUT inserted.v + {Date} AS z",
        "WHEN NOT MATCHED THEN INSERT (id, id) VALUES (q.id, 1)", "WHEN NOT MATCHED THEN INSERT (id, nope) VALUES (q.id, 1)",
        // Columns the target lacks, and the source has or hasn't.
        $"{Update}w += {Date}, z = 1", $"{Update}z = 1, w += {Date}", $"{Update}w = {Date}, z = 1", $"{Update}w += {Date}, nope = 1", $"{Update}w = q.v + {Date} {BySource}z = 1", $"{Update}z = 1 {Insert}(o.v + {Date}, 1)",
    ];

    /// <summary>Whole statements: names of the tables' own, and tables that aren't there as the module is created.</summary>
    private static readonly string[] Statements =
    [
        $"MERGE dbo.k USING dbo.o ON o.id = k.id {Insert}(k.id, 1);", $"MERGE dbo.k USING dbo.o ON o.id = k.id {Insert}(K.id, 1);", $"MERGE dbo.k USING dbo.o ON o.id = k.id {Insert}(dbo.k.id, 1);", $"MERGE dbo.k USING dbo.o ON o.id = k.id {BySource}v = dbo.o.v;",
        $"MERGE dbo.k AS a USING dbo.k AS k ON a.id = k.id {Insert}(k.id, k.v);", $"MERGE dbo.k USING dbo.k AS o ON o.id = k.id {Insert}(k.id, 1);", $"MERGE x.k USING dbo.k ON x.k.id = dbo.k.id {Insert}(k.id, 1);", $"MERGE x.k USING dbo.k ON x.k.id = dbo.k.id {Insert}(x.k.id, 1);",
        $"MERGE dbo.k AS q USING dbo.unset AS o ON o.id = q.id {Insert}(q.id, 1);", $"MERGE dbo.k AS q USING dbo.gone AS o ON o.id = q.id {Insert}(q.id, 1);", $"MERGE dbo.k AS q USING dbo.gone(1) AS o ON o.id = q.id {Insert}(q.id, 1);",
        $"MERGE dbo.k AS q USING dbo.unset AS o ON o.id = q.id {BySource}v = o.v;", $"MERGE dbo.unset AS q USING dbo.o AS o ON o.id = q.id {Insert}(q.id, 1);", $"MERGE dbo.k AS q USING dbo.o FOR SYSTEM_TIME ALL AS o ON o.id = q.id {Insert}(q.id, 1);",
        $"CREATE TABLE #t (id int, v int); MERGE #t AS q USING dbo.o AS o ON o.id = q.id {Insert}(q.id, 1);", $"CREATE TABLE #t (id int, v int); MERGE dbo.k AS q USING #t AS o ON o.id = q.id {Insert}(q.id, 1);", $"MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {Insert}(zz.v, {Date});",
        $"CREATE TABLE #t (id int, v int); WITH q AS (SELECT id, v FROM #t) MERGE q USING dbo.o AS o ON o.id = q.id {Insert}(q.id, 1);", $"MERGE dbo.k AS q USING dbo.o AS o ON o.id = {Date} {Insert}(q.id, 1);", $"IF 1 = 0 BEGIN MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {Insert}(q.id, 1); END",
    ];

    /// <summary>
    /// What haruspex may leave unsaid though the server refuses it: a name that isn't there (207), another number of values than of columns (109, 110), a condition of the table with no
    /// row there (5333, 5334), a name two tables have (209), two tables of one name (5318) and a table without a history (13544).
    /// </summary>
    private static readonly string[] Unsaid = ["207", "209", "109", "110", "5333", "5334", "5318", "13544"];

    /// <summary>What a merge has beside another fault, and what it has without that one.</summary>
    private static readonly (string Fault, string Without)[] Faults =
    [
        ("(q.id, w)", "(q.id, 1)"), ("(q.id, 1, 2)", "(q.id, 1)"), ("(q.id)", "(q.id, 1)"), (" AND q.v = 1", ""), (" AND o.v = 1", ""), (", q.id)", ", 1)"), ("BY SOURCE THEN UPDATE SET v = o.v", "BY SOURCE THEN UPDATE SET v = 1"),
        ("z = 1, ", ""), (", z = 1", ""), ("SET z = 1", "SET v = 1"), ("zz.v", "1"), (" FOR SYSTEM_TIME ALL", ""),
    ];

    private static string[] Alone(string merge) => [.. Faults.Where(f => merge.Contains(f.Fault, StringComparison.Ordinal)).Select(f => merge.Replace(f.Fault, f.Without, StringComparison.Ordinal))];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_a_merge_s_when_reads_of_the_table_that_has_no_row_there_is_refused(int level)
    {
        var (created, sure) = await Compared(
            [.. Merges.SelectMany(m => Whens.Select(w => m.Replace("{0}", w, StringComparison.Ordinal))).Concat(Statements).Select(m => (m, Alone(m)))],
            level);
        Assert.True(created >= 40 && sure >= 150, string.Create(CultureInfo.InvariantCulture, $"{created} are created, and {sure} surely refused for the name"));
    }

    /// <summary>
    /// Such a name beside another error, each in every action that may have it, with the columns they are given to varied: which the server finds first goes by the columns. Each comes with the same
    /// merge without the name, and without the other error.
    /// </summary>
    private static IEnumerable<(string Merge, string[] Alone)> Beside()
    {
        const string Head = "MERGE dbo.kd AS q USING dbo.od AS o ON o.id = q.id ";
        string[] columns = ["v", "w", "z"];
        foreach (var name in columns)
        {
            foreach (var other in columns.Where(c => c != name))
            {
                // An operator, a CAST and a function that take no such value, and a value the column can't store.
                foreach (var error in new[] { "{0}.v + {0}.d", "CAST({0}.d AS int)", "LEN({0}.tx)", "{0}.d" })
                {
                    var (ofSource, ofTarget) = (error.Replace("{0}", "o", StringComparison.Ordinal), error.Replace("{0}", "q", StringComparison.Ordinal));
                    var (matched, insertsOther, setsOther) = ($"{Update}{other} = {{1}} ", $"WHEN NOT MATCHED THEN INSERT (id, {other}) VALUES (o.id, {{1}}) ", $"{BySource}{other} = {{1}} ");
                    foreach (var (reads, read) in new[] { ($"WHEN NOT MATCHED THEN INSERT (id, {name}) VALUES (o.id, {{0}}) ", "q.v"), ($"WHEN NOT MATCHED THEN INSERT ({name}, id) VALUES (o.v, {{0}}) ", "q.id") })
                    {
                        yield return Of($"{Head}{matched}{reads};", read, ofSource);
                        yield return Of($"{Head}{reads}{matched};", read, ofSource);
                        yield return Of($"{Head}{setsOther}{reads};", read, ofTarget);
                    }

                    yield return Of($"{Head}{matched}{BySource}{name} = {{0}};", "o.v", ofSource);
                    yield return Of($"{Head}{matched}{BySource}{other} = 1, {name} = {{0}};", $"o.{other}", ofSource);
                    yield return Of($"{Head}{BySource}{name} = {{0}} {matched};", "o.v", ofSource);
                    yield return Of($"{Head}{insertsOther}{BySource}{name} = {{0}};", "o.v", ofSource);
                    yield return Of($"{Head}{BySource}{name} = {{0}}, {other} = {{1}};", "o.v", ofTarget);
                    yield return Of($"{Head}{BySource}{other} = {{1}}, {name} = {{0}};", "o.v", ofTarget);
                    yield return Of($"{Head}WHEN NOT MATCHED THEN INSERT (id, {name}, {other}) VALUES (o.id, {{0}}, {{1}});", "q.v", ofSource);
                    yield return Of($"{Head}WHEN NOT MATCHED THEN INSERT ({other}, {name}, id) VALUES ({{1}}, {{0}}, o.id);", "q.v", ofSource);
                }

                // A column set twice or of another source, and an error of a condition or of the OUTPUT.
                foreach (var (reads, read) in new[] { ($"WHEN NOT MATCHED THEN INSERT (id, {name}) VALUES (o.id, {{0}})", "q.v"), ($"{BySource}{name} = {{0}}", "o.v") })
                {
                    yield return Of($"{Head}{Update}{other} = 1{{1}} {reads};", read, $", {other} = 2", "");
                    yield return Of($"{Head}{Update}{other} = 1{{1}} {reads};", read, $", {other} = o.v + o.d", "");
                    yield return Of($"{Head}{Update}{{1}}{other} = 1 {reads};", read, "o.", "");
                    yield return Of($"{Head}WHEN MATCHED AND o.{other} = {{1}} THEN DELETE {reads};", read, "o.d");
                    yield return Of($"{Head}{reads} WHEN MATCHED AND {{1}} = 1 THEN UPDATE SET {other} = 1;", read, "o.v + o.d");
                    yield return Of($"MERGE dbo.kd AS q USING dbo.od AS o ON o.{other} = {{1}} {reads};", read, "q.d");
                    yield return Of($"{Head}{reads} OUTPUT {{1}} AS e;", read, $"inserted.{other} + inserted.d");
                }
            }
        }

        static (string Merge, string[] Alone) Of(string form, string read, string fault, string right = "1") =>
            (string.Format(CultureInfo.InvariantCulture, form, read, fault), [string.Format(CultureInfo.InvariantCulture, form, "1", fault), string.Format(CultureInfo.InvariantCulture, form, read, right)]);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Beside_another_error_such_a_name_or_the_other_is_named_whatever_the_columns(int level)
    {
        var (created, named) = await Compared([.. Beside()], level);
        Assert.True(created == 0 && named >= 100, string.Create(CultureInfo.InvariantCulture, $"{created} are created, and {named} refused for the name"));
    }

    /// <summary>Asserts that haruspex warns of each merge the server refuses and of no other, and names the server's first error, or the one it gives once the other of two faults is taken out. Gives how many the server creates, and how many are refused for such a name first.</summary>
    private async Task<(int Created, int Sure)> Compared(List<(string Merge, string[] Alone)> merges, int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in Schema.Split("\nGO\n"))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));

        var messages = RefusedModules.Messages(Schema, merges.Select((m, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {m.Merge}")), level);
        var wrong = new List<string>();
        var (created, sure) = (0, 0);
        for (var i = 0; i < merges.Count; i++)
        {
            var (merge, alone) = merges[i];
            var error = await RefusedModules.FirstError(session, Created(merge), token);
            var said = messages.SingleOrDefault(m => m.Contains(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}: "), StringComparison.Ordinal));
            var named = said is null ? null : Error().Match(said).Groups[1].Value;
            created += error is null ? 1 : 0;
            sure += named == "4104" && error == "4104" ? 1 : 0;

            // Of one that also names a column that isn't there, haruspex says why its results are unknown and gives no warning (HAR6016).
            if (named is null && error is not null && !Unsaid.Contains(error) && !merge.Contains("nope", StringComparison.Ordinal))
                wrong.Add($"{merge}: SQL Server {error}, haruspex says nothing");
            wrong.AddRange(await RefusedModules.Untrue(session, [(Created(merge), named, alone.Select(Created).ToList())], token));
        }

        static string Created(string merge) => $"CREATE OR ALTER PROCEDURE dbo.many AS {merge}";
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {merges.Count} differ at {level}:\n" + string.Join("\n", wrong));
        return (created, sure);
    }

    [Theory]
    // A column by the name of the table that isn't read, whose property is.
    [InlineData($"MERGE dbo.k AS q USING dbo.sg AS o ON o.id = q.id {Insert}(o.id, q.STSrid);", null)]
    [InlineData($"MERGE dbo.k AS q USING dbo.sg AS o ON o.id = q.id {Insert}(o.id, q.STNumPoints());", null)]
    [InlineData($"MERGE dbo.k USING dbo.sg AS o ON o.id = k.id {Insert}(o.id, k.STSrid);", null)]
    [InlineData($"MERGE dbo.k AS q USING (SELECT id, q FROM dbo.sg) AS o ON o.id = q.id {Insert}(o.id, q.STSrid);", null)]
    [InlineData($"MERGE dbo.k AS q USING dbo.sg AS o ON o.id = q.id {Insert}(o.id, o.q.STSrid);", null)]
    [InlineData($"MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {Insert}(o.id, (SELECT MAX(q.STSrid) FROM dbo.sg));", null)]
    [InlineData($"MERGE dbo.tg AS q USING dbo.o AS o ON o.id = q.id {BySource}v = o.STSrid;", null)]
    [InlineData($"MERGE dbo.k AS q USING dbo.sg AS o ON o.id = q.id {Insert}(o.id, q.v);", "6592")]
    // A method of the target's own column.
    [InlineData($"MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {Insert}(o.id, q.g.STNumPoints());", null)]
    [InlineData($"MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {Insert}(o.id, q.IDENTITYCOL);", "107")]
    // Two tables of one name.
    [InlineData($"MERGE x.k USING dbo.k ON x.k.id = dbo.k.id {Insert}(k.id, 1);", "5318")]
    [InlineData($"MERGE dbo.k AS q USING dbo.unset AS o ON o.id = q.id {Insert}(q.id, 1);", null)]
    [InlineData($"MERGE dbo.k AS q USING dbo.gone(1) AS o ON o.id = q.id {Insert}(q.id, 1);", null)]
    public async Task Where_haruspex_says_nothing_of_such_a_name_the_server_takes_it_or_gives_another_error(string merge, string? error)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in Schema.Split("\nGO\n"))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));

        Assert.Equal(error, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS {merge}", token));
    }

    [GeneratedRegex(@"\(error (\d+)")]
    private static partial Regex Error();
}

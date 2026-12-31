using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The arguments SQL Server refuses a module for in a call of <c>STRING_SPLIT</c>, <c>GENERATE_SERIES</c>, <c>OPENJSON</c>, <c>REGEXP_MATCHES</c> or
/// <c>REGEXP_SPLIT_TO_TABLE</c> are what haruspex warns of, with the error the server gives first (docs/decisions/0234).
/// </summary>
public class RefusedRowsetObservationTests(SqlServerFixture server)
{
    private const string Schema =
        """
        CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, a int NULL, bi bigint NULL, si smallint NULL, ti tinyint NULL, bt bit NULL, dc decimal(9,2) NULL, f float NULL, r real NULL, mo money NULL, n nvarchar(20) NULL,
            nm nvarchar(max) NULL, v varchar(20) NULL, vm varchar(max) NULL, c char(3) NULL, d date NULL, dt datetime NULL, dti datetime2 NULL, tm time NULL, u uniqueidentifier NULL, vb varbinary(8) NULL,
            vbm varbinary(max) NULL, x xml NULL, sv sql_variant NULL, tx text NULL, ntx ntext NULL, im image NULL, rv rowversion NOT NULL);
        """;

    private const string From = "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q;";

    /// <summary>A value of each type, and of the ways a constant's type isn't what its look says.</summary>
    private static readonly string[] Values =
    [
        "g.a", "g.bi", "g.si", "g.ti", "g.bt", "g.dc", "g.f", "g.r", "g.mo", "g.n", "g.nm", "g.v", "g.vm", "g.c", "g.d", "g.dt", "g.dti", "g.tm", "g.u", "g.vb", "g.vbm", "g.x", "g.sv", "g.tx", "g.ntx", "g.im", "g.rv",
        "1", "0", "2", "-1", "NULL", "'a'", "N'a'", "''", "1.5", "1e0", "0x01", "$1", "5000000000", "CAST(NULL AS int)", "CAST(NULL AS bigint)", "CAST('2020-01-01' AS date)", "(SELECT 1)", "(SELECT 'a')", "NULLIF(300, 1)", "NULLIF(70000, 1)", "g.a + 1", "UPPER(g.n)",
    ];

    /// <summary>A call with one argument to fill, and the level that has it.</summary>
    private static readonly (int From, string Call)[] Calls =
    [
        (130, "STRING_SPLIT({0}, ',')"), (130, "STRING_SPLIT(g.n, {0})"), (130, "STRING_SPLIT(g.n, ',', {0})"), (160, "GENERATE_SERIES({0}, 5)"), (160, "GENERATE_SERIES(1, {0})"), (160, "GENERATE_SERIES(1, 5, {0})"), (160, "GENERATE_SERIES({0}, {0})"),
        (130, "OPENJSON({0})"), (130, "OPENJSON({0}) WITH (k int '$.k')"), (130, "OPENJSON(g.n, {0})"), (170, "REGEXP_MATCHES({0}, 'a')"), (170, "REGEXP_MATCHES(g.n, {0})"), (170, "REGEXP_MATCHES(g.n, 'a', {0})"),
        (170, "REGEXP_SPLIT_TO_TABLE({0}, 'a')"), (170, "REGEXP_SPLIT_TO_TABLE(g.n, {0})"), (170, "REGEXP_SPLIT_TO_TABLE(g.n, 'a', {0})"),
    ];

    /// <summary>One refused call for each error, over <c>dbo.g AS g</c>.</summary>
    private static readonly (int From, string Call)[] Refused =
    [
        (130, "STRING_SPLIT(1, ',')"), (130, "STRING_SPLIT(g.n, ',', g.a)"), (130, "STRING_SPLIT(g.n, ',', 2)"), (160, "GENERATE_SERIES(1, 'a')"), (160, "GENERATE_SERIES(g.a, g.bi)"), (160, "GENERATE_SERIES(1, 5, 0)"), (130, "OPENJSON(g.x)"), (130, "OPENJSON(g.im)"),
        (170, "REGEXP_MATCHES(g.a, 'a')"), (170, "REGEXP_SPLIT_TO_TABLE(g.n, 1)"),
    ];

    /// <summary>Where such a call may stand, beside another fault or none.</summary>
    private static readonly string[] Places =
    [
        "SELECT ABS(g.x) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q WHERE g.d = 1;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q ORDER BY 1 + 1;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q ORDER BY 99;",
        "SELECT COUNT(*) AS z FROM dbo.g AS g CROSS APPLY {0} AS q GROUP BY g.x;", "SELECT g.id, COUNT(*) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT ROW_NUMBER() OVER (ORDER BY 1) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT TOP (g.a) g.id FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "SELECT DISTINCT g.x FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q INNER JOIN dbo.g AS h ON h.d = 1;", "SELECT g.id FROM dbo.g AS h INNER JOIN dbo.g AS g ON h.d = 1 CROSS APPLY {0} AS q;",
        "SELECT g.id FROM (SELECT ABS(x) AS y FROM dbo.g) AS d CROSS JOIN dbo.g AS g CROSS APPLY {0} AS q;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q CROSS JOIN (SELECT ABS(x) AS y FROM dbo.g) AS d;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q CROSS APPLY STRING_SPLIT(g.n, ',', 3) AS r;",
        "SELECT g.id FROM dbo.g AS g CROSS APPLY STRING_SPLIT(g.n, ',', 3) AS r CROSS APPLY {0} AS q;", "SELECT g.id, 1 INTO #t FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q UNION SELECT g.id, 1 FROM dbo.g AS g;",
        "SELECT g.d FROM dbo.g AS g CROSS APPLY {0} AS q UNION ALL SELECT 1;", "SELECT COALESCE(NULL, NULL) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;", "WITH k AS (SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q) SELECT k.id FROM k;", "SELECT 1 AS z WHERE EXISTS (SELECT 1 FROM dbo.g AS g CROSS APPLY {0} AS q);",
        "SELECT (SELECT MAX(g.id) FROM dbo.g AS g CROSS APPLY {0} AS q) AS z;", "IF 1 = 0 SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q;", "DECLARE @s int; SET @s = (SELECT MAX(g.id) FROM dbo.g AS g CROSS APPLY {0} AS q);", "INSERT INTO dbo.g (id) SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "INSERT INTO dbo.g (id) SELECT g.d FROM dbo.g AS g CROSS APPLY {0} AS q;", "UPDATE g SET a = 1 FROM dbo.g AS g CROSS APPLY {0} AS q;", "UPDATE g SET a = g.d FROM dbo.g AS g CROSS APPLY {0} AS q;", "DELETE g FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "MERGE dbo.g AS t USING (SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q) AS s ON s.id = t.id WHEN MATCHED THEN DELETE;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q FOR XML RAW;", "SELECT g.id FROM dbo.g AS g OUTER APPLY {0} AS q;", "SELECT g.id FROM (dbo.g AS g CROSS APPLY {0} AS q);",
        "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q OPTION (RECOMPILE);",

        // A table that isn't there before the call puts the statement off.
        "SELECT g.id FROM dbo.none AS o CROSS JOIN dbo.g AS g CROSS APPLY {0} AS q;",
    ];

    /// <summary>A fault inside an argument, which comes before the call's own.</summary>
    private static readonly string[] Inner = ["ABS(g.x)", "g.d + g.d", "COALESCE(NULL, NULL)", "(SELECT g.d + g.d)", "CAST(g.d AS int)", "LEFT(g.n, -1)"];

    private static readonly (int From, string Call)[] Around =
    [
        (130, "STRING_SPLIT({0}, 1)"), (130, "STRING_SPLIT(1, {0})"), (130, "STRING_SPLIT(g.n, ',', {0})"), (160, "GENERATE_SERIES({0}, 'a')"), (160, "GENERATE_SERIES('a', {0})"), (160, "GENERATE_SERIES(1, 5, {0})"), (130, "OPENJSON({0}, g.x)"), (130, "OPENJSON(g.x, {0})"),
        (170, "REGEXP_MATCHES({0}, 1)"), (170, "REGEXP_MATCHES(1, {0})"),
    ];

    /// <summary>Whole numbers of each kind: a constant, one that reads something, and one that stays as it is written.</summary>
    private static readonly string[] Flags =
    [
        "1 + 1", "0 + 1", "1 - 1", "CAST(1 AS int)", "CAST(2 AS int)", "CAST(1 AS bigint)", "CAST(1 AS smallint)", "CAST(1 AS bit)", "CAST(NULL AS int)", "CAST(NULL AS bit)", "NULLIF(1, 2)", "NULLIF(70000, 1)", "NULLIF(CAST(1 AS int), 2)", "COALESCE(NULL, 2)", "COALESCE(1, g.a)", "COALESCE(1, g.bi)",
        "IIF(1 = 1, 1, g.a)", "IIF(1 = 1, 3, @i)", "(1)", "(2)", "-1", "-0", "-(-1)", "+1", "~0", "~-1", "~-2", "g.a + 1", "g.a * 0", "@i + 1", "-@i", "@i", "ABS(g.a)", "(SELECT 1)", "(SELECT g.a)", "g.bt", "~g.bt", "1 + NULL", "0x01", "0.0", "-2147483648", "1 % 1", "CASE WHEN 1 = 1 THEN 1 END",
        "CASE WHEN g.a = 1 THEN 1 ELSE 0 END", "(NULL)", "ABS(1)", "LEN('a')", "CAST('1' AS int)",
    ];

    private static readonly string[] Numerics = ["1.5", "22.55"];

    private static readonly string[] Decimals = ["g.dc", "CAST(1 AS decimal(19,4))"];

    /// <summary>Two decimals that together need all 38 digits one can have, so that the step after them is what is refused. One digit more is refused for itself, and goes unsaid.</summary>
    private static readonly string[] Digits = ["GENERATE_SERIES(CAST(1 AS decimal(37,0)), CAST(1 AS decimal(2,1)), 1)", "GENERATE_SERIES(CAST(1 AS decimal(2,1)), CAST(1 AS decimal(37,0)), 1)", "GENERATE_SERIES(CAST(1 AS decimal(37,0)), CAST(1 AS decimal(2,1)))"];

    /// <summary>What a series starts and stops at, beside a step of 0.</summary>
    private static readonly string[] Ends = ["1", "5", "0", "1 + 1", "-1", "CAST(1 AS int)", "COALESCE(1, g.a)", "CAST(NULL AS int)", "NULL", "(1)", "@i", "g.a", "g.a * 0", "(SELECT 1)", "1 / 0", "CAST(2 AS bigint)", .. Numerics, .. Decimals];

    private static readonly string[] Steps = ["0", "(0)", "-0", "1 - 1", "CAST(0 AS int)", "CAST(0 AS bigint)", "@i", "1", "NULL", "CAST(NULL AS int)", "g.a * 0"];

    /// <summary>What the server refuses, by a constant haruspex doesn't work out or a call it doesn't take for one, and nothing is said of.</summary>
    private static readonly string[] Unsaid =
    [
        "STRING_SPLIT(g.n, ',', ABS(2))", "STRING_SPLIT(g.n, ',', LEN('ab'))", "STRING_SPLIT(g.n, ',', 1 / 0)", "STRING_SPLIT(g.n, ',', CAST(g.a AS int))", "GENERATE_SERIES(ABS(1), 5, 0)", "GENERATE_SERIES(1.5, 2.5, 0.0)", "STRING_SPLIT(g.n, ',', ISNULL(1, 2))", "GENERATE_SERIES(g.dc, CAST(1 AS numeric(9,2)))", "GENERATE_SERIES(g.dc, CAST(1 AS decimal(38,0)))", "GENERATE_SERIES(CAST(1 AS decimal(38,0)), CAST(1 AS decimal(2,1)), 1)",
    ];

    /// <summary>Calls the server refuses for more than the arguments read here: of a number the function doesn't take.</summary>
    private static readonly string[] Miscounted = ["GENERATE_SERIES(1)", "GENERATE_SERIES(1, 5, 1, 1)", "STRING_SPLIT(g.n)", "STRING_SPLIT(g.n, ',', 1, 1)", "REGEXP_MATCHES(g.n)", "REGEXP_SPLIT_TO_TABLE(g.n, 'a', 'i', 1)"];

    /// <summary>A window with a subquery over the call, beside another fault. The server refuses the one written first.</summary>
    private static readonly string[] Windows =
    [
        "CREATE PROCEDURE dbo.{1} AS SELECT ROW_NUMBER() OVER (ORDER BY (SELECT COUNT(*) FROM {0} AS q), ABS(g.x)) AS z FROM dbo.g AS g;", "CREATE PROCEDURE dbo.{1} AS SELECT ROW_NUMBER() OVER (PARTITION BY (SELECT COUNT(*) FROM {0} AS q), ABS(g.x) ORDER BY g.id) AS z FROM dbo.g AS g;",
        "CREATE VIEW dbo.{1} AS SELECT ROW_NUMBER() OVER (ORDER BY ABS(g.x), (SELECT COUNT(*) FROM {0} AS q)) AS z FROM dbo.g AS g;",
    ];

    /// <summary>What may stand after or before a call that goes unsaid, each a fault of its own.</summary>
    private static readonly string[] Beside =
    [
        "CREATE PROCEDURE dbo.{1} AS SELECT ABS(g.x) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;", "CREATE PROCEDURE dbo.{1} AS SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q WHERE g.d = 1;", "CREATE PROCEDURE dbo.{1} AS SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q; SELECT ABS(g.x) AS z FROM dbo.g AS g;",
        "CREATE PROCEDURE dbo.{1} AS SELECT ABS(g.x) AS z FROM dbo.g AS g; SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q;", "CREATE PROCEDURE dbo.{1} AS SELECT g.id FROM dbo.g AS g INNER JOIN dbo.g AS h ON h.d = 1 CROSS APPLY {0} AS q;", "CREATE PROCEDURE dbo.{1} AS SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q ORDER BY 99;",
        "CREATE PROCEDURE dbo.{1} AS SELECT ROW_NUMBER() OVER (ORDER BY (SELECT ABS(g.x) FROM dbo.g AS g CROSS APPLY {0} AS q)) AS z;", "CREATE VIEW dbo.{1} AS SELECT ABS(g.x) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "CREATE VIEW dbo.{1} AS SELECT g.id AS z, 1 AS z FROM dbo.g AS g CROSS APPLY {0} AS q;", "CREATE FUNCTION dbo.{1} () RETURNS TABLE AS RETURN SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q WHERE g.d = 1;", "CREATE FUNCTION dbo.{1} () RETURNS TABLE AS RETURN SELECT g.id AS z, 1 AS z FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "CREATE FUNCTION dbo.{1} () RETURNS int AS BEGIN RETURN (SELECT MAX(ABS(g.x)) FROM dbo.g AS g CROSS APPLY {0} AS q); END;", "CREATE TRIGGER dbo.{1} ON dbo.g AFTER INSERT AS SELECT ABS(g.x) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;",

        // An error of a table variable's columns, which comes whatever the module names.
        "CREATE PROCEDURE dbo.{1} AS SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q; DECLARE @t TABLE (id int, id int); SELECT id FROM dbo.none;",

        // The window holds nothing else, and the fault is after it.
        "CREATE PROCEDURE dbo.{1} AS SELECT ROW_NUMBER() OVER (ORDER BY (SELECT COUNT(*) FROM {0} AS q)) AS z, ABS(g.x) AS y FROM dbo.g AS g;", "CREATE VIEW dbo.{1} AS SELECT SUM(ABS(g.x)) OVER (PARTITION BY (SELECT COUNT(*) FROM {0} AS q)) AS z FROM dbo.g AS g;",
        .. Windows,
    ];

    [Fact]
    public async Task A_fault_after_a_call_that_goes_unsaid_is_named_unless_another_comes_first()
    {
        await server.RequireAsync();
        var unsaid = server.Those(Unsaid);
        var definitions = Beside.SelectMany(p => unsaid.Concat(server.Those(Miscounted)).Select(c => p.Replace("{0}", c, StringComparison.Ordinal)))
            .Concat(Windows.Concat(Beside.Where(p => p.Contains("OVER (ORDER BY (SELECT ABS", StringComparison.Ordinal))).SelectMany(p => Refused.Where(c => server.HasAllIn(c.Call)).Select(c => p.Replace("{0}", c.Call, StringComparison.Ordinal))))
            .Select((d, i) => d.Replace("{1}", string.Create(CultureInfo.InvariantCulture, $"m{i}"), StringComparison.Ordinal)).ToList();
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Schema, TestContext.Current.CancellationToken);
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        var messages = RefusedModules.Messages(Schema, definitions, 170).ToDictionary(m => m[..m.IndexOf(':', StringComparison.Ordinal)]);
        var warned = RefusedModules.Warned(Schema, definitions, 170);
        var (plain, hedged, untrue) = (0, 0, new List<string>());
        foreach (var (i, definition) in definitions.Index())
        {
            var module = string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}");
            var error = await RefusedModules.FirstError(session, definition, TestContext.Current.CancellationToken);
            var isHedged = messages.TryGetValue(module, out var message) && message.Contains("unless it finds another error first", StringComparison.Ordinal);
            if (error is null || !warned.TryGetValue(module, out var said) || (!isHedged && said != error))
                untrue.Add($"{definition}: the server gives {error}, haruspex {message}");
            else if (isHedged)
                hedged++;
            else
                plain++;
        }

        Assert.True(untrue.Count == 0, string.Join('\n', untrue));

        // The three places before a call that goes unsaid are plain, the last of them in the call's own window. They aren't beside a call with a wrong number of arguments, whose error is the first of all.
        // In a window with a call that is refused, whichever of the two stands first is plain.
        Assert.Equal((3 * unsaid.Length) + (Windows.Length * Refused.Count(c => server.HasAllIn(c.Call))), plain);
        Assert.Equal(definitions.Count - plain, hedged);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(130)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Each_argument_s_type_is_refused_as_haruspex_says(int level) =>
        await RefusedModules.Compared(server, Schema, [.. Calls.Where(c => Taken(c.Call, level)).SelectMany(c => Values.Select(v => Statement(From, c.Call.Replace("{0}", v, StringComparison.Ordinal))))], level, 100);

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_refused_call_is_named_where_the_server_names_it(int level)
    {
        // Below its level a function is a name that isn't there, and what it is given isn't looked at.
        var calls = Refused.Where(c => c.From <= level).Select(c => c.Call).ToList();
        var absent = Refused.Where(c => c.From > level).Select(c => Statement(From, c.Call));
        await RefusedModules.Compared(server, Schema, [.. Places.SelectMany(p => calls.Select(c => p.Replace("{0}", c, StringComparison.Ordinal))), .. absent], level, 0);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_an_argument_holds_is_refused_before_the_call(int level) =>
        await RefusedModules.Compared(server, Schema, [.. Around.SelectMany(c => Inner.Select(i => Statement(From, c.Call.Replace("{0}", i, StringComparison.Ordinal))))], level, 0);

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_flag_and_a_step_are_worked_out_as_the_server_does(int level)
    {
        var flags = Flags.SelectMany(f => new[] { $"STRING_SPLIT(g.n, ',', {f})", $"GENERATE_SERIES(1, 5, {f})", $"GENERATE_SERIES({f}, 5)" });

        // A decimal beside a numeric is refused (5373) and goes unsaid (What_else_is_refused_in_an_argument_goes_unsaid).
        var series = Ends.SelectMany(a => Ends.Where(b => !(Decimals.Contains(a) && Numerics.Contains(b)) && !(Numerics.Contains(a) && Decimals.Contains(b))).SelectMany(b => Steps.Select(s => $"GENERATE_SERIES({a}, {b}, {s})")));
        await RefusedModules.Compared(server, Schema, [.. flags.Concat(series).Concat(Digits).Select(c => Statement(From, c))], level, 100);
    }

    [Fact]
    public async Task What_else_is_refused_in_an_argument_goes_unsaid()
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Schema, TestContext.Current.CancellationToken);
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);

        // A table that isn't there after the call leaves the call refused; nothing is said over a missing name.
        string[] statements = [.. server.Those(Unsaid).Select(c => From.Replace("{0}", c, StringComparison.Ordinal)), .. Refused.Where(c => server.HasAllIn(c.Call)).Select(c => $"SELECT g.id FROM dbo.g AS g CROSS APPLY {c.Call} AS q CROSS JOIN dbo.none AS o;")];
        Assert.DoesNotContain(null, await RefusedModules.EachStatement(session, statements, TestContext.Current.CancellationToken));
        Assert.Empty(RefusedModules.Warned(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), 170));
    }

    /// <summary>Whether the level's grammar has the call: below 130 a <c>WITH</c> after <c>OPENJSON</c> is a syntax error.</summary>
    private static bool Taken(string call, int level) => level >= 130 || !call.Contains("WITH (", StringComparison.Ordinal);

    private static string Statement(string place, string call) => "DECLARE @i int = 1; " + place.Replace("{0}", call, StringComparison.Ordinal);
}

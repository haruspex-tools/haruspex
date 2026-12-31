using System.Data.Common;
using System.Globalization;
using System.Xml.Linq;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// Which reads of one row by a whole unique key a hint, or a view's TOP, makes a scan that returns the row twice, and which locks prevent it
// (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md).
public partial class GuaranteeObservationTests
{
    private const string Once = "id,qty: 1,10";
    private const string Twice = "id,qty: 1,10;1,99999";
    private const string None = "id,qty: ";
    private const string Ended = "1205";

    /// <summary>What each of <paramref name="bodies"/> returns while row 1 moves along the index it may scan, or row 3 behind it, one after another in one database.</summary>
    private async Task<string[]> Looked(string[] bodies, bool waits, bool behind = false, params string[] setup)
    {
        await using var scratch = await Stock(versions: false);
        foreach (var statement in setup)
            await scratch.ExecuteAsync(statement, Token);

        var seen = new List<string>();
        foreach (var body in bodies)
        {
            await scratch.ExecuteAsync("UPDATE dbo.stock SET qty = id * 10 WHERE id <= 3;", Token);
            await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.look @key int = 1 AS SET NOCOUNT ON; SET XACT_ABORT ON; {body};", Token);
            var returned = behind
                ? await MovedDuring(scratch, waits, "EXEC dbo.look 3;", "SET qty = 1 WHERE id = 3")
                : await MovedDuring(scratch, waits);
            seen.Add($"{body}\n{(returned.Contains(Ended, StringComparison.Ordinal) ? Ended : returned)}");
        }

        return [.. seen];
    }

    private static string[] Each(string[] bodies, string returned) => [.. bodies.Select(b => $"{b}\n{returned}")];

    [Fact]
    public async Task A_hint_that_scans_returns_a_row_twice()
    {
        string[] hints = ["INDEX(ix_qty)", "INDEX(uq_code, ix_qty)", "FORCESCAN", "INDEX(ix_qty), READCOMMITTEDLOCK"];
        string[] bodies =
        [
            .. hints.Select(h => $"SELECT s.id, s.qty FROM dbo.stock AS s WITH ({h}) WHERE s.code = 1"),
            "SELECT s.id, s.qty FROM dbo.stock AS s WITH (FORCESEEK(ix_qty (qty))) WHERE s.code = 1 AND s.qty > 0",
        ];

        Assert.Equal(Each(bodies, Twice), await Looked(bodies, waits: true));
    }

    /// <summary>
    /// The scan has passed row 1, whose <c>code</c> is 1, when another session hands that key to a row further along the index. The first of the two rows is
    /// all that <c>TOP (1)</c> returns.
    /// </summary>
    [Theory]
    [InlineData("SET code = -1 WHERE id = 1; UPDATE dbo.stock SET code = 1 WHERE id = 5", "5,50")]
    [InlineData("SET qty = 10 WHERE id = 1; DELETE dbo.stock WHERE id = 1; INSERT INTO dbo.stock (id, code, qty) VALUES (99999, 1, 99999)", "99999,99999")]
    public async Task A_scan_returns_two_rows_for_a_key_that_another_session_gives_to_another_row(string write, string other)
    {
        // TOP (1) stops at row 1, before the row that the scan would wait for.
        Assert.Equal($"{Once};{other}", await Returned("SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = 1", waits: true));
        Assert.Equal($"{Once};{other}", await Returned("SELECT s.id, s.qty FROM dbo.pick AS p LEFT JOIN dbo.stock AS s ON s.code = p.code WHERE p.id = 1", waits: true));
        Assert.Equal(Once, await Returned("SELECT TOP (1) s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = 1", waits: false));

        async Task<string> Returned(string lookup, bool waits)
        {
            await using var scratch = await Stock(versions: false);
            await scratch.ExecuteAsync($"CREATE PROCEDURE dbo.look AS SET NOCOUNT ON; {lookup};", Token);
            return await MovedDuring(scratch, waits, move: write);
        }
    }

    /// <summary>The three ways that a body fills a table of its own with <paramref name="query"/>'s <c>id</c> and <c>qty</c>, each followed by a read of it.</summary>
    private static string[] Filling(string query) =>
    [
        $"CREATE TABLE #t (id int, qty int); INSERT #t (id, qty) {query}; SELECT t.id, t.qty FROM #t AS t",
        $"DECLARE @t TABLE (id int, qty int); INSERT @t (id, qty) {query}; SELECT t.id, t.qty FROM @t AS t",
        $"SELECT x.id, x.qty INTO #t FROM ({query}) AS x; SELECT t.id, t.qty FROM #t AS t",
    ];

    /// <summary>A body's own table keeps what the query that filled it met, so a lookup that a scan meets twice leaves two rows there, and so does an outer join by a column.</summary>
    [Fact]
    public async Task A_lookup_that_meets_its_row_twice_leaves_two_rows_in_the_table()
    {
        string[] bodies =
        [
            .. Filling("SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = 1"),
            .. Filling("SELECT s.id, s.qty FROM dbo.pick AS p LEFT JOIN dbo.stock AS s ON s.code = p.code WHERE p.id = 1"),
        ];

        Assert.Equal(Each(bodies, Twice), await Looked(bodies, waits: true));
    }

    /// <summary>A plain lookup by a key, and <c>TOP (1)</c> even over a scan, leave one row.</summary>
    [Fact]
    public async Task A_lookup_that_is_sought_or_top_1_leaves_one_row_in_the_table()
    {
        string[] bodies =
        [
            .. Filling("SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @key"),
            .. Filling("SELECT TOP (1) s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = 1"),
            "CREATE TABLE #t (id int, qty int); INSERT TOP (1) #t (id, qty) SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = 1; SELECT t.id, t.qty FROM #t AS t",
        ];

        Assert.Equal(Each(bodies, Once), await Looked(bodies, waits: false));
    }

    /// <summary>An aggregate over a scan that meets its row twice counts it twice, and leaves one row.</summary>
    [Fact]
    public async Task An_aggregate_over_a_row_met_twice_leaves_one_row_in_the_table()
    {
        var bodies = Filling("SELECT COUNT(*) AS id, MAX(s.qty) AS qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = 1");

        Assert.Equal(Each(bodies, "id,qty: 2,99999"), await Looked(bodies, waits: true));
    }

    [Fact]
    public async Task A_hint_on_a_join_or_the_statement_that_scans_returns_a_row_twice()
    {
        // The last reads through an inline function, which the hint reaches too.
        string[] bodies =
        [
            .. new[]
            {
                ("INNER HASH JOIN", ""),
                ("INNER MERGE JOIN", ""),
                ("JOIN", "OPTION (HASH JOIN)"),
                ("JOIN", "OPTION (LOOP JOIN, HASH JOIN, TABLE HINT(s, INDEX(ix_qty)))"),
                ("JOIN", "OPTION (TABLE HINT(s, FORCESCAN))"),
            }.Select(h => $"SELECT p.id, s.qty FROM dbo.pick AS p {h.Item1} dbo.stock AS s ON s.code = p.code WHERE p.id = 1 {h.Item2}"),
            "SELECT p.id, x.qty FROM dbo.pick AS p CROSS APPLY dbo.one(p.code) AS x WHERE p.id = 1 OPTION (HASH JOIN)",
        ];

        Assert.Equal(
            Each(bodies, Twice),
            await Looked(bodies, waits: true, setup: "CREATE FUNCTION dbo.one (@code int) RETURNS TABLE AS RETURN SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code;"));
    }

    [Fact]
    public async Task A_hint_that_fixes_the_order_of_joins_returns_a_row_twice()
    {
        // The table looked up is written first, so it is read first, whole. Without the hint the server begins with the other.
        const string read = "SELECT s.id, s.qty FROM dbo.stock AS s";
        string[] bodies =
        [
            $"{read} INNER LOOP JOIN dbo.pick AS p ON s.code = p.code WHERE p.id = 1",
            $"{read} JOIN dbo.pick AS p ON s.code = p.code WHERE p.id = 1 OPTION (LOOP JOIN, FORCE ORDER)",
        ];
        string[] without = [$"{read} JOIN dbo.pick AS p ON s.code = p.code WHERE p.id = 1 OPTION (LOOP JOIN)"];

        Assert.Equal(Each(bodies, Twice), await Looked(bodies, waits: true));
        Assert.Equal(Each(without, Once), await Looked(without, waits: false));
    }

    [Fact]
    public async Task A_hint_on_one_join_has_the_whole_statement_scan()
    {
        // The hint is in a subquery. The read waits for the row another session holds, which one that seeks never meets.
        const string read = "SELECT s.id, s.qty FROM dbo.stock AS s JOIN dbo.pick AS p ON s.code = p.code WHERE p.id = 1 AND EXISTS (SELECT 1 FROM dbo.pick AS a {0} JOIN dbo.pick AS b ON b.id = a.id WHERE a.id = 1)";
        string[] hinted = [string.Format(CultureInfo.InvariantCulture, read, "INNER LOOP")];
        string[] plain = [string.Format(CultureInfo.InvariantCulture, read, "INNER")];

        Assert.Equal(Each(hinted, Once), await Looked(hinted, waits: true));
        Assert.Equal(Each(plain, Once), await Looked(plain, waits: false));
    }

    [Fact]
    public async Task A_hint_that_names_no_way_to_read_a_table_leaves_a_lookup_by_key_a_seek()
    {
        string[] hints = ["INDEX(uq_code)", "FORCESEEK(uq_code (code))", "FORCESEEK", "ROWLOCK", "UPDLOCK", "HOLDLOCK"];
        // cspell:disable
        string[] options =
        [
            "LOOP JOIN", "FAST 1", "RECOMPILE", "MAXDOP 1", "HASH GROUP", "OPTIMIZE FOR UNKNOWN", "TABLE HINT(s, FORCESEEK)",
            "USE HINT ('FORCE_LEGACY_CARDINALITY_ESTIMATION')", "USE HINT ('DISABLE_OPTIMIZER_ROWGOAL')",
        ];
        // cspell:enable
        const string read = "SELECT p.id, s.qty FROM dbo.pick AS p JOIN dbo.stock AS s";
        string[] bodies =
        [
            .. hints.Select(h => $"{read} WITH ({h}) ON s.code = p.code WHERE p.id = 1"),
            .. options.Select(o => $"{read} ON s.code = p.code WHERE p.id = 1 OPTION ({o})"),
        ];

        Assert.Equal(Each(bodies, Once), await Looked(bodies, waits: false));
    }

    // ---- reads with no hint ------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_inner_join_of_three_tables_can_return_a_row_twice()
    {
        const string from = "SELECT s.id, s.qty FROM dbo.stock AS s";
        const string on = "JOIN dbo.pick AS p ON s.code = p.code";
        string[] twice = [$"{from} {on} JOIN dbo.other AS o ON o.id = p.id WHERE p.id = 1", "SELECT s.id, s.qty FROM dbo.other AS o JOIN dbo.pick AS p ON o.id = p.id CROSS APPLY (SELECT t.id, t.qty FROM dbo.stock AS t WHERE t.code = p.code) AS s WHERE p.id = 1"];
        string[] once = [$"{from} {on} WHERE p.id = 1", "SELECT s.id, s.qty FROM dbo.pick AS p CROSS APPLY (SELECT t.id, t.qty FROM dbo.stock AS t WHERE t.code = p.code) AS s WHERE p.id = 1"];

        Assert.Equal(Each(twice, Twice), await Looked(twice, waits: true, setup: Few));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: Few));
    }

    private const string Outer = " FROM dbo.pick AS p";

    [Fact]
    public async Task An_outer_join_by_a_key_compared_with_a_column_returns_the_row_twice()
    {
        string[] twice =
        [
            $"SELECT p.id, s.qty{Outer} LEFT JOIN dbo.stock AS s ON s.code = p.code WHERE p.id = 1",
            "SELECT p.id, s.qty FROM dbo.stock AS s RIGHT JOIN dbo.pick AS p ON s.code = p.code WHERE p.id = 1",
            $"SELECT p.id, s.qty{Outer} LEFT JOIN dbo.every AS s ON s.code = p.code WHERE p.id = 1",
        ];
        string[] once = [$"SELECT p.id, s.qty{Outer} LEFT JOIN dbo.stock AS s ON s.code = @key WHERE p.id = 1", $"SELECT TOP (1) p.id, s.qty{Outer} LEFT JOIN dbo.stock AS s ON s.code = @key WHERE p.id = 1"];
        string[] setup = [.. Few, "CREATE VIEW dbo.every AS SELECT s.code, s.qty FROM dbo.stock AS s;"];

        Assert.Equal(Each(twice, Twice), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    [Fact]
    public async Task An_apply_by_a_key_compared_with_a_column_returns_the_outer_row_twice()
    {
        static string Applied(string apply) => $"SELECT p.id, x.qty{Outer} {apply} AS x WHERE p.id = 1";
        string[] twice =
        [
            Applied("OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = p.code)"),
            Applied("OUTER APPLY dbo.one(p.code)"),
            Applied("CROSS APPLY (SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = p.code)"),
        ];
        string[] once = [Applied("OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @key)"), Applied("OUTER APPLY dbo.one(@key)")];
        string[] setup = [.. Few, "CREATE FUNCTION dbo.one (@code int) RETURNS TABLE AS RETURN SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code;"];

        Assert.Equal(Each(twice, Twice), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    /// <summary>The server drops an aggregate over the row an <c>APPLY</c> looks up, and never a <c>TOP (1)</c>, over that aggregate either. LOOP, HASH and MERGE JOIN hints made no difference to that.</summary>
    [Theory]
    [InlineData(130)]
    [InlineData(170)]
    public async Task A_top_1_that_an_apply_runs_for_each_row_gives_one_row_where_an_aggregate_gives_it_twice(int level)
    {
        static string Applied(string apply) => $"SELECT p.id, x.qty{Outer} CROSS APPLY ({apply}) AS x WHERE p.id = 1";
        const string by = "FROM dbo.stock AS s WHERE s.code = p.code";
        string[] twice = [Applied($"SELECT MAX(s.qty) AS qty {by}")];
        string[] once =
        [
            Applied($"SELECT TOP (1) s.qty {by}"),
            Applied($"SELECT TOP (1) MAX(s.qty) AS qty {by}"),
            Applied($"SELECT TOP (1) (SELECT MAX(s.qty) {by}) AS qty FROM dbo.pick AS k"),
            Applied($"SELECT s.qty {by} ORDER BY s.qty OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY"),
            Applied("SELECT f.qty FROM dbo.first_one AS f WITH (FORCESCAN) WHERE f.code = p.code"),
        ];
        string[] setup = [.. Kind("neither", level), "CREATE VIEW dbo.first_one AS SELECT TOP (1) s.id, s.code, s.qty FROM dbo.stock AS s WHERE s.code = 1;"];

        Assert.Equal(Each(twice, Twice), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    [Fact]
    public async Task A_scalar_subquery_by_a_key_compared_with_a_column_returns_the_outer_row_twice()
    {
        const string by = "FROM dbo.stock AS s WHERE s.code = p.code";
        string[] twice =
        [
            Valued($"(SELECT s.qty {by})"),
            Valued($"ISNULL((SELECT s.qty {by}), 0)"),
            Valued($"(SELECT MAX(s.qty) {by})"),
            Valued($"(SELECT DISTINCT s.qty {by})"),
            Valued($"(SELECT s.qty {by} GROUP BY s.qty)"),
            $"SELECT MAX(p.id) AS id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = MAX(p.code)) AS qty{Outer}",
            "SELECT x.id, x.qty FROM dbo.with_stock AS x WHERE x.id = 1",
        ];
        string[] once = [Valued("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @key)"), Valued("(SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = @key)")];
        string[] setup = [.. Few, $"CREATE VIEW dbo.with_stock AS {Valued($"(SELECT s.qty {by})").Replace(" WHERE p.id = 1", ";", StringComparison.Ordinal)}"];

        Assert.Equal(Each(twice, Twice), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    [Fact]
    public async Task A_group_by_of_a_key_gives_the_group_twice_for_a_subquery_in_its_where()
    {
        const string where = $"{Outer} WHERE p.id = 1 AND ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = p.code), 1) > 0";
        string[] grouped = [$"SELECT p.id, 10 AS qty{where} GROUP BY p.id", $"SELECT p.id, MAX(p.code) * 10 AS qty{where} GROUP BY p.id"];
        string[] whole = [$"SELECT MAX(p.id) AS id, MAX(p.code) * 10 AS qty{where}"];

        Assert.Equal(Each(grouped, "id,qty: 1,10;1,10"), await Looked(grouped, waits: true, setup: Few));
        Assert.Equal(Each(whole, Once), await Looked(whole, waits: true, setup: Few));
    }

    /// <summary>A body that reads every pick and returns the first.</summary>
    private static string OfMany(string qty, string apply = "", string from = Outer) => $"SELECT p.id, {qty} AS qty INTO #read{from} {apply}; SELECT r.id, r.qty FROM #read AS r WHERE r.id = 1";

    [Fact]
    public async Task The_json_of_a_lookup_by_a_column_can_hold_the_row_twice()
    {
        const string by = "FROM dbo.stock AS s WHERE s.code = p.code";
        string[] twice =
        [
            OfMany($"(SELECT s.qty {by} FOR JSON PATH)"),
            OfMany($"(SELECT s.qty {by} FOR JSON AUTO)"),
            OfMany("dbo.listed(p.code)"),
            OfMany("x.qty", "CROSS APPLY dbo.listed_inline(p.code) AS x"),
            OfMany("p.qty", from: " FROM dbo.with_list AS p"),
        ];
        string[] stopped = [OfMany($"(SELECT TOP (1) s.qty {by} FOR JSON PATH)")];
        string[] sought = [OfMany("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @key FOR JSON PATH)")];

        Assert.Equal(Each(twice, """id,qty: 1,[{"qty":10},{"qty":99999}]"""), await Looked(twice, waits: true, setup: Many));
        Assert.Equal(Each(stopped, """id,qty: 1,[{"qty":10}]"""), await Looked(stopped, waits: true, setup: Many));
        Assert.Equal(Each(sought, """id,qty: 1,[{"qty":10}]"""), await Looked(sought, waits: false, setup: Many));
    }

    [Fact]
    public async Task A_key_compared_with_a_variable_is_sought_beside_many_rows()
    {
        const string key = "WHERE s.code = @key";
        const string each = "FROM dbo.pick AS p WHERE p.code = s.code";
        string[] sought =
        [
            $"SELECT s.id, s.qty FROM dbo.stock AS s {key} AND EXISTS (SELECT 1 {each})",
            $"SELECT s.id, s.qty FROM dbo.stock AS s {key} AND s.code IN (SELECT p.code FROM dbo.pick AS p)",
            $"SELECT s.id, s.qty FROM dbo.stock AS s {key} AND (SELECT COUNT(*) {each}) > 0",
            $"SELECT s.id, s.qty FROM dbo.stock AS s CROSS APPLY (SELECT COUNT(*) AS n {each}) AS x {key} AND x.n > 0",
            $"SELECT s.id, s.qty FROM dbo.stock AS s CROSS JOIN (SELECT COUNT(*) AS n FROM dbo.pick) AS x {key} AND x.n > 0",
            $"SELECT MIN(p.id) AS id, (SELECT s.qty FROM dbo.stock AS s {key}) AS qty FROM dbo.pick AS p",
            $"SELECT s.code AS id, MAX(s.qty) AS qty FROM dbo.stock AS s {key} AND EXISTS (SELECT 1 {each}) GROUP BY s.code",
        ];

        Assert.Equal(Each(sought, Once), await Looked(sought, waits: false, setup: Many));
    }

    [Fact]
    public async Task An_inline_function_that_looks_a_row_up_by_its_argument_gives_the_callers_row_twice()
    {
        // The lookup is in the function's WHERE, or in what it selects where the caller filters by that.
        const string lookup = "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code)";
        const string joined = $"SELECT p.id, 10 AS qty{Outer} CROSS APPLY dbo.selected(p.code) AS x JOIN dbo.other AS o ON o.id = 1 AND x.qty > 0 WHERE p.id = 1";
        string[] twice = [$"SELECT p.id, 10 AS qty{Outer} CROSS APPLY dbo.filtered(p.code) AS x WHERE p.id = 1", joined];
        string[] once = [$"SELECT p.id, x.qty{Outer} CROSS APPLY dbo.selected(p.code) AS x WHERE p.id = 1"];
        string[] setup = [.. Few, $"CREATE FUNCTION dbo.filtered (@code int) RETURNS TABLE AS RETURN SELECT 1 AS one WHERE ISNULL({lookup}, 1) > 0;", $"CREATE FUNCTION dbo.selected (@code int) RETURNS TABLE AS RETURN SELECT {lookup} AS qty;"];

        Assert.Equal(Each(twice, "id,qty: 1,10;1,10"), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    [Fact]
    public async Task A_security_policy_whose_predicate_has_a_lookup_in_a_subquery_gives_a_row_twice()
    {
        string[] setup =
        [
            .. Few,
            "CREATE FUNCTION dbo.seen (@code int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code), 1) > 0;",
            "CREATE SECURITY POLICY dbo.policy ADD FILTER PREDICATE dbo.seen(code) ON dbo.pick WITH (STATE = ON);",
        ];
        string[] bodies = [$"SELECT p.id, 10 AS qty{Outer} WHERE p.id = 1"];

        Assert.Equal(Each(bodies, "id,qty: 1,10;1,10"), await Looked(bodies, waits: true, setup: setup));
    }

    // ---- a table with a columnstore index, or one an indexed view reads --------------------------------------------------------

    private const string Columns = "CREATE NONCLUSTERED COLUMNSTORE INDEX ix_columns ON dbo.stock (id);";

    private static readonly string[] Viewed =
    [
        "CREATE VIEW dbo.stocked WITH SCHEMABINDING AS SELECT s.id, s.qty, s.code FROM dbo.stock AS s;",
        "CREATE UNIQUE CLUSTERED INDEX ix_stocked ON dbo.stocked (qty, code);",
    ];

    /// <summary>A second table, with a foreign key to it that the server trusts, so that a view of the join answers a query of <c>dbo.stock</c> alone too.</summary>
    private static readonly string[] Depots =
    [
        "CREATE TABLE dbo.depot (id int NOT NULL PRIMARY KEY, name varchar(20) NOT NULL); INSERT dbo.depot VALUES (1, 'north'), (2, 'south');",
        "ALTER TABLE dbo.stock ADD depot_id int NOT NULL DEFAULT 1 REFERENCES dbo.depot (id);",
    ];

    private static readonly string[] ViewedJoined =
    [
        .. Depots,
        "CREATE VIEW dbo.stocked WITH SCHEMABINDING AS SELECT s.id, s.qty, s.code, s.depot_id, d.name FROM dbo.stock AS s JOIN dbo.depot AS d ON d.id = s.depot_id;",
        "CREATE UNIQUE CLUSTERED INDEX ix_stocked ON dbo.stocked (qty, id);",
    ];

    /// <summary>The same table stored as columns, whose keys are then both nonclustered.</summary>
    private static readonly string[] Stored =
    [
        "DROP TABLE dbo.stock;",
        "CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY NONCLUSTERED, qty int NOT NULL, code int NOT NULL CONSTRAINT uq_code UNIQUE, pad char(200) NOT NULL DEFAULT 'x', INDEX ix_qty (qty) INCLUDE (code), INDEX ix_columns CLUSTERED COLUMNSTORE);",
        "INSERT dbo.stock (id, qty, code) SELECT value, value * 10, value FROM GENERATE_SERIES(1, 150);",
    ];

    private static string[] Kind(string kind, int level, params string[] more) =>
    [
        .. Few,
        .. kind switch
        {
            "columnstore" => [Columns],
            "stored as columns" => Stored,
            "indexed view" => Viewed,
            "indexed view of a join" => ViewedJoined,
            _ => [],
        },
        .. more,
        $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};",
    ];

    private const string PlainLookup = "SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @key";
    private const string MoreThanPlain = $"{PlainLookup} AND (SELECT COUNT(*) FROM dbo.pick) > 0";

    [Theory]
    [InlineData("columnstore")]
    [InlineData("indexed view")]
    public async Task A_columnstore_index_or_an_indexed_view_has_a_key_compared_with_a_variable_scanned(string kind)
    {
        Assert.Equal(Each([MoreThanPlain], Twice), await Looked([MoreThanPlain], waits: true, setup: Kind(kind, await server.TopLevelAsync())));
        Assert.Equal(Each([MoreThanPlain], None), await Looked([MoreThanPlain], waits: true, behind: true, setup: Kind(kind, await server.TopLevelAsync())));
        Assert.Equal(Each([MoreThanPlain], Once), await Looked([MoreThanPlain], waits: false, setup: Kind("neither", await server.TopLevelAsync())));
    }

    /// <summary>haruspex claims one row at most of each of these over such a table, and rests it on what the server was seen to do alone.</summary>
    [Theory]
    [InlineData("columnstore", 160)]
    [InlineData("columnstore", 170)]
    [InlineData("stored as columns", 160)]
    [InlineData("stored as columns", 170)]
    [InlineData("indexed view", 160)]
    [InlineData("indexed view", 170)]
    [InlineData("indexed view of a join", 160)]
    [InlineData("indexed view of a join", 170)]
    public async Task A_plain_lookup_is_sought_whatever_the_table_and_whatever_it_is_read_through(string kind, int level)
    {
        // cspell:disable
        string[] options =
        [
            "RECOMPILE", "LOOP JOIN", "FAST 1", "MAXDOP 1", "OPTIMIZE FOR UNKNOWN", "USE HINT ('FORCE_LEGACY_CARDINALITY_ESTIMATION')", "USE HINT ('DISABLE_OPTIMIZER_ROWGOAL')",
        ];
        string[] bodies =
        [
            PlainLookup,
            "SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.id = @key",
            "SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = 1",
            $"{PlainLookup} AND (s.qty > 0 OR s.pad LIKE 'x%')",
            "SELECT DISTINCT s.id, ISNULL(s.qty, 0) AS qty FROM dbo.stock AS s WHERE s.code = @key ORDER BY s.id",
            "SELECT s.id, MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = @key GROUP BY s.id HAVING MAX(s.qty) > 0",
            "SELECT TOP (5) s.id, s.qty FROM dbo.stock AS s WHERE s.code = @key ORDER BY s.pad",
            $"{PlainLookup} ORDER BY s.pad OFFSET 0 ROWS",
            "SELECT e.id, e.qty FROM dbo.every AS e WHERE e.code = @key",
            "SELECT e.id, e.qty FROM dbo.every_again AS e WHERE e.code = @key",
            "SELECT s.id, s.qty FROM dbo.same AS s WHERE s.code = @key",
            "SELECT o.id, o.qty FROM dbo.one(@key) AS o",
            "SELECT d.id, d.qty FROM (SELECT s.id, s.qty, s.code FROM dbo.stock AS s) AS d WHERE d.code = @key",
            "WITH c AS (SELECT s.id, s.qty, s.code FROM dbo.stock AS s) SELECT c.id, c.qty FROM c WHERE c.code = @key",
            .. options.Select(o => $"{PlainLookup} OPTION ({o})"),
        ];
        // cspell:enable
        var setup = Kind(
            kind,
            level,
            "CREATE VIEW dbo.every AS SELECT s.id, s.qty, s.code FROM dbo.stock AS s;",
            "CREATE VIEW dbo.every_again AS SELECT e.id, e.qty, e.code FROM dbo.every AS e WHERE e.qty >= 0;",
            "CREATE SYNONYM dbo.same FOR dbo.stock;",
            "CREATE FUNCTION dbo.one (@code int) RETURNS TABLE AS RETURN SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @code;");

        Assert.Equal(Each(bodies, Once), await Looked(bodies, waits: false, setup: setup));
    }

    /// <summary>A lookup through a CTE is read as the CTE's query put in place: by a seek, once or twice in one statement, unless <c>FORCESCAN</c> on the CTE's name has it scanned.</summary>
    [Fact]
    public async Task A_lookup_through_a_cte_is_the_lookup_written_out()
    {
        const string one = $"WITH c AS ({PlainLookup})";
        string[] sought =
        [
            $"{one} SELECT c.id, c.qty FROM c",
            $"WITH b AS ({PlainLookup}), c AS (SELECT b.id, b.qty FROM b) SELECT c.id, c.qty FROM c",
            $"{one} SELECT c.id, c.qty FROM c CROSS JOIN c AS d",
            $"{one} SELECT c.id, c.qty FROM c JOIN c AS d ON d.id = c.id",
            $"{one} SELECT c.id, c.qty FROM c CROSS JOIN (SELECT TOP (1) p.id FROM dbo.pick AS p) AS o",
            $"{one} SELECT c.id, c.qty FROM c WITH (READPAST)",
            $"{one} SELECT c.id, c.qty FROM c WITH (ROWLOCK)",

            // The server takes no notice of an index named there, which on the table itself has it scanned.
            $"{one} SELECT c.id, c.qty FROM c WITH (INDEX(ix_qty))",
        ];
        string[] scanned = [$"{one} SELECT c.id, c.qty FROM c WITH (FORCESCAN)", $"WITH b AS ({PlainLookup}), c AS (SELECT b.id, b.qty FROM b) SELECT c.id, c.qty FROM c WITH (FORCESCAN)"];

        Assert.Equal(Each(sought, Once), await Looked(sought, waits: false));
        Assert.Equal(Each(scanned, Twice), await Looked(scanned, waits: true));
    }

    private const string Looks = "(SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @key FOR JSON PATH) AS r";

    /// <summary>
    /// <c>FORCESCAN</c> on a CTE's name reaches a lookup in its column's subquery too, there or through a second CTE, so its array has the row twice. With <c>HOLDLOCK</c> beside it the scan and the
    /// move wait for each other and the server ends one of them, and an index named there is ignored.
    /// </summary>
    [Theory]
    [InlineData(130)]
    [InlineData(170)]
    public async Task A_scan_hint_on_a_cte_s_name_reaches_a_lookup_in_its_columns(int level)
    {
        static string[] Bodies(string hint) =>
        [
            $"WITH c AS (SELECT {Looks}) SELECT c.r FROM c{hint}",
            $"WITH c AS (SELECT {Looks} FROM dbo.other AS o WHERE o.id = 1) SELECT c.r FROM c{hint}",
            $"WITH b AS (SELECT {Looks}), c AS (SELECT b.r FROM b) SELECT c.r FROM c{hint}",
        ];
        const string once = """r: [{"id":1,"qty":10}]""";
        const string twice = """r: [{"id":1,"qty":10},{"id":1,"qty":99999}]""";
        var setup = Kind("neither", level);
        string[] sought = [.. Bodies(""), .. Bodies(" WITH (INDEX(ix_qty))"), .. Bodies(" WITH (HOLDLOCK)")];
        var scanned = Bodies(" WITH (FORCESCAN)");
        var held = Bodies(" WITH (FORCESCAN, HOLDLOCK)");

        Assert.Equal(Each(sought, once), await Looked(sought, waits: false, setup: setup));
        Assert.Equal(Each(scanned, twice), await Looked(scanned, waits: true, setup: setup));
        Assert.Equal(Each(held, Ended), await Looked(held, waits: true, setup: setup));
    }

    /// <summary>
    /// A <c>TOP (1)</c>, a <c>FETCH NEXT 1</c> or an aggregate with a <c>HAVING</c> inside a CTE or a view gives one row under a hint that scans, where the same lookup without it gives the row twice.
    /// </summary>
    [Theory]
    [InlineData(130)]
    [InlineData(170)]
    public async Task What_bounds_the_rows_inside_a_name_gives_one_row_under_a_scan(int level)
    {
        static string Scanned(string query) => $"WITH c AS ({query}) SELECT c.id, c.qty FROM c WITH (FORCESCAN)";
        const string from = "FROM dbo.stock AS s WHERE s.code = @key";
        string[] setup = [.. Kind("neither", level), "CREATE VIEW dbo.first_one AS SELECT TOP (1) s.id, s.code, s.qty FROM dbo.stock AS s WHERE s.code = 1;"];
        string[] twice = [Scanned($"SELECT s.id, s.qty {from}")];
        string[] aggregated = [Scanned($"SELECT MAX(s.id) AS id, MAX(s.qty) AS qty {from} HAVING COUNT(*) > 0")];
        string[] first =
        [
            Scanned($"SELECT TOP (1) s.id, s.qty {from}"),
            Scanned($"SELECT s.id, s.qty {from} ORDER BY (SELECT NULL) OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY"),
            "SELECT f.id, f.qty FROM dbo.first_one AS f WITH (FORCESCAN) WHERE f.code = @key",
        ];

        Assert.Equal(Each(twice, Twice), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(aggregated, "id,qty: 1,99999"), await Looked(aggregated, waits: true, setup: setup));
        Assert.Equal(Each(first, Once), await Looked(first, waits: false, setup: setup));
    }

    /// <summary>
    /// <c>NOLOCK</c> on a CTE's name has the subquery in its column read what another session has not committed. That such a read may give a row twice isn't seen here: it is documented, and
    /// haruspex rests on that (docs/decisions/0016-visible-read-uncommitted-drops-key-claims.md).
    /// </summary>
    [Theory]
    [InlineData(130)]
    [InlineData(170)]
    public async Task Nolock_on_a_cte_s_name_reads_what_is_not_committed_in_its_columns(int level)
    {
        await using var scratch = await Stock(versions: false);
        foreach (var statement in Kind("neither", level))
            await scratch.ExecuteAsync(statement, Token);
        await using var writer = await scratch.OpenAsync(Token);
        await using var reader = await scratch.OpenAsync(Token);
        await Read(writer, "BEGIN TRAN; UPDATE dbo.stock SET qty = 777 WHERE id = 1;");
        const string look = $"SET LOCK_TIMEOUT 500; DECLARE @key int = 1; WITH c AS (SELECT {Looks}) SELECT c.r FROM c";

        Assert.Equal("""r: [{"id":1,"qty":777}]""", await Read(reader, $"{look} WITH (NOLOCK);"));

        // Without it the read waits for the other session: 1222 is a wait for a lock that ran out.
        Assert.EndsWith("! 1222", await Read(reader, $"{look} WITH (ROWLOCK);"), StringComparison.Ordinal);
        await Read(writer, "ROLLBACK;");
    }

    /// <summary>Over a table that has a columnstore index or that an indexed view reads, a CTE's lookup is scanned in a query that is more than plain, as the lookup is written out.</summary>
    [Theory]
    [InlineData("columnstore")]
    [InlineData("indexed view")]
    public async Task A_lookup_through_a_cte_is_scanned_where_the_same_written_out_is(string kind)
    {
        const string one = $"WITH c AS ({PlainLookup})";
        string[] plain = [$"{one} SELECT c.id, c.qty FROM c", $"WITH b AS ({PlainLookup}), c AS (SELECT b.id, b.qty FROM b) SELECT c.id, c.qty FROM c WHERE c.qty > 0"];
        string[] more = [$"{one} SELECT c.id, c.qty FROM c WHERE (SELECT COUNT(*) FROM dbo.pick) > 0", $"WITH c AS ({MoreThanPlain}) SELECT c.id, c.qty FROM c"];

        Assert.Equal(Each(plain, Once), await Looked(plain, waits: false, setup: Kind(kind, await server.TopLevelAsync())));
        Assert.Equal(Each(more, Twice), await Looked(more, waits: true, setup: Kind(kind, await server.TopLevelAsync())));
    }

    [Theory]
    [InlineData("columnstore")]
    [InlineData("indexed view")]
    public async Task The_clustered_key_and_a_hint_that_names_the_key_s_index_have_the_table_sought_whatever_else_the_query_reads(string kind)
    {
        string[] sought =
        [
            "SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.id = @key AND (SELECT COUNT(*) FROM dbo.pick) > 0",
            "SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(uq_code)) WHERE s.code = @key AND (SELECT COUNT(*) FROM dbo.pick) > 0",
        ];

        // A scan that holds what it passed waits for the move and the move for it, so the server ends one of them.
        string[] held = ["SELECT s.id, s.qty FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = @key AND (SELECT COUNT(*) FROM dbo.pick) > 0"];

        Assert.Equal(Each(sought, Once), await Looked(sought, waits: false, setup: Kind(kind, await server.TopLevelAsync())));
        Assert.Equal(Each(held, Ended), await Looked(held, waits: true, setup: Kind(kind, await server.TopLevelAsync())));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_indexed_view_of_a_join_has_both_tables_scanned_for_their_clustered_keys(int level)
    {
        const string both = "SELECT s.id, s.qty FROM dbo.stock AS s JOIN dbo.depot AS d ON d.id = s.depot_id WHERE s.id = @key AND d.id = 1";
        const string function = "CREATE FUNCTION dbo.of_both (@key int) RETURNS TABLE AS RETURN SELECT s.id, s.qty FROM dbo.stock AS s JOIN dbo.depot AS d ON d.id = s.depot_id WHERE s.id = @key AND d.id = 1;";
        string[] bodies =
        [
            both,
            $"{both} AND EXISTS (SELECT 1 FROM dbo.other AS o WHERE o.id = s.id)",
            $"SELECT x.id, x.qty FROM ({both}) AS x",
            "SELECT f.id, f.qty FROM dbo.of_both(@key) AS f",
        ];
        string[] held = ["SELECT s.id, s.qty FROM dbo.stock AS s WITH (HOLDLOCK) JOIN dbo.depot AS d WITH (HOLDLOCK) ON d.id = s.depot_id WHERE s.id = @key AND d.id = 1"];

        Assert.Equal(Each(bodies, Twice), await Looked(bodies, waits: true, setup: Kind("indexed view of a join", level, function)));
        Assert.Equal(Each(bodies, None), await Looked(bodies, waits: true, behind: true, setup: Kind("indexed view of a join", level, function)));
        Assert.Equal(Each(held, Ended), await Looked(held, waits: true, setup: Kind("indexed view of a join", level)));

        // A view of the one table leaves the same queries a seek.
        Assert.Equal(Each(bodies, Once), await Looked(bodies, waits: false, setup: Kind("indexed view", level, [.. Depots, function])));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_indexed_view_has_a_nested_lookup_by_a_variable_give_the_outer_row_twice(int level)
    {
        string[] twice =
        [
            Kept("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @key) > 0"),
            Kept("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = 1) > 0"),
        ];
        string[] once = [Kept("(SELECT s.qty FROM dbo.stock AS s WHERE s.id = @key) > 0")];

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: Kind("indexed view", level)));
        Assert.Equal(Each(once, "id,qty: 1,10"), await Looked(once, waits: false, setup: Kind("indexed view", level)));
    }

    /// <summary>haruspex gives these up too: the server scans, though it was never seen to give the outer row twice.</summary>
    [Fact]
    public async Task A_columnstore_index_has_a_nested_lookup_by_a_variable_scanned_and_was_not_seen_to_repeat_the_outer_row()
    {
        string[] bodies = [Valued("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @key)")];

        Assert.Equal(Each(bodies, "id,qty: 1,10"), await Looked(bodies, waits: true, setup: Kind("columnstore", await server.TopLevelAsync())));
    }

    [Fact]
    public async Task A_security_policy_that_reads_a_table_has_a_plain_lookup_scanned()
    {
        const string sees = "CREATE FUNCTION dbo.sees (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok FROM dbo.other AS o WHERE o.id = @id;";
        const string policy = "CREATE SECURITY POLICY dbo.policy ADD FILTER PREDICATE dbo.sees(id) ON dbo.stock WITH (STATE = ON);";

        Assert.Equal(Each([PlainLookup], Twice), await Looked([PlainLookup], waits: true, setup: Kind("columnstore", await server.TopLevelAsync(), sees, policy)));
        Assert.Equal(Each([PlainLookup], None), await Looked([PlainLookup], waits: true, behind: true, setup: Kind("columnstore", await server.TopLevelAsync(), sees, policy)));
        Assert.Equal(Each([PlainLookup], Once), await Looked([PlainLookup], waits: false, setup: Kind("neither", await server.TopLevelAsync(), sees, policy)));
    }

    [Fact]
    public async Task A_computed_column_that_reads_a_table_has_a_plain_lookup_scanned()
    {
        const string body = $"{PlainLookup} AND s.others = 1";
        string[] computed =
        [
            "CREATE FUNCTION dbo.count_others (@id int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.other AS o WHERE o.id = @id); END;",
            "ALTER TABLE dbo.stock ADD others AS dbo.count_others(code);",
        ];

        Assert.Equal(Each([body], Twice), await Looked([body], waits: true, setup: Kind("columnstore", await server.TopLevelAsync(), computed)));
        Assert.Equal(Each([body], Once), await Looked([body], waits: false, setup: Kind("neither", await server.TopLevelAsync(), computed)));
    }

    [Fact]
    public async Task A_disabled_columnstore_index_or_view_index_leaves_a_lookup_by_key_a_seek()
    {
        Assert.Equal(Each([MoreThanPlain], Once), await Looked([MoreThanPlain], waits: false, setup: Kind("columnstore", await server.TopLevelAsync(), "ALTER INDEX ix_columns ON dbo.stock DISABLE;")));
        Assert.Equal(Each([MoreThanPlain], Once), await Looked([MoreThanPlain], waits: false, setup: Kind("indexed view", await server.TopLevelAsync(), "ALTER INDEX ix_stocked ON dbo.stocked DISABLE;")));
    }

    [Fact]
    public async Task A_primary_key_that_says_neither_is_clustered_unless_the_table_has_another_clustered_index()
    {
        await using var scratch = await server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(Token);
        (string Table, string Key)[] tables =
        [
            ("id int NOT NULL PRIMARY KEY, a int NOT NULL", "CLUSTERED"),
            ("id int NOT NULL PRIMARY KEY, a int NOT NULL, INDEX ix_a UNIQUE (a)", "CLUSTERED"),
            ("id int NOT NULL PRIMARY KEY, a int NOT NULL UNIQUE CLUSTERED", "NONCLUSTERED"),
            ("id int NOT NULL PRIMARY KEY, a int NOT NULL, INDEX ix_a CLUSTERED (a)", "NONCLUSTERED"),
            ("id int NOT NULL PRIMARY KEY, a int NOT NULL, INDEX ix_a CLUSTERED COLUMNSTORE", "NONCLUSTERED"),
        ];
        var seen = new List<(string, string)>();
        foreach (var (table, _) in tables)
            seen.Add((table, await Read(connection, $"DROP TABLE IF EXISTS dbo.t; CREATE TABLE dbo.t ({table}); SELECT i.type_desc AS k FROM sys.indexes AS i WHERE i.object_id = OBJECT_ID('dbo.t') AND i.is_primary_key = 1;")));
        var unique = await Read(connection, "DROP TABLE dbo.t; CREATE TABLE dbo.t (id int NOT NULL UNIQUE); SELECT i.type_desc AS k FROM sys.indexes AS i WHERE i.object_id = OBJECT_ID('dbo.t') AND i.is_unique = 1;");

        Assert.Equal(tables.Select(t => (t.Table, $"k: {t.Key}")), seen);
        Assert.Equal("k: NONCLUSTERED", unique);
    }

    /// <summary>An indexed view names every table it reads: none that it could read through a view, a function, a synonym or a query inside it.</summary>
    [Fact]
    public async Task What_an_indexed_view_may_read()
    {
        await using var scratch = await server.ScratchAsync();
        string[] setup =
        [
            "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, a int NOT NULL);",
            "CREATE TABLE dbo.u (id int NOT NULL PRIMARY KEY);",
            "CREATE SYNONYM dbo.t_again FOR dbo.t;",
            "CREATE VIEW dbo.v WITH SCHEMABINDING AS SELECT t.id FROM dbo.t AS t;",
            "CREATE FUNCTION dbo.f () RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT t.id FROM dbo.t AS t;",
        ];
        foreach (var statement in setup)
            await scratch.ExecuteAsync(statement, Token);
        (string Query, int Error)[] views =
        [
            ("SELECT t.id FROM dbo.t AS t JOIN dbo.u AS u ON u.id = t.id", 0),
            ("SELECT t.id FROM dbo.t AS t JOIN dbo.t AS o ON o.id = t.a", 1947),
            ("SELECT v.id FROM dbo.v AS v", 1937),
            ("SELECT f.id FROM dbo.f() AS f", 10129),
            ("SELECT s.id FROM dbo.t_again AS s", 2788),
            ("SELECT d.id FROM (SELECT t.id FROM dbo.t AS t) AS d", 10109),
            ("WITH c AS (SELECT t.id FROM dbo.t AS t) SELECT c.id FROM c", 10137),
            ("SELECT t.id FROM dbo.t AS t WHERE EXISTS (SELECT 1 FROM dbo.u AS u WHERE u.id = t.id)", 10127),
        ];

        var seen = new List<(string, int)>();
        foreach (var (query, _) in views)
        {
            var error = 0;
            try
            {
                await scratch.ExecuteAsync($"CREATE OR ALTER VIEW dbo.x WITH SCHEMABINDING AS {query};", Token);
                await scratch.ExecuteAsync("CREATE UNIQUE CLUSTERED INDEX ix_x ON dbo.x (id);", Token);
            }
            catch (SqlException refused)
            {
                error = refused.Number;
            }

            seen.Add((query, error));
        }

        Assert.Equal(views, seen);
    }

    // ---- queries that run for an outer row: what repeats it, and what was seen not to, at each level that inlines a scalar function's body ------------

    private const string Lookup = "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = p.code)";
    private const string Same = "id,qty: 1,10;1,10";

    /// <summary>The same lookup by a scan of the other index, which the hint has the server make in any plan.</summary>
    private const string Scanning = "(SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = p.code)";

    private static string[] At(int level, params string[] more) =>
        [.. Few, "CREATE TABLE dbo.cfg (id int NOT NULL PRIMARY KEY, v int NOT NULL); INSERT dbo.cfg VALUES (1, 1);", .. more, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"];

    private static string Valued(string value) => $"SELECT p.id, {value} AS qty{Outer} WHERE p.id = 1";

    private static string Kept(string condition) => $"SELECT p.id, 10 AS qty{Outer} WHERE p.id = 1 AND {condition}";

    private static string JoinedOn(string condition) => $"SELECT p.id, 10 AS qty{Outer} JOIN dbo.other AS o ON o.id = 1 AND {condition} WHERE p.id = 1";

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_aggregate_that_runs_for_an_outer_row_gives_that_row_twice(int level)
    {
        string[] twice =
        [
            Valued($"10 * (SELECT COUNT(*) FROM dbo.cfg AS g WHERE {Lookup} > 0)"),
            $"SELECT p.id, x.v * 10 AS qty{Outer} CROSS APPLY (SELECT COUNT(*) AS v FROM dbo.cfg AS g WHERE {Lookup} > 0) AS x WHERE p.id = 1",
            Kept("(SELECT MAX(1) WHERE p.stock_id = 1 AND (SELECT s.qty FROM dbo.pick AS g LEFT JOIN dbo.stock AS s ON s.code = g.code WHERE g.id = @key) > 0) > 0"),
        ];
        string[] joined = [Valued("10 * (SELECT COUNT(*) FROM dbo.cfg AS g, dbo.stock AS s WHERE s.code = p.code AND s.qty > 0)")];

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: At(level)));
        Assert.Equal(Each(joined, Same), await Looked(joined, waits: true, setup: At(level, "DELETE dbo.stock WHERE id > 5; ALTER INDEX ALL ON dbo.stock REBUILD;")));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_aggregate_gives_one_row_where_it_is_the_whole_query_or_reads_nothing_of_the_outer_row(int level)
    {
        const string own = "(SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = g.code)";
        string[] counted =
        [
            $"SELECT MAX(p.id) AS id, COUNT(*) * 10 AS qty{Outer} WHERE p.id = 1 AND {Scanning} > 0",
            Valued($"10 * (SELECT COUNT(*) FROM dbo.pick AS g WHERE g.id = 1 AND {own} > 0)"),
        ];
        string[] once =
        [
            Valued($"10 * (SELECT MAX(g.id) FROM dbo.pick AS g WHERE g.id = @key AND {own} > 0)"),
            Valued($"10 * (SELECT MAX(g.id) FROM dbo.pick AS g WHERE g.stock_id = p.stock_id AND {own} > 0)"),
        ];

        // One row each, though its count has the repeated row twice.
        Assert.Equal(Each(counted, "id,qty: 1,20"), await Looked(counted, waits: true, setup: At(level)));
        Assert.Equal(Each(once, Once), await Looked(once, waits: true, setup: At(level)));
    }

    private const string JoinedScan = "FROM dbo.cfg AS g JOIN dbo.stock AS s WITH (INDEX(ix_qty)) ON s.code = g.v WHERE g.id = @key AND s.qty > 0";
    private const string LookupScan = "(SELECT s.qty FROM dbo.cfg AS g LEFT JOIN dbo.stock AS s WITH (INDEX(ix_qty)) ON s.code = g.v WHERE g.id = @key)";

    private const string LookupOfMost = "(SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = MAX(h.v))";

    /// <summary>
    /// With no FROM there is no outer row whose key makes the aggregate needless. Its value shows that the scan met the row twice: a count of 2, or both values. The same without the aggregate, or with the
    /// lookup in the HAVING or the ORDER BY, which are computed after it, gives the row twice.
    /// </summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_aggregate_in_a_query_with_no_from_gives_one_row_though_its_scan_meets_the_row_twice(int level)
    {
        const string both = "STRING_AGG(CONVERT(varchar(12), s.qty), '+')";
        (string Body, string Returned)[] once =
        [
            ($"SELECT 1 AS id, (SELECT COUNT(*) {JoinedScan}) AS qty", "1,2"),
            ($"SELECT 1 AS id, (SELECT COUNT_BIG(*) {JoinedScan}) AS qty", "1,2"),
            ($"SELECT 1 AS id, (SELECT SUM(s.qty) {JoinedScan}) AS qty", "1,100009"),
            ($"SELECT 1 AS id, (SELECT {both} {JoinedScan}) AS qty", "1,10+99999"),
            ($"SELECT 1 AS id, 10 AS qty WHERE (SELECT {both} {JoinedScan}) IS NOT NULL", "1,10"),
            ($"SELECT 1 AS id, 10 AS qty WHERE (SELECT MIN(1) {JoinedScan}) = 1", "1,10"),
            ($"SELECT 1 AS id, CASE WHEN (SELECT MAX(s.qty) {JoinedScan}) IS NOT NULL THEN 10 END AS qty", "1,10"),
            ($"SELECT 1 AS id, ISNULL((SELECT SUM(s.qty) {JoinedScan}), 0) AS qty", "1,100009"),
            ($"SELECT 1 AS id, COALESCE((SELECT SUM(s.qty) {JoinedScan}), 0) AS qty", "1,99999"), // It reads the subquery twice, the second time after the row has moved.
            ($"SELECT 1 AS id, (SELECT SUM(1) WHERE {LookupScan} > 0) AS qty", "1,2"),
            ("SELECT 1 AS id, (SELECT SUM(s.qty) FROM (SELECT MAX(h.v) AS v FROM dbo.cfg AS h) AS g LEFT JOIN dbo.stock AS s WITH (INDEX(ix_qty)) ON s.code = g.v WHERE s.qty > 0) AS qty", "1,100009"),
            ("SELECT 1 AS id, (SELECT SUM(x.qty) FROM dbo.first_five(@key) AS x) AS qty", "1,100009"),
            ($"INSERT INTO dbo.kept (id, qty) SELECT 1, (SELECT SUM(s.qty) {JoinedScan}); DELETE dbo.kept OUTPUT deleted.id, deleted.qty", "1,100009"),
        ];
        string[] twice =
        [
            $"SELECT 1 AS id, 10 AS qty WHERE {LookupScan} > 0",
            $"SELECT 1 AS id, 10 AS qty WHERE (SELECT MAX(h.v) FROM dbo.cfg AS h HAVING {LookupScan} > 0) > 0",
            $"SELECT 1 AS id, 10 AS qty WHERE (SELECT TOP (5) MAX(h.v) FROM dbo.cfg AS h ORDER BY {LookupOfMost}) IS NOT NULL",
            $"SELECT 1 AS id, 10 AS qty WHERE (SELECT MAX(h.v) FROM dbo.cfg AS h ORDER BY {LookupOfMost} OFFSET 0 ROWS) IS NOT NULL",
            $"SELECT 1 AS id, 10 AS qty WHERE (SELECT MAX(h.v) FROM dbo.cfg AS h ORDER BY {LookupOfMost} OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY) IS NOT NULL",
        ];
        var setup = At(
            level,
            "CREATE TABLE dbo.kept (id int NOT NULL, qty int NULL);",
            "CREATE FUNCTION dbo.first_five (@i int) RETURNS TABLE AS RETURN SELECT TOP (5) s.qty FROM dbo.cfg AS g JOIN dbo.stock AS s WITH (INDEX(ix_qty)) ON s.code = g.v WHERE g.id = @i ORDER BY s.qty;");

        Assert.Equal(once.Select(o => $"{o.Body}\nid,qty: {o.Returned}"), await Looked([.. once.Select(o => o.Body)], waits: true, setup: setup));
        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: setup));
    }

    /// <summary>The server computes no aggregate for a <c>COUNT</c> compared with none: it tests for a row. It computes every other that a test reads, and a <c>COUNT</c> that is a column.</summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_count_that_is_compared_is_read_as_a_test(int level)
    {
        await using var scratch = await Stock(versions: false);
        foreach (var statement in At(level))
            await scratch.ExecuteAsync(statement, Token);
        await using var connection = await scratch.OpenAsync(Token);
        string[] tested = [$"WHERE (SELECT COUNT(*) {JoinedScan}) > 0", $"WHERE (SELECT COUNT_BIG(s.qty) {JoinedScan}) > 0", $"WHERE CASE WHEN (SELECT COUNT(*) {JoinedScan}) > 0 THEN 1 END IS NOT NULL"];
        string[] aggregates = ["MAX(s.qty)", "MIN(1)", "SUM(s.qty)", "APPROX_COUNT_DISTINCT(s.qty)", "CHECKSUM_AGG(s.qty)", "ISNULL(MAX(s.qty), 0)", "LEN(STRING_AGG(CONVERT(varchar(12), s.qty), ','))"];
        string[] tests = ["{0} IS NOT NULL", "{0} IS NULL", "{0} = 1", "{0} > 0", "COALESCE({0}, 0) > 0", "CASE WHEN {0} IS NOT NULL THEN 1 ELSE 0 END = 1", "CASE WHEN {0} > 0 THEN 1 END IS NOT NULL", "EXISTS (SELECT 1 WHERE {0} IS NOT NULL)"];
        string[] computed =
        [
            .. aggregates.SelectMany(a => tests.Select(t => $"WHERE {t.Replace("{0}", $"(SELECT {a} {JoinedScan})", StringComparison.Ordinal)}")),
            $", (SELECT COUNT(*) {JoinedScan}) AS n",
        ];

        Assert.Equal(tested.Select(t => (t, false)), await Aggregates(tested));
        Assert.Equal(computed.Select(c => (c, true)), await Aggregates(computed));

        async Task<List<(string, bool)>> Aggregates(string[] rests)
        {
            var seen = new List<(string, bool)>();
            foreach (var rest in rests)
            {
                var plans = await Plans(connection, $"SET STATISTICS XML ON; DECLARE @key int = 1; SELECT 1 AS id {rest}; SET STATISTICS XML OFF;");
                var reads = plans.SelectMany(p => p.Descendants()).Where(e => e.Name.LocalName == "Object" && (string?)e.Attribute("Table") == "[stock]").ToList();
                Assert.NotEmpty(reads);
                seen.Add((rest, reads.TrueForAll(r => r.Ancestors().Any(a => ((string?)a.Attribute("LogicalOp"))?.Contains("Aggregate", StringComparison.Ordinal) == true))));
            }

            return seen;
        }
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_inline_function_read_by_its_own_key_gives_the_row_twice(int level)
    {
        const string lookup = "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code)";
        string[] bodies = [$"SELECT p.id, 10 AS qty{Outer} CROSS APPLY dbo.kept(p.code) AS x WHERE p.id = 1 AND x.id = 1"];

        Assert.Equal(Each(bodies, Same), await Looked(bodies, waits: true, setup: At(level, $"CREATE FUNCTION dbo.kept (@code int) RETURNS TABLE AS RETURN SELECT o.id FROM dbo.other AS o WHERE {lookup} > 0;")));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_lookup_in_an_inline_functions_cte_gives_the_callers_row_twice(int level)
    {
        const string cte = "WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code)";
        string[] bodies = [$"SELECT p.id, x.qty{Outer} CROSS APPLY dbo.most(p.code) AS x WHERE p.id = 1", $"SELECT p.id, x.qty{Outer} CROSS APPLY dbo.tested(p.code) AS x WHERE p.id = 1"];
        var setup = At(
            level,
            $"CREATE FUNCTION dbo.most (@code int) RETURNS TABLE AS RETURN {cte} SELECT MAX(c.qty) AS qty FROM c;",
            $"CREATE FUNCTION dbo.tested (@code int) RETURNS TABLE AS RETURN {cte} SELECT 10 AS qty WHERE ISNULL((SELECT c.qty FROM c), 1) > 0;");

        Assert.Equal([$"{bodies[0]}\n{Twice}", $"{bodies[1]}\n{Same}"], await Looked(bodies, waits: true, setup: setup));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_scalar_function_whose_value_is_a_lookup_gives_the_callers_row_twice(int level)
    {
        const string body = "(@code int) RETURNS int {0} AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code); END;";
        string[] twice = [JoinedOn("dbo.qty_by(p.code) > 0"), JoinedOn("dbo.qty_through(p.code) > 0")];
        string[] once = [JoinedOn("dbo.qty_apart(p.code) > 0")];
        var setup = At(
            level,
            $"CREATE FUNCTION dbo.qty_by {body.Replace("{0}", "", StringComparison.Ordinal)}",
            $"CREATE FUNCTION dbo.qty_apart {body.Replace("{0}", "WITH INLINE = OFF", StringComparison.Ordinal)}",
            "CREATE FUNCTION dbo.qty_through (@code int) RETURNS int AS BEGIN RETURN dbo.qty_by(@code); END;");

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    /// <summary>
    /// The server inlines the function where the call names its database too, the caller's own or another. The function and the table it looks up are in one database, whose table the other
    /// session writes. Called by a synonym, it isn't inlined, and reads the row on its own.
    /// </summary>
    [Theory]
    [InlineData(160, false)]
    [InlineData(170, false)]
    [InlineData(160, true)]
    [InlineData(170, true)]
    public async Task A_scalar_function_called_with_a_databases_name_gives_the_callers_row_twice(int level, bool another)
    {
        const string body = "(@code int) RETURNS int {0} AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code); END;";
        await using var holds = await Stock(versions: false);
        await using var other = another ? await Stock(versions: false) : null;
        var calls = other ?? holds;
        string[] functions =
        [
            $"CREATE FUNCTION dbo.qty_by {body.Replace("{0}", "", StringComparison.Ordinal)}",
            $"CREATE FUNCTION dbo.qty_apart {body.Replace("{0}", "WITH INLINE = OFF", StringComparison.Ordinal)}",
        ];
        foreach (var statement in At(level, functions))
            await holds.ExecuteAsync(statement, Token);
        foreach (var statement in other is null ? [] : At(level))
            await calls.ExecuteAsync(statement, Token);
        await calls.ExecuteAsync($"CREATE SYNONYM dbo.qty_named FOR [{holds.Name}].dbo.qty_by;", Token);

        Assert.Equal(Same, await Returned($"[{holds.Name}].dbo.qty_by(p.code) > 0", waits: true));
        Assert.Equal(Once, await Returned("dbo.qty_named(p.code) > 0", waits: false));
        Assert.Equal(Once, await Returned($"[{holds.Name}].dbo.qty_apart(p.code) > 0", waits: false));

        async Task<string> Returned(string condition, bool waits)
        {
            await holds.ExecuteAsync("UPDATE dbo.stock SET qty = id * 10 WHERE id <= 3;", Token);
            await calls.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.look AS SET NOCOUNT ON; SET XACT_ABORT ON; {JoinedOn(condition)};", Token);
            return await MovedDuring(holds, waits, $"EXEC [{calls.Name}].dbo.look;");
        }
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_join_inside_a_scalar_subquery_gives_the_outer_row_twice(int level)
    {
        // The subquery reads nothing of the outer row.
        string[] twice =
        [
            Kept("(SELECT s.qty FROM dbo.pick AS g LEFT JOIN dbo.stock AS s ON s.code = g.code WHERE g.id = @key) > 0"),
            Kept("(SELECT x.qty FROM dbo.pick AS g CROSS APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = g.code) AS x WHERE g.id = 1) > 0"),
            Kept("(SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = g.code) FROM dbo.pick AS g WHERE g.id = @key) > 0"),
        ];

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: At(level)));
    }

    /// <summary>The server finds the key fixed however the condition says so, and by any name the query gives its column.</summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_key_named_in_any_condition_gives_the_outer_row_twice(int level)
    {
        string[] conditions =
        [
            "NOT (s.code <> p.code)",
            "s.code BETWEEN p.code AND p.code",
            "s.code >= p.code AND s.code <= p.code",
            "s.code = p.code OR s.code = p.code",
            "p.code IN (s.code)",
            "NOT (s.code IS DISTINCT FROM p.code)",
            "NOT (NOT (s.code = p.code))",
            "s.same_code = p.code",
        ];
        string[] twice =
        [
            .. conditions.Select(c => JoinedOn($"(SELECT s.qty FROM dbo.stock AS s WHERE {c}) > 0")),
            JoinedOn("(SELECT MAX(s.qty) FROM dbo.stock AS s GROUP BY s.code HAVING s.code = p.code) > 0"),
            JoinedOn("(SELECT s.qty FROM dbo.stock AS s CROSS APPLY (VALUES (s.code)) AS v (c) WHERE v.c = p.code) > 0"),
            JoinedOn("(SELECT MAX(1) FROM (VALUES (p.code)) AS v (c) WHERE (SELECT s.qty FROM dbo.stock AS s WHERE s.code = v.c) > 0) > 0"),
        ];

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: At(level, "ALTER TABLE dbo.stock ADD same_code AS code;")));
    }

    private const string Joining = "SELECT g.id, s.qty AS q FROM dbo.cfg AS g LEFT JOIN dbo.stock AS s ON s.code = g.v";

    /// <summary>The lookup reads nothing of the outer row, and the caller only names a relation by a key.</summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_relation_whose_row_the_caller_fixes_gives_the_outer_row_twice(int level)
    {
        string[] relations = ["dbo.joined AS x", "dbo.selected AS x", "dbo.filtered AS x", "dbo.through AS x", "dbo.another_name AS x", "dbo.joined_in_function() AS x", $"({Joining}) AS x", "(SELECT d.id, MAX(d.q) AS q FROM dbo.joined AS d GROUP BY d.id) AS x"];
        string[] twice =
        [
            .. relations.Select(r => Kept($"(SELECT x.q FROM {r} WHERE x.id = 1) > 0")),
            $"WITH c AS ({Joining}) {Kept("(SELECT c.q FROM c WHERE c.id = 1) > 0")}",
        ];
        var setup = At(
            level,
            $"CREATE VIEW dbo.joined AS {Joining};",
            "CREATE VIEW dbo.selected AS SELECT g.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = g.v) AS q FROM dbo.cfg AS g;",
            "CREATE VIEW dbo.filtered AS SELECT g.id, g.v AS q FROM dbo.cfg AS g WHERE (SELECT s.qty FROM dbo.stock AS s WHERE s.code = g.v) > 0;",
            "CREATE VIEW dbo.through AS SELECT j.id, j.q FROM dbo.joined AS j;",
            "CREATE SYNONYM dbo.another_name FOR dbo.joined;",
            $"CREATE FUNCTION dbo.joined_in_function () RETURNS TABLE AS RETURN {Joining};");

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: setup));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_scalar_function_with_a_lookup_of_its_own_gives_the_callers_row_twice_whatever_it_is_given(int level)
    {
        string[] functions = ["joins(@key)", "joins(1)", "joins_one()", "reads_view()", "keeps()", "passes_on()", "selects(@key)", "sets(@key)"];
        string[] twice = [.. functions.Select(f => Kept($"dbo.{f} > 0"))];
        // A SET whose own query reads the parameter keeps the server from inlining the function; under an IF, what is looked up is worked out from the condition. The server uses a seek for both.
        string[] once = [Kept("dbo.sets_from_itself(@key) > 0"), Kept("dbo.sets_a_null(NULL) > 0")];
        var setup = At(
            level,
            $"CREATE VIEW dbo.joined AS {Joining};",
            $"CREATE FUNCTION dbo.joins (@i int) RETURNS int AS BEGIN RETURN (SELECT x.q FROM ({Joining}) AS x WHERE x.id = @i); END;",
            $"CREATE FUNCTION dbo.joins_one () RETURNS int AS BEGIN RETURN (SELECT x.q FROM ({Joining}) AS x WHERE x.id = 1); END;",
            "CREATE FUNCTION dbo.reads_view () RETURNS int AS BEGIN RETURN (SELECT x.q FROM dbo.joined AS x WHERE x.id = 1); END;",
            "CREATE FUNCTION dbo.keeps () RETURNS int AS BEGIN DECLARE @v int = (SELECT g.v FROM dbo.cfg AS g WHERE g.id = 1); RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @v); END;",
            "CREATE FUNCTION dbo.qty_by (@code int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code); END;",
            "CREATE FUNCTION dbo.passes_on () RETURNS int AS BEGIN DECLARE @v int = (SELECT g.v FROM dbo.cfg AS g WHERE g.id = 1); RETURN dbo.qty_by(@v); END;",
            "CREATE FUNCTION dbo.selects (@i int) RETURNS int AS BEGIN SELECT @i = g.v FROM dbo.cfg AS g WHERE g.id = @i; RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @i); END;",
            "CREATE FUNCTION dbo.sets (@i int) RETURNS int AS BEGIN SET @i = (SELECT g.v FROM dbo.cfg AS g WHERE g.id = 1); RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @i); END;",
            "CREATE FUNCTION dbo.sets_a_null (@i int) RETURNS int AS BEGIN IF @i IS NULL SET @i = (SELECT g.v FROM dbo.cfg AS g WHERE g.id = 1); RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @i); END;",
            "CREATE FUNCTION dbo.sets_from_itself (@i int) RETURNS int AS BEGIN SET @i = (SELECT g.v FROM dbo.cfg AS g WHERE g.id = @i); RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @i); END;");

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    /// <summary>A key compared with a variable or a literal, which the server seeks where no hint says otherwise.</summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_nested_lookup_that_a_hint_has_scanned_gives_the_outer_row_twice(int level)
    {
        const string hinted = "(SELECT s.qty FROM dbo.stock AS s WITH ({0}) WHERE s.code = {1}) > 0";
        static string With(string hint, string key) => hinted.Replace("{0}", hint, StringComparison.Ordinal).Replace("{1}", key, StringComparison.Ordinal);
        string[] twice =
        [
            Kept(With("INDEX(ix_qty)", "@key")),
            Kept(With("FORCESCAN, INDEX(ix_qty)", "1")),
            Kept("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @key) > 0") + " OPTION (TABLE HINT(s, INDEX(ix_qty)))",
            Kept("dbo.qty_hinted(@key) > 0"),
            Kept("(SELECT x.qty FROM dbo.hinted(@key) AS x) > 0"),
            $"SELECT p.id, 10 AS qty{Outer} CROSS APPLY (SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = @key) AS x WHERE p.id = 1",
        ];
        string[] once = [Kept(With("INDEX(uq_code)", "@key"))];
        const string body = "SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = @code";
        var setup = At(level, $"CREATE FUNCTION dbo.qty_hinted (@code int) RETURNS int AS BEGIN RETURN ({body}); END;", $"CREATE FUNCTION dbo.hinted (@code int) RETURNS TABLE AS RETURN {body};");

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: setup));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: setup));
    }

    /// <summary>Joined to a source of one row with no hint; read by a key with the hint inside; the key handed on by another name before the join; or applied to a column of a source of one row.</summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_lookup_behind_a_name_gives_the_outer_row_twice_as_it_does_written_out(int level)
    {
        const string plain = "SELECT s.code, s.qty FROM dbo.stock AS s";
        const string hinted = $"{plain} WITH (INDEX(ix_qty))";
        static string Joined(string relation) => Kept($"(SELECT x.qty FROM dbo.cfg AS g LEFT JOIN {relation} AS x ON x.code = g.v WHERE g.id = 1) > 0");
        static string Keyed(string relation) => Kept($"(SELECT x.qty FROM {relation} AS x WHERE x.code = @key) > 0");
        static string HandedOn(string by) => Kept($"(SELECT s.qty FROM dbo.cfg AS g LEFT JOIN (dbo.stock AS s CROSS APPLY {by}) ON y.c = g.v WHERE g.id = 1) > 0");
        string[] twice =
        [
            .. new[] { "dbo.plain", "dbo.plain_through", "dbo.another_plain", "dbo.plain_in_function()", $"({plain})" }.Select(Joined),
            $"WITH c AS ({plain}) {Joined("c")}",
            Kept("dbo.plain_joined() > 0"),
            .. new[] { "dbo.hinted_view", "dbo.hinted_through", "dbo.hinted_in_function()", $"({hinted})" }.Select(Keyed),
            $"WITH c AS ({hinted}) {Keyed("c")}",
            HandedOn("(VALUES (s.code)) AS y (c)"),
            HandedOn("dbo.same(s.code) AS y"),
            Kept("(SELECT s.qty FROM dbo.cfg AS g OUTER APPLY dbo.by_code(g.v) AS s WHERE g.id = 1) > 0"),
        ];
        var setup = At(
            level,
            $"CREATE VIEW dbo.plain AS {plain};",
            "CREATE VIEW dbo.plain_through AS SELECT v.code, v.qty FROM dbo.plain AS v;",
            "CREATE SYNONYM dbo.another_plain FOR dbo.plain;",
            $"CREATE FUNCTION dbo.plain_in_function () RETURNS TABLE AS RETURN {plain};",
            "CREATE FUNCTION dbo.plain_joined () RETURNS int AS BEGIN RETURN (SELECT x.qty FROM dbo.cfg AS g LEFT JOIN dbo.plain AS x ON x.code = g.v WHERE g.id = 1); END;",
            $"CREATE VIEW dbo.hinted_view AS {hinted};",
            "CREATE VIEW dbo.hinted_through AS SELECT v.code, v.qty FROM dbo.hinted_view AS v;",
            $"CREATE FUNCTION dbo.hinted_in_function () RETURNS TABLE AS RETURN {hinted};",
            "CREATE FUNCTION dbo.same (@c int) RETURNS TABLE AS RETURN SELECT @c AS c;",
            $"CREATE FUNCTION dbo.by_code (@c int) RETURNS TABLE AS RETURN {plain} WHERE s.code = @c;");

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: setup));
    }

    /// <summary>
    /// The server knows of one row by more than a key: a <c>TOP</c>, an aggregate, or a <c>CHECK</c> on the key. The last was seen to repeat it only where a hint had the lookup scan.
    /// </summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_lookup_by_a_column_of_a_source_of_one_row_gives_the_outer_row_twice_under_an_aggregate(int level)
    {
        static string Largest(string from, string hint = "") => Kept($"(SELECT MAX(s.qty) FROM {from} AS g JOIN dbo.stock AS s {hint} ON s.code = g.v WHERE p.id > 0) > 0");
        string[] twice = [Largest("(SELECT TOP (1) h.v FROM dbo.heap AS h)"), Largest("(SELECT MAX(h.v) AS v FROM dbo.heap AS h)"), Largest("dbo.single", "WITH (INDEX(ix_qty))")];
        var setup = At(
            level,
            "CREATE TABLE dbo.heap (id int NOT NULL, v int NOT NULL); INSERT dbo.heap VALUES (1, 1);",
            "CREATE TABLE dbo.single (id int NOT NULL PRIMARY KEY CHECK (id = 1), v int NOT NULL); INSERT dbo.single VALUES (1, 1);");

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: setup));
    }

    /// <summary>Seen only where a hint has the lookup scan: without one, the server sought it in every form tried.</summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_lookup_nested_in_exists_or_in_gives_the_outer_row_twice(int level)
    {
        string[] twice =
        [
            Kept($"EXISTS (SELECT 1 FROM dbo.cfg AS g WHERE {Scanning} > 0)"),
            Kept($"EXISTS (SELECT TOP (1) 1 FROM dbo.cfg AS g WHERE {Scanning} > 0)"),
            Kept($"p.stock_id IN (SELECT g.v FROM dbo.cfg AS g WHERE {Scanning} > 0)"),
            Kept($"p.stock_id = ANY (SELECT g.v FROM dbo.cfg AS g WHERE {Scanning} > 0)"),
        ];

        Assert.Equal(Each(twice, Same), await Looked(twice, waits: true, setup: At(level)));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Exists_and_in_stop_at_the_first_match_of_a_scan(int level)
    {
        const string scanned = "FROM dbo.stock AS s WITH (INDEX(ix_qty))";
        string[] once =
        [
            Kept($"EXISTS (SELECT 1 {scanned} WHERE s.code = p.code AND s.qty > 0)"),
            Kept($"EXISTS (SELECT 1 FROM dbo.cfg AS g CROSS JOIN dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = p.code AND s.qty > 0 AND g.v > 0)"),
            Kept($"p.code IN (SELECT s.code {scanned} WHERE s.qty > 0)"),
            Kept($"p.code = ANY (SELECT s.code {scanned} WHERE s.qty > 0)"),
            JoinedOn($"EXISTS (SELECT 1 {scanned} WHERE s.code = p.code AND s.qty > 0)"),
        ];

        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: At(level)));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Top_1_and_fetch_next_1_stop_at_the_first_match_of_a_scan(int level)
    {
        const string scanned = "s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = p.code";
        string[] once =
        [
            Kept($"(SELECT TOP (1) {scanned}) > 0"),
            Kept($"(SELECT {scanned} ORDER BY s.qty OFFSET 0 ROWS FETCH NEXT 1 ROW ONLY) > 0"),
            JoinedOn($"(SELECT TOP (1) {scanned}) > 0"),
            Kept($"(SELECT TOP (1) {Scanning} FROM dbo.cfg AS g) > 0"),
            Kept($"(SELECT TOP (1) g.v FROM dbo.cfg AS g WHERE {Scanning} > 0) > 0"),
            $"SELECT p.id, x.qty{Outer} CROSS APPLY (SELECT TOP (1) {scanned}) AS x WHERE p.id = 1",
        ];

        // Under an aggregate the scan goes on, and the outer row is still one.
        string[] summed = [Kept($"(SELECT TOP (1) COUNT(*) FROM dbo.cfg AS g WHERE {Scanning} > 0) > 0")];

        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: At(level)));
        Assert.Equal(Each(summed, Once), await Looked(summed, waits: true, setup: At(level)));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_subquery_for_json_or_xml_gives_the_outer_row_once(int level)
    {
        const string scanned = "SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code =";
        string[] once =
        [
            Kept($"LEN(({scanned} p.code FOR JSON PATH)) > 0"),
            Kept($"LEN((SELECT g.v FROM dbo.cfg AS g WHERE {Scanning} > 0 FOR JSON PATH)) > 0"),
            JoinedOn($"LEN(({scanned} p.code FOR XML PATH(''))) > 0"),
            JoinedOn("LEN(dbo.listed(p.code)) > 0"),
            JoinedOn("LEN(dbo.marked(p.code)) > 0"),
        ];
        var setup = At(
            level,
            $"CREATE FUNCTION dbo.listed (@code int) RETURNS nvarchar(max) AS BEGIN RETURN ({scanned} @code FOR JSON PATH); END;",
            $"CREATE FUNCTION dbo.marked (@code int) RETURNS nvarchar(max) AS BEGIN RETURN ({scanned} @code FOR XML PATH('')); END;");

        Assert.Equal(Each(once, Once), await Looked(once, waits: true, setup: setup));
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_lookup_that_holds_what_it_reads_never_gives_the_outer_row_twice(int level)
    {
        const string held = "(SELECT s.qty FROM dbo.stock AS s WITH ({0}, INDEX(ix_qty)) WHERE s.code = p.code) > 0";
        string[] ended = [Kept(held.Replace("{0}", "HOLDLOCK", StringComparison.Ordinal)), Kept(held.Replace("{0}", "SERIALIZABLE", StringComparison.Ordinal)), $"SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; {Kept($"{Scanning} > 0")}"];
        string[] once = [$"SET TRANSACTION ISOLATION LEVEL SNAPSHOT; {Kept($"{Scanning} > 0")}"];

        Assert.Equal(Each(ended, Ended), await Looked(ended, waits: true, setup: At(level)));
        Assert.Equal(Each(once, Once), await Looked(once, waits: false, setup: At(level, "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;")));
    }

    [Fact]
    public async Task A_scalar_subquery_by_a_key_only_the_server_knows_returns_the_outer_row_twice()
    {
        // A derived table's key is what it groups by, which haruspex doesn't take as one.
        string[] bodies = [$"SELECT p.id, (SELECT d.qty FROM (SELECT s.code, MAX(s.qty) AS qty FROM dbo.stock AS s GROUP BY s.code) AS d WHERE d.code = p.code) AS qty{Outer} WHERE p.id = 1"];

        Assert.Equal(Each(bodies, Twice), await Looked(bodies, waits: true, setup: Few));
    }

    [Fact]
    public async Task Top_1_or_holdlock_gives_one_row_where_the_same_lookup_scans()
    {
        const string join = $"p.id, s.qty{Outer} LEFT JOIN dbo.stock AS s";
        string[] first = [$"SELECT TOP (1) {join} ON s.code = p.code WHERE p.id = 1"];
        string[] held = [$"SELECT {join} WITH (HOLDLOCK) ON s.code = p.code WHERE p.id = 1", "SELECT v.id, v.qty FROM dbo.first_held AS v WHERE v.code = 1"];
        string[] setup = [.. Few, "CREATE VIEW dbo.first_held AS SELECT TOP (1000) s.id, s.code, s.qty FROM dbo.stock AS s WITH (HOLDLOCK) ORDER BY s.qty;", "ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT OFF;"];

        Assert.Equal(Each(first, Once), await Looked(first, waits: false, setup: setup));

        // The scan waits, holding what it read, and the session that would move the row waits for it: one of the two is ended.
        Assert.Equal(Each(held, Ended), await Looked(held, waits: true, setup: setup));
    }

    /// <summary>What makes a scan of <c>dbo.stock</c>'s other index cheaper than a seek and a lookup, and a third table to join.</summary>
    private static readonly string[] Few =
    [
        "DELETE dbo.stock WHERE id > 150;",
        "ALTER TABLE dbo.stock ADD pad char(200) NOT NULL DEFAULT 'x';",
        "ALTER INDEX ALL ON dbo.stock REBUILD;",
        "CREATE TABLE dbo.other (id int NOT NULL PRIMARY KEY); INSERT dbo.other SELECT value FROM GENERATE_SERIES(1, 20000);",
    ];

    /// <summary>A pick for each of 400 rows, over which the server reads the other index of <c>dbo.stock</c> once and keeps what it read.</summary>
    private static readonly string[] Many =
    [
        .. Few,
        "INSERT dbo.pick SELECT value, 1, (value - 1) % 150 + 1 FROM GENERATE_SERIES(2, 400); UPDATE STATISTICS dbo.pick;",
        "CREATE FUNCTION dbo.listed (@code int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code FOR JSON PATH); END",
        "CREATE FUNCTION dbo.listed_inline (@code int) RETURNS TABLE AS RETURN SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code FOR JSON PATH) AS qty;",
        "CREATE VIEW dbo.with_list AS SELECT p.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = p.code FOR JSON PATH) AS qty FROM dbo.pick AS p;",
    ];

    /// <summary>
    /// A claim by key with no hint rests on this (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md): a later server that scans any of these can
    /// return a row twice. Each table is one of every width, key, place of the key, other index and size below.
    /// </summary>
    [Theory]
    [InlineData(1, 160)]
    [InlineData(2, 160)]
    [InlineData(3, 160)]
    [InlineData(1, 170)]
    [InlineData(2, 170)]
    [InlineData(3, 170)]
    public async Task A_key_compared_with_a_variable_or_a_literal_is_sought_whatever_the_table(int columns, int level)
    {
        string[] key = ["a", "b", "c"];
        key = key[..columns];
        var list = string.Join(", ", key);
        string[] others =
        [
            $"CREATE INDEX ix_other ON dbo.t (qty) INCLUDE ({list})",
            $"CREATE INDEX ix_other ON dbo.t ({list}, qty)",
            $"CREATE INDEX ix_other ON dbo.t ({list}) INCLUDE (qty)",
            $"CREATE INDEX ix_other ON dbo.t ({key[^1]}, qty){(columns == 1 ? "" : $" INCLUDE ({string.Join(", ", key[..^1])})")}",
            $"CREATE NONCLUSTERED COLUMNSTORE INDEX ix_other ON dbo.t ({list}, qty)",
        ];
        var where = string.Join(" AND ", key.Select(c => $"s.{c} = @{c}"));
        string[] reads =
        [
            $"SELECT s.qty FROM dbo.t AS s WHERE {where}",
            $"SELECT * FROM dbo.t AS s WHERE {where} AND s.qty > 0",
            $"SELECT s.qty FROM dbo.t AS s WHERE {string.Join(" AND ", key.Select(c => $"s.{c} = 1"))}",
        ];

        // Not one that the server plans without weighing the table's indexes, as it does those above. A columnstore index makes it scan.
        var weighed = $"SELECT s.qty, (SELECT COUNT(*) FROM dbo.u) AS n FROM dbo.t AS s WHERE {where}";

        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("ALTER DATABASE CURRENT SET RECOVERY SIMPLE;", Token);
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", Token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.u (id int NOT NULL PRIMARY KEY); INSERT dbo.u VALUES (1);", Token);
        await using var connection = await scratch.OpenAsync(Token);
        var wrong = new List<string>();
        string[] pads = ["", ", pad char(1500) NOT NULL DEFAULT 'x'"];
        int[] sizes = [0, 1, 10000];
        var tables =
            from pad in pads
            from kinds in new[] { ("CLUSTERED", "NONCLUSTERED"), ("NONCLUSTERED", "CLUSTERED"), ("NONCLUSTERED", "NONCLUSTERED") }
            from other in others
            from rows in sizes
            select (pad, kinds.Item1, kinds.Item2, other, rows);
        foreach (var (pad, unique, primary, other, rows) in tables)
        {
            // Only the key's last column tells rows apart, so a seek by less than the whole key reads them all.
            await Read(connection, $"""
                SET STATISTICS XML OFF; DROP TABLE IF EXISTS dbo.t;
                CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY {primary}, {string.Join(", ", key.Select(c => $"{c} int NOT NULL"))}, qty int NOT NULL{pad}, UNIQUE {unique} ({list}));
                """);
            await Read(connection, $"{other}; INSERT dbo.t (id, {list}, qty) SELECT value, {string.Concat(key[..^1].Select(_ => "1, "))}value, value * 10 FROM GENERATE_SERIES(1, 10000) WHERE value <= {rows};");
            await Read(connection, "SET STATISTICS XML ON;");
            foreach (var read in other.Contains("COLUMNSTORE", StringComparison.Ordinal) ? reads : [.. reads, weighed])
            {
                if (!await Seeks(connection, $"DECLARE @a int = 1, @b int = 1, @c int = 1; {read};", "t", columns))
                    wrong.Add($"{read} | {unique} | {other} | {rows} rows{pad}");
            }
        }

        Assert.Empty(wrong);
    }

    /// <summary>A key compared with a value of another type is still sought where haruspex claims a row by it, and may be scanned where it doesn't.</summary>
    [Fact]
    public async Task A_key_is_sought_by_a_value_of_another_type_unless_that_type_converts_the_key()
    {
        (string Key, string Value, bool Sought)[] pairs =
        [
            ("int", "bigint", true), ("int", "decimal(18, 4)", true), ("int", "varchar(20)", true), ("money", "decimal(18, 4)", true), ("decimal(9, 2)", "int", true),
            ("date", "varchar(20)", true), ("uniqueidentifier", "varchar(36)", true), ("nvarchar(20)", "varchar(20)", true), ("nvarchar(20)", "nvarchar(max)", true),
            ("varchar(20)", "nvarchar(20)", false), ("varchar(20)", "int", false), ("int", "float", false), ("int", "sql_variant", false),
        ];
        await using var scratch = await server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(Token);
        var seen = new List<(string, string, bool)>();
        foreach (var (key, value, _) in pairs)
        {
            await Read(connection, $"""
                SET STATISTICS XML OFF; DROP TABLE IF EXISTS dbo.t;
                CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, code {key} NOT NULL UNIQUE, qty int NOT NULL, pad char(200) NOT NULL DEFAULT 'x', INDEX ix_qty (qty) INCLUDE (code));
                """);
            await Read(connection, "SET STATISTICS XML ON;");
            seen.Add((key, value, await Seeks(connection, $"DECLARE @v {value}; SELECT s.qty FROM dbo.t AS s WHERE s.code = @v;", "t", 1)));
        }

        Assert.Equal(pairs, seen);
    }

    /// <summary>
    /// Whether the plan <paramref name="batch"/> ran by reads <paramref name="table"/> by a seek on <paramref name="columns"/> columns, each by one value, or
    /// on the unique key's own index, where a row's place doesn't change (an <c>nvarchar(max)</c> value reads a range of it); and by nothing else but a lookup of the row that seek found.
    /// </summary>
    private static async Task<bool> Seeks(DbConnection connection, string batch, string table, int columns)
    {
        var plans = await Plans(connection, batch);
        var reads = plans.SelectMany(p => p.Descendants()).Where(e => e.Name.LocalName is "IndexScan" or "TableScan" && Local(e, "Object").Any(o => (string?)o.Attribute("Table") == $"[{table}]")).ToList();
        var others = reads.Where(r => (string?)r.Attribute("Lookup") is not ("1" or "true")).ToList();
        if (others is not [var only])
            return false;
        if (Local(only, "Object").Any(o => ((string?)o.Attribute("Index"))?.StartsWith("[UQ__", StringComparison.Ordinal) == true) && only.Descendants().Any(e => e.Name.LocalName == "SeekKeys"))
            return true;
        return only.Descendants().Where(e => e.Name.LocalName == "Prefix" && (string?)e.Attribute("ScanType") == "EQ").SelectMany(p => Local(p, "RangeColumns")).SelectMany(c => Local(c, "ColumnReference")).Count() == columns;

        static IEnumerable<XElement> Local(XElement parent, string name) => parent.Elements().Where(e => e.Name.LocalName == name);
    }

    [Fact]
    public async Task A_view_with_top_is_read_by_a_scan_that_returns_a_row_twice()
    {
        const string from = "s.id, s.code, s.qty FROM dbo.stock AS s";
        string[] scanned = ["SELECT v.id, v.qty FROM dbo.topped AS v WHERE v.code = 1", "SELECT v.id, v.qty FROM dbo.offset_by_none AS v WHERE v.code = 1", "SELECT v.id, v.qty FROM dbo.hinted AS v WHERE v.code = 1"];
        string[] sought = ["SELECT v.id, v.qty FROM dbo.all_percent AS v WHERE v.code = 1", "SELECT v.id, v.qty FROM dbo.every AS v WHERE v.code = 1"];
        string[] views =
        [
            $"CREATE VIEW dbo.topped AS SELECT TOP (1000) {from} ORDER BY s.qty;",
            $"CREATE VIEW dbo.offset_by_none AS SELECT {from} ORDER BY s.qty OFFSET 0 ROWS;",
            $"CREATE VIEW dbo.hinted AS SELECT {from} WITH (INDEX(ix_qty));",
            $"CREATE VIEW dbo.all_percent AS SELECT TOP (100) PERCENT {from} ORDER BY s.qty;",
            $"CREATE VIEW dbo.every AS SELECT {from};",
        ];

        Assert.Equal(Each(scanned, Twice), await Looked(scanned, waits: true, setup: views));
        Assert.Equal(Each(sought, Once), await Looked(sought, waits: false, setup: views));
    }

    [Fact]
    public async Task A_view_with_a_window_function_is_read_by_a_scan_that_returns_a_row_twice()
    {
        // The window counts every row of the view, so the filter on the view can't be part of the read.
        const string columns = "s.id, s.code, s.qty";
        const string from = "FROM dbo.stock AS s";
        static string Read(string view) => $"SELECT v.id, v.qty + v.n - v.n AS qty FROM dbo.{view} AS v WHERE v.code = 1";
        string[] scanned = [Read("counted"), Read("numbered"), Read("summed"), Read("counted_inline()")];
        string[] sought = ["SELECT v.id, v.qty FROM dbo.counted AS v WHERE v.code = 1", Read("computed")];
        string[] views =
        [
            $"CREATE VIEW dbo.counted AS SELECT {columns}, COUNT(*) OVER () AS n {from};",
            $"CREATE VIEW dbo.numbered AS SELECT {columns}, ROW_NUMBER() OVER (ORDER BY s.qty) AS n {from};",
            $"CREATE VIEW dbo.summed AS SELECT {columns}, SUM(s.qty) OVER (PARTITION BY s.qty) AS n {from};",
            $"CREATE FUNCTION dbo.counted_inline () RETURNS TABLE AS RETURN SELECT {columns}, COUNT(*) OVER () AS n {from};",
            $"CREATE VIEW dbo.computed AS SELECT {columns}, CHECKSUM(NEWID()) % 9 AS n {from};",
        ];

        Assert.Equal(Each(scanned, Twice), await Looked(scanned, waits: true, setup: views));
        Assert.Equal(Each(sought, Once), await Looked(sought, waits: false, setup: views));
    }

    [Theory]
    [InlineData("id", true)]
    [InlineData("code", false)]
    public async Task Noexpand_reads_a_view_by_an_index_that_may_return_a_row_twice(string key, bool twice)
    {
        string[] bodies = ["SELECT v.id, v.qty FROM dbo.kept AS v WITH (NOEXPAND) WHERE v.code = 1"];

        Assert.Equal(
            Each(bodies, twice ? Twice : Once),
            await Looked(
                bodies,
                waits: twice,
                setup:
                [
                    "CREATE VIEW dbo.kept WITH SCHEMABINDING AS SELECT s.id, s.code, s.qty FROM dbo.stock AS s WHERE s.qty > 0;",
                    $"CREATE UNIQUE CLUSTERED INDEX ix_kept ON dbo.kept ({key});",
                    "CREATE INDEX ix_kept_qty ON dbo.kept (qty) INCLUDE (code);",
                ]));
    }

    [Theory]
    [InlineData(false, Twice, Ended)]
    [InlineData(true, None, Ended)]
    public async Task What_a_scan_locks_decides_whether_a_row_is_read_twice_or_missed(bool behind, string loose, string held)
    {
        static string Body(string level, string hint) => $"SET TRANSACTION ISOLATION LEVEL {level}; SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty){hint}) WHERE s.code = @key";
        string[] versions = ["ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;", "CREATE VIEW dbo.not_held AS SELECT s.id, s.code, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty), READCOMMITTEDLOCK);"];
        static string Viewed(string level) => $"SET TRANSACTION ISOLATION LEVEL {level}; SELECT v.id, v.qty FROM dbo.not_held AS v WHERE v.code = @key";

        // Rows read stay locked, so none passed is met again; only a lock on the range between them stops one from landing behind the scan.
        string[] nothing = [Body("READ COMMITTED", ""), Body("SERIALIZABLE", ", READCOMMITTED"), Body("SNAPSHOT", ", READCOMMITTEDLOCK"), Viewed("SERIALIZABLE"), Viewed("SNAPSHOT")];
        string[] rows = [Body("READ COMMITTED", ", UPDLOCK"), Body("REPEATABLE READ", "")];
        string[] range = [Body("READ COMMITTED", ", HOLDLOCK"), Body("SERIALIZABLE", "")];
        string[] committed = [Body("SNAPSHOT", "")];

        string[] expected = [.. Each(nothing, loose), .. Each(rows, behind ? None : Ended), .. Each(range, held)];
        Assert.Equal(expected, await Looked([.. nothing, .. rows, .. range], waits: true, behind, versions));
        Assert.Equal(Each(committed, behind ? "id,qty: 3,30" : Once), await Looked(committed, waits: false, behind, versions));
    }

    /// <summary>
    /// A filtered unique index allows one open loan for each key at any moment, but a read isn't one moment. While it waits between two rows, the first is closed and the second opened,
    /// and it returns both. So a query that repeats the index's filter is still warned of (HAR2111).
    /// </summary>
    [Theory]
    [InlineData(130, "", "id,qty: 1,1;50,50")]
    [InlineData(170, "", "id,qty: 1,1;50,50")]
    [InlineData(130, "TOP (1) ", "id,qty: 1,1")]
    [InlineData(170, "TOP (1) ", "id,qty: 1,1")]
    public async Task A_filtered_unique_index_s_one_row_is_read_as_two_when_another_row_takes_its_place(int level, string top, string returned)
    {
        await using var scratch = await server.ScratchAsync();
        string[] setup =
        [
            "CREATE TABLE dbo.loan (id int NOT NULL PRIMARY KEY, k int NOT NULL, state varchar(10) NOT NULL, qty int NOT NULL, pad char(300) NOT NULL DEFAULT 'x');",
            "CREATE UNIQUE INDEX ux_open ON dbo.loan (k) WHERE state = 'open';",
            "INSERT dbo.loan (id, k, state, qty) SELECT value, IIF(value <= 60, 1, value), IIF(value = 1, 'open', 'done'), value FROM GENERATE_SERIES(1, 3000);",
            $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};",
            $"CREATE PROCEDURE dbo.look @k int AS SET NOCOUNT ON; SELECT {top}id, qty FROM dbo.loan WHERE k = @k AND state = 'open';",
        ];
        foreach (var statement in setup)
            await scratch.ExecuteAsync(statement, Token);
        await using var writer = await scratch.OpenAsync(Token);
        await using var watcher = await scratch.OpenAsync(Token);
        await Read(writer, "BEGIN TRAN; UPDATE dbo.loan SET state = 'gone', qty = 0 WHERE id = 30;");

        var (reading, look) = await Start(scratch, "EXEC dbo.look 1;");
        if (top.Length == 0)
            await ScratchDatabase.BlockedByAsync(watcher, reading, await ScratchDatabase.SessionOfAsync(writer, Token), look, Token);
        else
            await look;
        await Read(writer, "UPDATE dbo.loan SET state = 'done' WHERE id = 1; UPDATE dbo.loan SET state = 'open' WHERE id = 50; COMMIT;");

        Assert.Equal(returned, await look);
    }

    /// <summary>The plans of a batch that turns <c>STATISTICS XML</c> on.</summary>
    private static async Task<List<XDocument>> Plans(DbConnection connection, string batch)
    {
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = (SqlCommand)connection.CreateCommand();
        command.CommandText = batch;
#pragma warning restore CA2100
        await using var reader = await command.ExecuteReaderAsync(Token);
        var plans = new List<XDocument>();
        do
        {
            while (await reader.ReadAsync(Token))
            {
                if (reader.GetName(0).StartsWith("Microsoft SQL Server", StringComparison.Ordinal))
                    plans.Add(XDocument.Parse(reader.GetString(0)));
            }
        }
        while (await reader.NextResultAsync(Token));
        return plans;
    }
}

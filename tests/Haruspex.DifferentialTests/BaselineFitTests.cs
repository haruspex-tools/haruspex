using System.Data;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Mssql;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The fit of one database within another (<see cref="IrFit"/>), held to the server. Each pair is a procedure as an
/// application was built against it (the baseline) and as the database now defines it (the candidate). Both versions are
/// deployed, each in a transaction of its own that is rolled back, and the application's generated functions, written from the
/// baseline, call each: against the baseline every call must return, and against the candidate a call must return exactly
/// when the operation finds nothing refused. A pair that doesn't fit makes the candidate return, or be sent, a real value the
/// application refuses or the procedure does: each such call must fail, and for the reason the finding gives, or, where the
/// server changes a value without an error, return something other than what was sent.
/// </summary>
/// <remarks>
/// The procedures are invented here, in schema <c>drift</c>, which no fixture uses. Every call of a run is made in the same
/// transaction, so the pairs are deployed together, one database for the baselines and one for the candidates.
/// </remarks>
public partial class BaselineFitTests(SqlServerFixture server)
{
    private const string Schema = "IF SCHEMA_ID(N'drift') IS NULL EXEC (N'CREATE SCHEMA drift');";

    /// <summary>How a call through the baseline's function ends against the candidate.</summary>
    /// <param name="Error">Null when it returns; <c>HaruspexResultError</c> when a schema refuses what came back; <c>RequestError</c> when the server refuses the call.</param>
    /// <param name="Number">For a <c>RequestError</c>, the server's error number.</param>
    private sealed record Ending(string? Error, int? Number = null)
    {
        public static Ending Returns { get; } = new(Error: null);

        public static Ending ResultRefused { get; } = new("HaruspexResultError");

        public static Ending Server(int number) => new("RequestError", number);
    }

    /// <summary>One pair: the procedure the application was built against, the one the database now has, a call, and what to expect.</summary>
    /// <param name="Name">What the pair shows, and the call's name.</param>
    /// <param name="Baseline">The procedure as the application knew it.</param>
    /// <param name="Candidate">The procedure as the database now defines it; null when it is gone.</param>
    /// <param name="Findings">What the operation finds, as <see cref="IrFitFinding.ToString"/> words each.</param>
    /// <param name="Ends">How the call ends against the candidate.</param>
    private sealed record Pair(string Name, string Baseline, string? Candidate, string[] Findings, Ending Ends)
    {
        /// <summary>The call's arguments, by name without the <c>@</c>; null for a function that takes none.</summary>
        public Dictionary<string, object?>? Params { get; init; }

        /// <summary>
        /// For a value the server may change without an error, what the call returns when the value sent arrived as sent: the
        /// first column of the first row. A call that returns anything else returned, but not what was sent.
        /// </summary>
        public string? Echoed { get; init; }

        /// <summary>The findings under <c>"objects": "strict"</c>, when they differ.</summary>
        public string[]? StrictFindings { get; init; }

        /// <summary>How the call ends under <c>"objects": "strict"</c>, when it differs.</summary>
        public Ending? StrictEnds { get; init; }

        /// <summary>The procedure's id.</summary>
        public string Id => Baseline.Split(' ', 4)[2];
    }

    /// <summary>A table both versions read, whose CHECK grows in the candidate, with a row only the candidate allows. An exact set of numbers, which every schema checks: a set of strings matched under a case-insensitive collation is a comment in the Zod module, which a value outside it passes. And a table of numbers with no set, whose candidate row is four digits long, for a string that grows past three characters.</summary>
    private static readonly (string Baseline, string Candidate) Tickets = (
        "CREATE TABLE drift.ticket (grade int NOT NULL CHECK (grade IN (1, 2))); CREATE TABLE drift.serial (num int NOT NULL);",
        "CREATE TABLE drift.ticket (grade int NOT NULL CHECK (grade IN (1, 2, 3))); CREATE TABLE drift.serial (num int NOT NULL);");

    private static readonly (string Baseline, string Candidate) TicketRows = (
        "INSERT INTO drift.ticket (grade) VALUES (1); INSERT INTO drift.serial (num) VALUES (12);",
        "INSERT INTO drift.ticket (grade) VALUES (3); INSERT INTO drift.serial (num) VALUES (1234);");

    private static readonly Pair[] Pairs =
    [
        new("a column that becomes nullable",
            "CREATE PROCEDURE drift.get_note AS SELECT CAST(1 AS int) AS id, CAST(N'a' AS nvarchar(10)) AS note;",
            "CREATE PROCEDURE drift.get_note AS SELECT CAST(1 AS int) AS id, CAST(NULL AS nvarchar(10)) AS note;",
            ["refused: drift.get_note results[0][].note: became nullable"],
            Ending.ResultRefused),
        new("a column that becomes non-null",
            "CREATE PROCEDURE drift.get_memo AS SELECT CAST(1 AS int) AS id, CAST(NULL AS nvarchar(10)) AS memo;",
            "CREATE PROCEDURE drift.get_memo AS SELECT CAST(1 AS int) AS id, CAST(N'a' AS nvarchar(10)) AS memo;",
            [],
            Ending.Returns),
        new("a new column",
            "CREATE PROCEDURE drift.get_label AS SELECT CAST(1 AS int) AS id;",
            "CREATE PROCEDURE drift.get_label AS SELECT CAST(1 AS int) AS id, CAST(2 AS int) AS extra;",
            ["ignored: drift.get_label results[0][].extra: added (number (int32), int)"],
            Ending.Returns)
        {
            StrictFindings = ["refused: drift.get_label results[0][].extra: added (number (int32), int)"],
            StrictEnds = Ending.ResultRefused,
        },
        new("a column removed",
            "CREATE PROCEDURE drift.get_tag AS SELECT CAST(1 AS int) AS id, CAST(N'a' AS nvarchar(10)) AS tag;",
            "CREATE PROCEDURE drift.get_tag AS SELECT CAST(1 AS int) AS id;",
            ["refused: drift.get_tag results[0][].tag: removed (string, nvarchar(10))"],
            Ending.ResultRefused),
        // A number cast to a string has no value set (decision 0229), so these two pairs differ only in length.
        new("a longer string",
            "CREATE PROCEDURE drift.get_code AS SELECT CAST(s.num AS nvarchar(3)) AS code FROM drift.serial AS s;",
            "CREATE PROCEDURE drift.get_code AS SELECT CAST(s.num AS nvarchar(6)) AS code FROM drift.serial AS s;",
            ["refused: drift.get_code results[0][].code: length changed from at most 3 to at most 6"],
            Ending.ResultRefused),
        new("a shorter string",
            "CREATE PROCEDURE drift.get_word AS SELECT CAST(t.grade AS nvarchar(6)) AS word FROM drift.ticket AS t;",
            "CREATE PROCEDURE drift.get_word AS SELECT CAST(t.grade AS nvarchar(3)) AS word FROM drift.ticket AS t;",
            [],
            Ending.Returns),
        new("a value set that grows",
            "CREATE PROCEDURE drift.list_tickets AS SELECT t.grade FROM drift.ticket AS t;",
            "CREATE PROCEDURE drift.list_tickets AS SELECT t.grade FROM drift.ticket AS t;",
            ["refused: drift.list_tickets results[0][].grade: value set grew: added 3"],
            Ending.ResultRefused),
        new("a wider integer",
            "CREATE PROCEDURE drift.get_qty AS SELECT CAST(200 AS tinyint) AS qty;",
            "CREATE PROCEDURE drift.get_qty AS SELECT CAST(300 AS smallint) AS qty;",
            ["refused: drift.get_qty results[0][].qty: type changed from number (uint8) to number (int16)"],
            Ending.ResultRefused),
        new("a narrower integer",
            "CREATE PROCEDURE drift.get_count AS SELECT CAST(300 AS smallint) AS n;",
            "CREATE PROCEDURE drift.get_count AS SELECT CAST(200 AS tinyint) AS n;",
            [],
            Ending.Returns),
        new("a new trailing result set",
            "CREATE PROCEDURE drift.get_sheet AS SELECT CAST(1 AS int) AS id;",
            "CREATE PROCEDURE drift.get_sheet AS SELECT CAST(1 AS int) AS id; SELECT CAST(2 AS int) AS more;",
            ["ignored: drift.get_sheet results[1]: added"],
            Ending.Returns)
        {
            StrictFindings = ["refused: drift.get_sheet results[1]: added"],
            StrictEnds = Ending.ResultRefused,
        },
        new("a result set removed",
            "CREATE PROCEDURE drift.get_pair AS SELECT CAST(1 AS int) AS id; SELECT CAST(2 AS int) AS more;",
            "CREATE PROCEDURE drift.get_pair AS SELECT CAST(1 AS int) AS id;",
            ["refused: drift.get_pair results[1]: removed"],
            Ending.ResultRefused),
        new("a result set that may now be missing",
            "CREATE PROCEDURE drift.get_both @show int AS SELECT CAST(1 AS int) AS id; SELECT CAST(2 AS int) AS more;",
            "CREATE PROCEDURE drift.get_both @show int AS SELECT CAST(1 AS int) AS id; IF @show = 1 SELECT CAST(2 AS int) AS more;",
            [
                "refused: drift.get_both results[1]: may now be missing",
                "refused: drift.get_both results[1]: number of items changed from exactly 1 to at most 1",
            ],
            Ending.ResultRefused)
        {
            Params = new() { ["show"] = 0 },
        },
        new("a key that may now be left out",
            "CREATE PROCEDURE drift.get_card AS SELECT CAST(1 AS int) AS id, CAST(N'a' AS nvarchar(10)) AS note FOR JSON PATH;",
            "CREATE PROCEDURE drift.get_card AS SELECT CAST(1 AS int) AS id, CAST(NULL AS nvarchar(10)) AS note FOR JSON PATH;",
            [
                "refused: drift.get_card results[0][].note: became nullable",
                "refused: drift.get_card results[0][].note: presence changed from always to omitted-when-null",
            ],
            Ending.ResultRefused),
        // A procedure that now returns one of two branches' results. The result's bounds hold whichever branch runs, so each
        // branch's array is bounded by them: a FOR JSON array that arrives has an item, and a query of one row returns one. Mode 2
        // runs the branch with a key more, which "objects": "strict" refuses.
        new("one JSON array that becomes two branches' arrays",
            "CREATE PROCEDURE drift.list_lots @mode int AS SELECT v.id FROM (VALUES (1), (2)) AS v(id) FOR JSON PATH;",
            "CREATE PROCEDURE drift.list_lots @mode int AS IF @mode = 1 SELECT v.id FROM (VALUES (1), (2)) AS v(id) FOR JSON PATH ELSE SELECT v.id, v.id AS extra FROM (VALUES (1), (2)) AS v(id) FOR JSON PATH;",
            ["ignored: drift.list_lots results[0][].extra: added (number (int32), int)"],
            Ending.Returns)
        {
            Params = new() { ["mode"] = 2 },
            StrictFindings = ["refused: drift.list_lots results[0][].extra: added (number (int32), int)"],
            StrictEnds = Ending.ResultRefused,
        },
        // n is 1 on every branch, the one value the baseline's set holds (decision 0229), so only the row's shape changes.
        new("a key added to one variant of a union, which another lists",
            "CREATE PROCEDURE drift.get_either AS IF 1 = 1 SELECT 1 AS a FOR JSON PATH ELSE SELECT 2 AS b FOR JSON PATH;",
            "CREATE PROCEDURE drift.get_either AS IF 1 = 1 SELECT 1 AS a, 3 AS b FOR JSON PATH ELSE SELECT 2 AS b FOR JSON PATH;",
            ["refused: drift.get_either results[0][].b: added (number (int32), int)"],
            Ending.ResultRefused),
        new("a key added to one variant of a union, which no other lists",
            "CREATE PROCEDURE drift.get_neither AS IF 1 = 1 SELECT 1 AS a FOR JSON PATH ELSE SELECT 2 AS b FOR JSON PATH;",
            "CREATE PROCEDURE drift.get_neither AS IF 1 = 1 SELECT 1 AS a, 3 AS c FOR JSON PATH ELSE SELECT 2 AS b FOR JSON PATH;",
            ["ignored: drift.get_neither results[0][].c: added (number (int32), int)"],
            Ending.Returns)
        {
            StrictFindings = ["refused: drift.get_neither results[0][].c: added (number (int32), int)"],
            StrictEnds = Ending.ResultRefused,
        },
        new("one row that becomes two branches' one row",
            "CREATE PROCEDURE drift.get_tally @mode int AS SELECT CAST(1 AS int) AS n;",
            "CREATE PROCEDURE drift.get_tally @mode int AS IF @mode = 1 SELECT CAST(1 AS int) AS n ELSE SELECT CAST(1 AS int) AS n, CAST(3 AS int) AS extra;",
            ["ignored: drift.get_tally results[0][].extra: added (number (int32), int)"],
            Ending.Returns)
        {
            Params = new() { ["mode"] = 2 },
            StrictFindings = ["refused: drift.get_tally results[0][].extra: added (number (int32), int)"],
            StrictEnds = Ending.ResultRefused,
        },
        new("one row that becomes two branches', one of which may return none",
            "CREATE PROCEDURE drift.get_tote @mode int AS SELECT CAST(1 AS int) AS n;",
            "CREATE PROCEDURE drift.get_tote @mode int AS IF @mode = 1 SELECT CAST(1 AS int) AS n ELSE SELECT v.n, v.n AS extra FROM (VALUES (1)) AS v(n) WHERE @mode = 1;",
            [
                "refused: drift.get_tote results[0]: number of items changed from exactly 1 to at most 1",
                "refused: drift.get_tote results[0]: number of items changed from exactly 1 to at most 1",
                "ignored: drift.get_tote results[0][].extra: added (number (int32), int)",
            ],
            Ending.ResultRefused)
        {
            Params = new() { ["mode"] = 2 },
            StrictFindings =
            [
                "refused: drift.get_tote results[0]: number of items changed from exactly 1 to at most 1",
                "refused: drift.get_tote results[0]: number of items changed from exactly 1 to at most 1",
                "refused: drift.get_tote results[0][].extra: added (number (int32), int)",
            ],
        },
        new("a new parameter without a default",
            "CREATE PROCEDURE drift.find_order @id int AS SELECT @id AS id;",
            "CREATE PROCEDURE drift.find_order @id int, @channel varchar(10) AS SELECT @id AS id;",
            ["refused: drift.find_order parameters[\"@channel\"]: added (string, varchar(10))"],
            Ending.Server(201))
        {
            Params = new() { ["id"] = 1 },
        },
        new("a new parameter with a default",
            "CREATE PROCEDURE drift.find_line @id int AS SELECT @id AS id;",
            "CREATE PROCEDURE drift.find_line @id int, @channel varchar(10) = 'web' AS SELECT @id AS id;",
            ["ignored: drift.find_line parameters[\"@channel\"]: added (string, varchar(10))"],
            Ending.Returns)
        {
            Params = new() { ["id"] = 1 },
        },
        new("a parameter removed",
            "CREATE PROCEDURE drift.find_item @id int, @channel varchar(10) = 'web' AS SELECT @id AS id;",
            "CREATE PROCEDURE drift.find_item @id int AS SELECT @id AS id;",
            ["refused: drift.find_item parameters[\"@channel\"]: removed (string, varchar(10))"],
            Ending.Server(8144))
        {
            Params = new() { ["id"] = 1, ["channel"] = "shop" },
        },
        new("a parameter that loses its default",
            "CREATE PROCEDURE drift.find_batch @id int = 0 AS SELECT @id AS id;",
            "CREATE PROCEDURE drift.find_batch @id int AS SELECT @id AS id;",
            ["refused: drift.find_batch parameters[\"@id\"]: no longer has a default"],
            Ending.Server(201))
        {
            Params = [],
        },
        new("a narrower parameter",
            "CREATE PROCEDURE drift.find_size @qty int AS SELECT CAST(@qty AS int) AS qty;",
            "CREATE PROCEDURE drift.find_size @qty tinyint AS SELECT CAST(@qty AS int) AS qty;",
            ["refused: drift.find_size parameters[\"@qty\"]: type changed from number (int32) to number (uint8)"],
            Ending.Server(8114))
        {
            Params = new() { ["qty"] = 300 },
        },
        new("a wider parameter",
            "CREATE PROCEDURE drift.find_lot @qty int AS SELECT CAST(@qty AS int) AS qty;",
            "CREATE PROCEDURE drift.find_lot @qty bigint AS SELECT CAST(@qty AS int) AS qty;",
            [],
            Ending.Returns)
        {
            Params = new() { ["qty"] = 300 },
        },
        new("a parameter no longer output",
            "CREATE PROCEDURE drift.count_lines @n int = NULL OUTPUT AS SET @n = 3; SELECT CAST(1 AS int) AS id;",
            "CREATE PROCEDURE drift.count_lines @n int = NULL AS SELECT CAST(1 AS int) AS id;",
            ["refused: drift.count_lines parameters[\"@n\"]: is no longer an output parameter"],
            Ending.Server(8162))
        {
            Params = new() { ["n"] = 0 },
        },
        new("a key left out when null that now arrives as null",
            "CREATE PROCEDURE drift.get_slip AS SELECT CAST(1 AS int) AS id, CAST(NULL AS nvarchar(10)) AS note FOR JSON PATH;",
            "CREATE PROCEDURE drift.get_slip AS SELECT CAST(1 AS int) AS id, CAST(NULL AS nvarchar(10)) AS note FOR JSON PATH, INCLUDE_NULL_VALUES;",
            ["refused: drift.get_slip results[0][].note: presence changed from omitted-when-null to always"],
            Ending.ResultRefused),
        new("a JSON result that may now not be sent",
            "CREATE PROCEDURE drift.get_stub @show int AS SELECT CAST(1 AS int) AS id WHERE @show = 1 FOR JSON PATH;",
            "CREATE PROCEDURE drift.get_stub @show int AS IF @show = 1 SELECT CAST(1 AS int) AS id FOR JSON PATH;",
            ["refused: drift.get_stub results[0]: may now be missing"],
            Ending.ResultRefused)
        {
            Params = new() { ["show"] = 0 },
        },
        new("a decimal with more places",
            "CREATE PROCEDURE drift.get_price AS SELECT CAST(1.25 AS decimal(10, 2)) AS price;",
            "CREATE PROCEDURE drift.get_price AS SELECT CAST(1.255 AS decimal(12, 3)) AS price;",
            [
                "refused: drift.get_price results[0][].price: lower bound changed from at least -99999999.99 to at least -999999999.999",
                "refused: drift.get_price results[0][].price: upper bound changed from at most 99999999.99 to at most 999999999.999",
                "refused: drift.get_price results[0][].price: digits changed from precision 10, scale 2 to precision 12, scale 3",
            ],
            Ending.ResultRefused),
        new("a date and time parameter of a narrower range",
            "CREATE PROCEDURE drift.find_slot @d datetime2(7) AS SELECT CONVERT(varchar(27), @d, 126) AS d;",
            "CREATE PROCEDURE drift.find_slot @d smalldatetime AS SELECT CONVERT(varchar(27), @d, 126) AS d;",
            ["refused: drift.find_slot parameters[\"@d\"]: SQL type changed from datetime2(7) to smalldatetime"],
            Ending.Server(8114))
        {
            Params = new() { ["d"] = "2100-01-01T00:00:00" },
        },
        new("a date and time parameter of a coarser fraction",
            "CREATE PROCEDURE drift.find_tick @d datetime2(7) AS SELECT CONVERT(varchar(27), @d, 126) AS d;",
            "CREATE PROCEDURE drift.find_tick @d datetime2(0) AS SELECT CONVERT(varchar(27), @d, 126) AS d;",
            ["refused: drift.find_tick parameters[\"@d\"]: SQL type changed from datetime2(7) to datetime2(0)"],
            Ending.Returns)
        {
            Params = new() { ["d"] = "2026-11-16T08:30:00.1234567" },
            Echoed = "2026-11-16T08:30:00.1234567",
        },
        new("a parameter whose type is unknown",
            "CREATE PROCEDURE drift.find_node @b int AS SELECT CAST(1 AS int) AS id;",
            "CREATE PROCEDURE drift.find_node @b hierarchyid AS SELECT CAST(1 AS int) AS id;",
            ["refused: drift.find_node parameters[\"@b\"]: type changed from number (int32) to unknown (unsupported-sql-type)"],
            Ending.Server(206))
        {
            Params = new() { ["b"] = 1 },
        },
        new("a built-in parameter type the IR doesn't model, unchanged",
            "CREATE PROCEDURE drift.find_path @p hierarchyid AS SELECT CAST(1 AS int) AS id;",
            "CREATE PROCEDURE drift.find_path @p hierarchyid AS SELECT CAST(1 AS int) AS id;",
            [],
            Ending.Returns)
        {
            Params = new() { ["p"] = "/1/" },
        },
        new("a binary result that became longer",
            "CREATE PROCEDURE drift.get_digest AS SELECT CAST(0x0102 AS varbinary(2)) AS d;",
            "CREATE PROCEDURE drift.get_digest AS SELECT CAST(0x010203 AS varbinary(4)) AS d;",
            ["refused: drift.get_digest results[0][].d: length changed from at most 2 bytes to at most 4 bytes"],
            Ending.ResultRefused),
        new("a binary parameter that became shorter, which the server cuts short without an error",
            "CREATE PROCEDURE drift.find_blob @b varbinary(4) AS SELECT CONVERT(varchar(20), @b, 1) AS b;",
            "CREATE PROCEDURE drift.find_blob @b varbinary(2) AS SELECT CONVERT(varchar(20), @b, 1) AS b;",
            ["refused: drift.find_blob parameters[\"@b\"]: length changed from at most 4 bytes to at most 2 bytes"],
            Ending.Returns)
        {
            Params = new() { ["b"] = new MssqlDriver.BytesValue(Convert.ToBase64String([1, 2, 3, 4])) },
            Echoed = "0x01020304",
        },
        new("a binary parameter that became longer",
            "CREATE PROCEDURE drift.find_wide @b varbinary(4) AS SELECT CONVERT(varchar(20), @b, 1) AS b;",
            "CREATE PROCEDURE drift.find_wide @b varbinary(8) AS SELECT CONVERT(varchar(20), @b, 1) AS b;",
            [],
            Ending.Returns)
        {
            Params = new() { ["b"] = new MssqlDriver.BytesValue(Convert.ToBase64String([1, 2, 3, 4])) },
            Echoed = "0x01020304",
        },
        new("a procedure that is gone",
            "CREATE PROCEDURE drift.retired AS SELECT CAST(1 AS int) AS id;",
            null,
            ["refused: drift.retired: removed"],
            Ending.Server(2812)),

        // Last: a value returned to an OUTPUT parameter that its declared type can't hold fails the call (8114) and rolls back the
        // transaction the calls share, which a call after it would find gone.
        new("an OUTPUT parameter widened, whose value comes back",
            "CREATE PROCEDURE drift.get_total @n int OUTPUT AS SET @n = 5; SELECT CAST(1 AS int) AS id;",
            "CREATE PROCEDURE drift.get_total @n bigint OUTPUT AS SET @n = 3000000000; SELECT CAST(1 AS int) AS id;",
            ["refused: drift.get_total parameters[\"@n\"]: type changed from number (int32) to number (int64)"],
            Ending.Server(8114))
        {
            Params = new() { ["n"] = 0 },
        },
    ];

    private static IrDocument Module(Func<Pair, string?> procedure, string tickets) =>
        InferProcedure.Infer(
            "drift.*",
            [("schema.sql", "CREATE SCHEMA drift;"), ("ticket.sql", tickets), .. Pairs.Select(procedure).OfType<string>().Select((p, i) => ($"p{i}.sql", p))]);

    private static IrDocument Baselines => Module(p => p.Baseline, Tickets.Baseline);

    private static IrDocument Candidates => Module(p => p.Candidate, Tickets.Candidate);

    private static IReadOnlyList<string> Deployed(Func<Pair, string?> procedure, string tickets, string rows) =>
        [Schema, tickets, rows, .. Pairs.Select(procedure).OfType<string>()];

    private static List<GeneratedFunctions.Call> Calls(IrDocument baselines) =>
        [.. Pairs.Select(p => new GeneratedFunctions.Call(p.Name, MssqlEmitter.FunctionName(baselines.Objects.Single(o => o.Id == p.Id).Name), p.Params))];

    [Fact]
    public async Task Every_call_returns_from_the_database_the_application_was_built_against()
    {
        var baselines = Baselines;

        var responses = await GeneratedFunctions.RunAsync(
            server, baselines, Deployed(p => p.Baseline, Tickets.Baseline, TicketRows.Baseline), Calls(baselines), TestContext.Current.CancellationToken);

        Assert.All(responses, r => Assert.True(r.Error is null, $"{r.Name}: {r.Error}"));
        Assert.All(Pairs.Zip(responses).Where(p => p.First.Echoed is not null), p => Assert.Equal(p.First.Echoed, First(p.Second)));
    }

    /// <summary>The first column of the first row a call returned, as text; null when there is none.</summary>
    private static string? First(GeneratedFunctions.Response response) =>
        response.Value is { ValueKind: System.Text.Json.JsonValueKind.Array } rows && rows.GetArrayLength() > 0
            ? rows[0].EnumerateObject().Select(c => c.Value.ToString()).FirstOrDefault()
            : null;

    [Fact]
    public void Each_pair_has_the_findings_it_is_written_with()
    {
        var findings = IrFit.Of(Baselines, Candidates, new IrFitOptions());
        var strict = IrFit.Of(Baselines, Candidates, new IrFitOptions { StrictObjects = true });

        Assert.All(Pairs, p =>
        {
            Assert.Equal(p.Findings, findings.Where(f => f.Change.Object == p.Id).Select(f => f.ToString()));
            Assert.Equal(p.StrictFindings ?? p.Findings, strict.Where(f => f.Change.Object == p.Id).Select(f => f.ToString()));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_returns_from_the_candidate_exactly_when_nothing_is_refused_and_otherwise_fails_as_the_finding_says(bool strict)
    {
        var baselines = Baselines;
        var findings = IrFit.Of(baselines, Candidates, new IrFitOptions { StrictObjects = strict });

        var responses = await GeneratedFunctions.RunAsync(
            server, baselines, Deployed(p => p.Candidate, Tickets.Candidate, TicketRows.Candidate), Calls(baselines), TestContext.Current.CancellationToken, strict);

        Assert.All(Pairs.Zip(responses), pair =>
        {
            var (p, response) = pair;
            var fits = findings.Where(f => f.Change.Object == p.Id).All(f => f.Verdict == IrFitVerdict.Ignored);
            var ends = (strict ? p.StrictEnds : null) ?? p.Ends;
            var asSent = response.Error is null && (p.Echoed is null || p.Echoed == First(response));
            Assert.True(fits == asSent, $"{p.Name}: the operation says it {(fits ? "fits" : "doesn't")}, and the call {(response.Error is null ? $"returned {First(response)}" : $"failed: {response.Error}")}");
            Assert.Equal(ends, new Ending(response.Error?.Name, response.Error is { IsRequestError: true } ? response.Error.Number : null));
        });
    }

    /// <summary>
    /// An <c>xml</c> schema collection changed under its name: the IR holds both definitions (0.48), which differ, so the operation
    /// refuses it, and the call the application already makes fails against the new definition. Run in a database of
    /// its own, whose writes are committed, and called through SqlClient as the generated function's driver sends the value: a
    /// schema collection created in the shared database's open transaction deadlocks the call that uses it (observed, 1205).
    /// </summary>
    [Fact]
    public async Task An_xml_schema_collection_redefined_under_its_name_is_refused_and_fails_the_old_call()
    {
        var token = TestContext.Current.CancellationToken;
        var (before, after) = (Collection("xs:string"), Collection("xs:int"));
        const string Procedure = "CREATE PROCEDURE drift.take @v xml(drift.sc) AS SELECT CAST(1 AS int) AS id;";

        var findings = IrFit.Of(Take(before, Procedure), Take(after, Procedure), new IrFitOptions());
        var finding = Assert.Single(findings);
        Assert.Equal((IrChangeKind.XmlSchemaCollectionChanged, "parameters[\"@v\"]", IrFitVerdict.Refused), (finding.Change.Kind, finding.Change.Path, finding.Verdict));

        await using var database = await server.ScratchAsync();
        await database.ExecuteAsync("CREATE SCHEMA drift;", token);
        await database.ExecuteAsync(before, token);
        await database.ExecuteAsync(Procedure, token);
        Assert.Null(await CallAsync(database, Xml(), token));

        await database.ExecuteAsync("DROP PROCEDURE drift.take;", token);
        await database.ExecuteAsync("DROP XML SCHEMA COLLECTION drift.sc;", token);
        await database.ExecuteAsync(after, token);
        await database.ExecuteAsync(Procedure, token);
        Assert.Equal(6926, await CallAsync(database, Xml(), token));

        static string Collection(string type) =>
            $"CREATE XML SCHEMA COLLECTION drift.sc AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"a\" type=\"{type}\"/></xs:schema>';";

        // A string, as the driver sends one (nvarchar).
        static SqlParameter Xml() => new("@v", SqlDbType.NVarChar, -1) { Value = "<a>abc</a>" };
    }

    private static IrDocument Take(string type, string procedure) =>
        InferProcedure.Infer("drift.*", ("schema.sql", "CREATE SCHEMA drift;"), ("type.sql", type), ("take.sql", procedure));

    /// <summary>Calls <c>drift.take</c> with <paramref name="argument"/>: null when it returns, or the server's error number.</summary>
    private static async Task<int?> CallAsync(ScratchDatabase database, SqlParameter argument, CancellationToken token)
    {
        await using var connection = await database.OpenAsync(token);
        await using var command = new SqlCommand("drift.take", connection) { CommandType = CommandType.StoredProcedure };
        command.Parameters.Add(argument);
        try
        {
            await command.ExecuteNonQueryAsync(token);
            return null;
        }
        catch (SqlException e)
        {
            return e.Number;
        }
    }
}

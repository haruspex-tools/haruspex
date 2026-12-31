using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a caller without <c>UNMASK</c> reads of a masked column, and of what is computed from one, observed as a user who holds
/// only <c>SELECT</c> and <c>EXECUTE</c>: the rules masked columns are inferred by (the inference README's "Masked columns";
/// docs/decisions/0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md). Each value is read as SqlClient
/// hands it over: a string in brackets, so that padding shows, and bytes in hex. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class MaskingObservationTests(SqlServerFixture server)
{
    /// <summary>A user without <c>UNMASK</c>, made for each test and gone with its transaction or its database.</summary>
    private const string Reader = "CREATE USER obs_mask_reader WITHOUT LOGIN; GRANT SELECT TO obs_mask_reader; GRANT EXECUTE TO obs_mask_reader;";

    /// <summary>
    /// Runs <paramref name="setup"/> as the tests' own login, then <paramref name="query"/> as <see cref="Reader"/>: each result set
    /// as <c>name: value,value;value,value</c>, sets apart by <c> | </c>, or the error's number after <c>!</c>.
    /// </summary>
    private async Task<string> AsReader(string[] setup, string query, string user = "obs_mask_reader")
    {
        await server.RequireAsync();
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await server.WriteAsync(cancel);
        foreach (var batch in (string[])[Reader, .. setup])
        {
            await using var create = session.Command(batch);
            await create.ExecuteNonQueryAsync(cancel);
        }

        await using var command = session.Command(As(user, query));
        return await Sets(command, cancel);
    }

    /// <summary>
    /// As <see cref="AsReader"/>, in a database of the test's own where every statement commits: for a test whose batches change
    /// a table and then read the catalogue. In one open transaction they can deadlock with themselves. The read makes the server
    /// create or update statistics on its system tables, in a transaction of its own that waits for the locks the change still
    /// holds; the deadlock monitor ends one such wait after another, 24 in one batch on a busy server, which took 25.6 s and
    /// timed out.
    /// </summary>
    private async Task<string> AsReaderCommitted(string[] setup, string query)
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in (string[])[Reader, .. setup])
            await scratch.ExecuteAsync(batch, cancel);

        await using var connection = await scratch.OpenAsync(cancel);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every query is this class's own.
        command.CommandText = As("obs_mask_reader", query);
#pragma warning restore CA2100
        return await Sets(command, cancel);
    }

    private static string As(string user, string query) => $"EXECUTE AS USER = N'{user}'; {query}; REVERT;";

    private static async Task<string> Sets(SqlCommand command, CancellationToken cancel)
    {
        var sets = new List<string>();
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancel);
            do
            {
                if (reader.FieldCount == 0)
                    continue;
                var rows = new List<string>();
                while (await reader.ReadAsync(cancel))
                    rows.Add(string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(i => Text(reader.GetValue(i)))));
                sets.Add($"{string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(reader.GetName))}: {string.Join(";", rows)}");
            }
            while (await reader.NextResultAsync(cancel));
        }
        catch (SqlException e)
        {
            sets.Add($"! {e.Number}");
        }

        return string.Join(" | ", sets);
    }

    private static string Text(object value) => value switch
    {
        DBNull => "null",
        string s => $"[{s}]",
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        bool b => b ? "true" : "false",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.'),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture),
        TimeSpan t => t.ToString("c", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    /// <summary>
    /// A masked column of each type each function takes, holding a value and NULL: what the reader receives of each. Every mask is
    /// of the column's type and never longer than it, but not padded to a fixed length, and as short as the mask however long the
    /// value: so an empty string becomes four characters, or a partial mask's padding, and a <c>char(6)</c> four. NULL stays NULL,
    /// and nothing else becomes it.
    /// </summary>
    public static TheoryData<string, string, string> Masks { get; } = new()
    {
        { "int MASKED WITH (FUNCTION = 'default()')", "4", "0;null" },
        { "tinyint MASKED WITH (FUNCTION = 'default()')", "200", "0;null" },
        { "decimal(5,2) MASKED WITH (FUNCTION = 'default()')", "123.45", "0.00;null" },
        { "money MASKED WITH (FUNCTION = 'default()')", "12.34", "0.0000;null" },
        { "float MASKED WITH (FUNCTION = 'default()')", "1.5", "0;null" },
        { "bit MASKED WITH (FUNCTION = 'default()')", "1", "false;null" },
        { "char(2) MASKED WITH (FUNCTION = 'default()')", "'AB'", "[xx];null" },
        { "char(6) MASKED WITH (FUNCTION = 'default()')", "'ABCDEF'", "[xxxx];null" },
        { "nchar(6) MASKED WITH (FUNCTION = 'default()')", "N'ABCDEF'", "[xxxx];null" },
        { "varchar(1) MASKED WITH (FUNCTION = 'default()')", "'Z'", "[x];null" },
        { "varchar(10) MASKED WITH (FUNCTION = 'default()')", "''", "[xxxx];null" },
        { "nvarchar(max) MASKED WITH (FUNCTION = 'default()')", "N'{\"a\":1}'", "[xxxx];null" },
        { "binary(4) MASKED WITH (FUNCTION = 'default()')", "0x01020304", "0x30;null" },
        { "varbinary(10) MASKED WITH (FUNCTION = 'default()')", "0x0102", "0x30;null" },
        { "date MASKED WITH (FUNCTION = 'default()')", "'2024-05-06'", "1900-01-01 00:00:00;null" },
        { "time MASKED WITH (FUNCTION = 'default()')", "'12:34:56'", "00:00:00;null" },
        { "datetime2(3) MASKED WITH (FUNCTION = 'default()')", "'2024-05-06T07:08:09.123'", "1900-01-01 00:00:00;null" },
        { "uniqueidentifier MASKED WITH (FUNCTION = 'default()')", "'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "00000000-0000-0000-0000-000000000000;null" },
        { "xml MASKED WITH (FUNCTION = 'default()')", "'<a/>'", "[<masked />];null" },
        { "json MASKED WITH (FUNCTION = 'default()')", "'{\"a\":1}'", "[{\"masked\":true}];null" },
        { "varchar(5) MASKED WITH (FUNCTION = 'email()')", "'a@b.c'", "[aXXX@];null" },
        { "nvarchar(40) MASKED WITH (FUNCTION = 'email()')", "N'someone@example.com'", "[sXXX@XXXX.com];null" },
        { "varchar(10) MASKED WITH (FUNCTION = 'email()')", "''", "[xxxx];null" },
        { "varchar(4) MASKED WITH (FUNCTION = 'partial(1, \"XXXXXXXX\", 1)')", "'abcd'", "[aXXX];null" },
        { "varchar(20) MASKED WITH (FUNCTION = 'partial(2, \"-\", 0)')", "'abcdefghijklmnopqrst'", "[ab-];null" },
        { "varchar(4) MASKED WITH (FUNCTION = 'partial(1, \"XX\", 1)')", "''", "[XX];null" },
        { "datetime2(3) MASKED WITH (FUNCTION = 'datetime(\"Y\")')", "'2024-05-06T07:08:09.123'", "2000-05-06 07:08:09;null" },
        { "datetimeoffset MASKED WITH (FUNCTION = 'datetime(\"M\")')", "'2024-05-06T07:08:09+02:00'", "2024-01-06 07:08:09 +00:00;null" },
    };

    [Theory]
    [MemberData(nameof(Masks))]
    public async Task Each_mask_is_a_value_of_its_column_s_type_no_longer_than_it_and_null_only_for_null(string declaration, string stored, string expected)
    {
        await server.NeedsAnyInAsync($"CREATE TABLE t (v {declaration} NULL)");
        var observed = await AsReader(
            [$"CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, v {declaration} NULL); INSERT dbo.obs_mask VALUES (1, {stored}), (2, NULL);"],
            "SELECT v FROM dbo.obs_mask ORDER BY id");

        Assert.Equal($"v: {expected}", observed);
    }

    [Fact]
    public async Task A_random_mask_draws_from_its_range_which_must_lie_in_the_column_s_type()
    {
        var drawn = await AsReaderCommitted(
            ["""
            CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'random(10, 20)') NOT NULL CHECK (n BETWEEN 1 AND 5),
                d decimal(4,1) MASKED WITH (FUNCTION = 'random(1, 5)') NOT NULL);
            INSERT dbo.obs_mask SELECT TOP (200) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)), 3, 2.5 FROM sys.all_columns;
            """],
            "SELECT CASE WHEN COUNT(*) = 200 THEN 'all' END AS rows FROM dbo.obs_mask; SELECT n, d FROM dbo.obs_mask");
        var values = drawn.Split(" | ")[1]["n,d: ".Length..].Split(';').Select(r => r.Split(',')).ToList();

        Assert.All(values, v => Assert.InRange(int.Parse(v[0], CultureInfo.InvariantCulture), 10, 20));
        Assert.All(values, v => Assert.InRange(decimal.Parse(v[1], CultureInfo.InvariantCulture), 1m, 5m));
        Assert.Contains(values, v => v[0] != "15");

        // A range the type can't hold is refused when the column is declared.
        Assert.Equal(16005, (await ObservedCall.Run(server, [], "CREATE TABLE dbo.obs_mask_wide (a tinyint MASKED WITH (FUNCTION = 'random(1, 1000)') NULL);")).Error);
        Assert.Equal(16005, (await ObservedCall.Run(server, [], "CREATE TABLE dbo.obs_mask_wide (a decimal(4,1) MASKED WITH (FUNCTION = 'random(1, 100000)') NULL);")).Error);
    }

    [Fact]
    public async Task An_expression_computed_from_a_masked_column_is_masked_as_a_whole()
    {
        var observed = await AsReader(
            ["""
            CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NULL, c char(6) MASKED WITH (FUNCTION = 'default()') NOT NULL, v varchar(1) MASKED WITH (FUNCTION = 'default()') NOT NULL);
            INSERT dbo.obs_mask VALUES (1, 4, 'ABCDEF', 'Z'), (2, NULL, 'ABCDEF', 'Y');
            """],
            """
            SELECT n + 1 AS plus, '[' + v + ']' AS wrapped, DATALENGTH(c) AS length, CAST(c AS char(10)) AS cast, ISNULL(n, 7) AS isnull_,
                   NULLIF(n, 4) AS nullif_, CASE WHEN id = 1 THEN n ELSE 9 END AS chosen, COUNT(n) OVER () AS counted
            FROM dbo.obs_mask ORDER BY id
            """);

        // Every one is its type's mask, '[' + v + ']' a varchar(3), even 9 and 7, which don't come from the column; NULL is NULL.
        Assert.Equal("plus,wrapped,length,cast,isnull_,nullif_,chosen,counted: 0,[xxx],0,[xxxx],0,null,0,0;null,[xxx],0,[xxxx],0,null,0,0", observed);
    }

    [Fact]
    public async Task Isnull_is_masked_by_its_second_argument_even_where_the_first_is_json_never_null()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        var observed = await AsReader(
            ["""
            CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, p json NOT NULL, s varchar(9) MASKED WITH (FUNCTION = 'default()') NOT NULL, d nvarchar(max) MASKED WITH (FUNCTION = 'default()') NOT NULL);
            INSERT dbo.obs_mask VALUES (1, N'{"a":1}', 'red', N'{"b":2}');
            """],
            """
            SELECT ISNULL(JSON_OBJECT('z': id), s) AS made, JSON_ARRAY(ISNULL(JSON_OBJECT('z': id), s)) AS held, ISNULL(CAST(JSON_OBJECT('z': id) AS nvarchar(max)), s) AS text,
                   CAST(JSON_OBJECT('x': ISNULL(p, d)) AS nvarchar(max)) AS typed, ISNULL(JSON_OBJECT('z': id), 'q') AS plain
            FROM dbo.obs_mask
            """);

        Assert.Equal("made,held,text,typed,plain: [xxxx],[xxxx],[xxxx],[xxxx],[{\"z\":1}]", observed);
    }

    /// <summary>What each argument is of in the observations of calls: masked numbers and strings, each beside one that isn't.</summary>
    private static readonly string[] Rack =
    [
        """
        CREATE TABLE dbo.obs_rack (id int NOT NULL PRIMARY KEY, a int NOT NULL, m int MASKED WITH (FUNCTION = 'default()') NOT NULL, s varchar(20) MASKED WITH (FUNCTION = 'default()') NOT NULL, k varchar(20) MASKED WITH (FUNCTION = 'default()') NOT NULL);
        INSERT dbo.obs_rack VALUES (1, 5, 1, '$.a', 'json');
        """,
        "CREATE FUNCTION dbo.obs_seven (@x int) RETURNS int AS BEGIN RETURN 7; END",
        "CREATE FUNCTION dbo.obs_same (@x int) RETURNS int AS BEGIN RETURN @x; END",
    ];

    /// <summary>Whether each expression, as the one key of an object, is given to the reader as its mask: <c>xxxx</c> in place of the object.</summary>
    private async Task<string[]> MaskedInJson(string[] expressions, string[]? setup = null)
    {
        var observed = await AsReader(setup ?? Rack, string.Join(";\n", expressions.Select(e => $"SELECT JSON_OBJECT('x': {e}) AS r FROM dbo.obs_rack")));
        return [.. observed.Split(" | ").Zip(expressions, (set, e) => set == "r: [xxxx]" ? e : $"not masked: {set}")];
    }

    [Fact]
    public async Task A_call_is_masked_by_any_argument()
    {
        string[] calls =
        [
            "COUNT(m) OVER ()", "COUNT_BIG(m) OVER ()", "COUNT(m) OVER () + 1", "(SELECT COUNT(DISTINCT m) FROM dbo.obs_rack)",
            "(SELECT CHECKSUM_AGG(m) FROM dbo.obs_rack)", "(SELECT APPROX_COUNT_DISTINCT(m) FROM dbo.obs_rack)", "(SELECT COUNT(m) AS n FROM dbo.obs_rack FOR JSON PATH)",
            "FORMATMESSAGE('%d', m)", "SESSION_CONTEXT(CAST(s AS nvarchar(128)))", "SERVERPROPERTY(s)", "SQL_VARIANT_PROPERTY(m, 'BaseType')", "OBJECTPROPERTYEX(m, 'IsTable')",
            "COLLATIONPROPERTY(s, 'CodePage')", "STRING_ESCAPE('a', k)", "JSON_VALUE(N'{\"a\":1}', s)", "JSON_QUERY(N'{\"a\":[1]}', s)", "JSON_MODIFY(N'{\"a\":1}', s, 2)",
            "JSON_OBJECT(s: a)", "JSON_OBJECT('k': a, s: a)", "ISNULL(a, m)", "COALESCE(a, m)", "LEFT('abc', m)", "CONVERT(varchar(30), GETDATE(), m)",
            "dbo.obs_same(m)", "dbo.obs_same((SELECT MAX(m) FROM dbo.obs_rack))", "dbo.obs_same(COUNT(m) OVER ())",
        ];

        // SESSION_CONTEXT of a key nobody set and SERVERPROPERTY of no property are NULL, whose key is null, so each stays an object without a mask.
        Assert.Equal(calls, await MaskedInJson(calls));

        const string Aggregate = "(SELECT JSON_OBJECTAGG(s: a) FROM dbo.obs_rack)";
        await server.NeedsAnyInAsync(Aggregate);
        Assert.Equal([Aggregate], await MaskedInJson([Aggregate]));
    }

    /// <summary>Masked values that methods and properties read, and XML that isn't masked, whose methods may name a column.</summary>
    private static readonly string[] Shapes =
    [
        """
        CREATE TABLE dbo.obs_rack (id int NOT NULL PRIMARY KEY, a int NOT NULL, x xml NOT NULL, m int MASKED WITH (FUNCTION = 'default()') NOT NULL, d datetime2 MASKED WITH (FUNCTION = 'default()') NOT NULL,
            g geography MASKED WITH (FUNCTION = 'default()') NOT NULL, h hierarchyid MASKED WITH (FUNCTION = 'default()') NOT NULL);
        INSERT dbo.obs_rack VALUES (1, 5, '<a>1</a>', 1, '2020-01-02', geography::Point(1, 2, 4326), '/1/');
        """,
    ];

    [Fact]
    public async Task A_method_or_property_is_masked_by_the_value_it_is_read_from_and_by_its_arguments()
    {
        string[] read =
        [
            "g.STAsText()", "obs_rack.g.STAsText()", "(g).STAsText()", "g.Lat", "obs_rack.g.Lat", "(g).Lat", "h.GetLevel()", "h.GetAncestor(1).ToString()",
            "CAST('/1/' AS hierarchyid).GetAncestor(m).ToString()", "geography::Point(1, 2, 4326).STBuffer(m).STArea()", "geography::Point(m, 2, 4326).Lat", "{fn EXTRACT(YEAR FROM d)}",
        ];

        Assert.Equal(read, await MaskedInJson(read, Shapes));
    }

    [Fact]
    public async Task A_column_an_xml_method_s_path_names_masks_what_it_gives()
    {
        string[] named =
        [
            "x.value('sql:column(\"m\")', 'int')", "x.value('sql:column(\"obs_rack.m\")', 'int')", "x.value('sql:column(\"[obs_rack].[m]\")', 'int')", "x.value('sql:column(''m'')', 'int')",
            "x.value('sql:column((: a note :) \"m\" )', 'int')", "x.value('sql:column(\"&#109;\")', 'int')", "x.value('1 + sql:column(\"a\") + sql:column(\"m\")', 'int')",
            "x.value('sql:column(: a note :)(\"m\")', 'int')", "x.value('sql:column (: a (: b :) c :) (\"m\")', 'int')", "x.value('sql:column(\"\"\"m\"\"\")', 'int')", "x.value('sql:column(\"&quot;m&quot;\")', 'int')",
            "x.value('sql:column(''\"m\"'')', 'int')", "x.value('declare namespace z=\"urn:schemas-microsoft-com:xml-sql\"; z:column(\"m\")', 'int')",
            "x.value('declare default function namespace \"urn:schemas-microsoft-com:xml-sql\"; column(\"m\")', 'int')",
            "x.query('sql:column(\"m\")').value('.', 'int')", "CAST(x.query('sql:column(\"m\")') AS nvarchar(50))",
        ];
        string[] chosen =
        [
            "x.value('sql:column(\"a\")', 'int')", "x.exist('/a[. = sql:column(\"m\")]')", "x.value('(/a[. = sql:column(\"m\")])[1]', 'int')",
            "(SELECT TOP (1) n.c.value('.', 'int') FROM obs_rack.x.nodes('/a[. = sql:column(\"m\")]') AS n (c))",
        ];

        Assert.Equal(named, await MaskedInJson(named, Shapes));
        Assert.Equal(["not masked: r: [{\"x\":5}]", "not masked: r: [{\"x\":true}]", "not masked: r: [{\"x\":1}]", "not masked: r: [{\"x\":1}]"], await MaskedInJson(chosen, Shapes));
    }

    /// <summary>
    /// The mask reaches a result through every kind of name the source may not say the meaning of: of another case, through a star, a view, a scalar function
    /// or a function's rows. So a name that isn't found may give one (<c>Typer.TakenAsMasked</c>).
    /// </summary>
    [Fact]
    public async Task What_is_not_read_may_be_masked()
    {
        string[] setup =
        [
            .. Rack,
            "CREATE FUNCTION dbo.obs_reads () RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.obs_rack); END",
            "CREATE FUNCTION dbo.obs_rows (@x int) RETURNS TABLE AS RETURN (SELECT m AS v FROM dbo.obs_rack)",
            "CREATE VIEW dbo.obs_view AS SELECT m AS v FROM dbo.obs_rack",
        ];
        string[] unread =
        [
            "COUNT(M) OVER ()", "ISNULL(5, M)", "LEN(CONCAT('a', M))", "(SELECT TOP (1) LEN(CONCAT('a', d.m)) FROM (SELECT o.*, r.* FROM (SELECT 1 AS one) AS o CROSS JOIN dbo.obs_rack AS r) AS d)",
            "LEN(CONCAT('a', dbo.obs_reads()))", "(SELECT TOP (1) LEN(CONCAT('a', f.v)) FROM dbo.obs_rows(1) AS f)", "(SELECT TOP (1) LEN(CONCAT('a', v.v)) FROM dbo.obs_view AS v)",
        ];

        Assert.Equal(unread, await MaskedInJson(unread, setup));
    }

    /// <summary>
    /// The ways a definition may read a masked column that a list of the names it writes could miss: a table a CTE's name hides elsewhere in the body, a function
    /// called as an XML method is, and a computed column whose expression calls a function that reads one (<c>DefinitionReads</c>). A body that reads only what
    /// holds no mask isn't masked.
    /// </summary>
    [Fact]
    public async Task What_a_definition_reads_in_any_way_masks_what_it_returns()
    {
        string[] setup =
        [
            .. Rack,
            "CREATE SCHEMA mis",
            "CREATE FUNCTION mis.value (@x int) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.obs_rack); END",
            "CREATE FUNCTION dbo.obs_after () RETURNS int AS BEGIN DECLARE @a int; WITH obs_rack AS (SELECT 1 AS v) SELECT @a = v FROM obs_rack; RETURN (SELECT MAX(m) FROM obs_rack); END",
            "CREATE FUNCTION dbo.obs_before () RETURNS int AS BEGIN DECLARE @a int; WITH q AS (SELECT MAX(m) AS v FROM obs_rack), obs_rack AS (SELECT 1 AS w) SELECT @a = q.v FROM q CROSS JOIN obs_rack; RETURN @a; END",
            "CREATE FUNCTION dbo.obs_method () RETURNS int AS BEGIN RETURN mis.value(1); END",
            "CREATE FUNCTION dbo.obs_reads (@i int) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.obs_rack WHERE id = @i); END",
            "CREATE TABLE dbo.obs_ledger (id int NOT NULL PRIMARY KEY, counted AS (dbo.obs_reads(id)), twice AS (id * 2)); INSERT dbo.obs_ledger (id) VALUES (1)",
            "CREATE FUNCTION dbo.obs_computed () RETURNS int AS BEGIN RETURN (SELECT MAX(counted) FROM dbo.obs_ledger); END",
            "CREATE FUNCTION dbo.obs_open () RETURNS int AS BEGIN RETURN (SELECT MAX(twice) FROM dbo.obs_ledger); END",
        ];
        string[] read = ["LEN(CONCAT('a', dbo.obs_after()))", "LEN(CONCAT('a', dbo.obs_before()))", "LEN(CONCAT('a', dbo.obs_method()))", "LEN(CONCAT('a', dbo.obs_computed()))"];

        Assert.Equal(read, await MaskedInJson(read, setup));
        Assert.Equal(["not masked: r: [{\"x\":2}]"], await MaskedInJson(["LEN(CONCAT('a', dbo.obs_open()))"], setup));
    }

    /// <summary>
    /// A call written as a method of a column calls the function where the column's type has no methods; where it has them and the function exists too, the
    /// server refuses the call as ambiguous (327).
    /// </summary>
    [Fact]
    public async Task A_column_whose_type_has_no_methods_does_not_hide_a_function()
    {
        string[] setup =
        [
            .. Rack,
            "CREATE SCHEMA mis",
            "CREATE FUNCTION mis.value (@x varchar(20), @y varchar(20)) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.obs_rack); END",
        ];
        static string Called(string column) => $"SELECT JSON_OBJECT('x': LEN(CONCAT('a', mis.value('(/a)[1]', 'int')))) AS r FROM (SELECT {column} AS mis) AS t";

        Assert.Equal("r: [xxxx]", await AsReader(setup, Called("1")));
        Assert.Equal("! 327", await AsReader(setup, Called("CAST(N'<a>3</a>' AS xml)")));
    }

    /// <summary>
    /// Where the database's collation tells case apart, a call before which a column's name is written in another case calls the function, in a body and in a
    /// query, and <c>nodes()</c>' column is no different. Where it doesn't, the server refuses the call as ambiguous (327).
    /// </summary>
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "[xxxx]", "[{\"x\":2}]")]
    [InlineData("Latin1_General_100_CI_AS", "! 327", "! 327")]
    public async Task A_column_named_in_another_case_does_not_hide_a_function(string collation, string otherCase, string asDeclared)
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        foreach (var batch in (string[])
            [
                Reader, "CREATE TABLE dbo.obs_rack (m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_rack VALUES (1);",
                "CREATE TABLE dbo.obs_sheet (mis xml NOT NULL); INSERT dbo.obs_sheet VALUES (N'<a>3</a>');", "CREATE SCHEMA MIS", "CREATE SCHEMA C",
                "CREATE FUNCTION MIS.value (@x varchar(20), @y varchar(20)) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.obs_rack); END",
                "CREATE FUNCTION C.value (@x varchar(20), @y varchar(20)) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.obs_rack); END",
            ])
        {
            await scratch.ExecuteAsync(batch, cancel);
        }

        Assert.Equal(otherCase, await Reads("MIS.value('(/a)[1]', 'int')", "dbo.obs_sheet"));
        Assert.Equal(otherCase, await Reads("C.value('.', 'int')", "dbo.obs_sheet AS s CROSS APPLY s.mis.nodes('/a') AS n(c)"));
        Assert.Equal(asDeclared, await Reads("mis.value('(/a)[1]', 'int')", "dbo.obs_sheet"));

        if (!collation.Contains("_CS_", StringComparison.Ordinal))
            return;
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.obs_body () RETURNS int AS BEGIN RETURN (SELECT MAX(MIS.value('(/a)[1]', 'int')) FROM dbo.obs_sheet); END", cancel);
        Assert.Equal("[xxxx]", await Reads("dbo.obs_body()", "dbo.obs_sheet"));

        async Task<string> Reads(string call, string from)
        {
            await using var connection = await scratch.OpenAsync(cancel);
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every query is this class's own.
            command.CommandText = As("obs_mask_reader", $"SELECT JSON_OBJECT('x': LEN(CONCAT('a', {call}))) AS r FROM {from}");
#pragma warning restore CA2100
            var observed = await Sets(command, cancel);
            return observed.StartsWith("r: ", StringComparison.Ordinal) ? observed["r: ".Length..] : observed;
        }
    }

    /// <summary>
    /// Where the database's collation tells case apart, <c>SYS</c> and <c>Information_Schema</c> are schemas of the project's own, whose views and functions may read a mask.
    /// Where it doesn't, neither can be made.
    /// </summary>
    [Theory]
    [InlineData("SYS", "objects")]
    [InlineData("Information_Schema", "TABLES")]
    public async Task A_schema_named_as_the_systems_in_another_case_is_a_projects_own(string schema, string view)
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var apart = await server.ScratchAsync("Latin1_General_100_CS_AS");
        foreach (var batch in (string[])
            [
                Reader, "CREATE TABLE dbo.obs_rack (m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_rack VALUES (1);",
                $"CREATE SCHEMA {schema}", $"CREATE VIEW {schema}.{view} AS SELECT m AS v FROM dbo.obs_rack",
                $"CREATE FUNCTION dbo.obs_body () RETURNS int AS BEGIN RETURN (SELECT MAX(v) FROM {schema}.{view}); END",
                $"CREATE FUNCTION {schema}.fn_my_permissions (@a int, @b int) RETURNS TABLE AS RETURN (SELECT m AS v FROM dbo.obs_rack)",
                $"CREATE FUNCTION {schema}.f () RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.obs_rack); END",
                $"CREATE FUNCTION dbo.obs_calls () RETURNS int AS BEGIN RETURN {schema}.f(); END",
            ])
        {
            await apart.ExecuteAsync(batch, cancel);
        }

        await using var connection = await apart.OpenAsync(cancel);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every query is this class's own.
        command.CommandText = As("obs_mask_reader", $"SELECT JSON_OBJECT('x': LEN(CONCAT('a', v))) AS r FROM {schema}.{view}; SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.obs_body()))) AS r; SELECT JSON_OBJECT('x': LEN(CONCAT('a', v))) AS r FROM {schema}.fn_my_permissions(1, 1); SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.obs_calls()))) AS r");
#pragma warning restore CA2100
        Assert.Equal("r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [xxxx]", await Sets(command, cancel));

        await using var one = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await Assert.ThrowsAsync<SqlException>(() => one.ExecuteAsync($"CREATE SCHEMA {schema}", cancel));
    }

    /// <summary>
    /// A database whose collation tells case apart may have a schema <c>SYS</c>, and one that ignores case reads it by that name: its view's mask reaches a query,
    /// a view and a scalar function's body, directly or through a synonym. The system's own view of that name isn't masked.
    /// </summary>
    [Fact]
    public async Task Another_databases_schemas_are_told_apart_by_its_own_collation() =>
        Assert.Equal("r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [{\"x\":1}]", await AcrossAsync(
            "Latin1_General_100_CI_AS",
            "Latin1_General_100_CS_AS",
            ["CREATE TABLE dbo.t (m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.t VALUES (1);", "CREATE SCHEMA SYS", "CREATE VIEW SYS.objects AS SELECT m AS object_id FROM dbo.t"],
            [
                "CREATE SYNONYM dbo.named FOR {0}.SYS.objects", "CREATE VIEW dbo.shown AS SELECT object_id FROM {0}.SYS.objects",
                "CREATE FUNCTION dbo.reads () RETURNS int AS BEGIN RETURN (SELECT MAX(object_id) FROM {0}.SYS.objects); END",
                "CREATE FUNCTION dbo.reads_named () RETURNS int AS BEGIN RETURN (SELECT MAX(object_id) FROM dbo.named); END",
            ],
            [
                "SELECT TOP (1) JSON_OBJECT('x': LEN(CONCAT('a', object_id))) AS r FROM {0}.SYS.objects",
                "SELECT TOP (1) JSON_OBJECT('x': LEN(CONCAT('a', object_id))) AS r FROM dbo.named",
                "SELECT TOP (1) JSON_OBJECT('x': LEN(CONCAT('a', object_id))) AS r FROM dbo.shown",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads()))) AS r",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads_named()))) AS r",
                "SELECT TOP (1) JSON_OBJECT('x': SIGN(LEN(CONCAT('a', object_id)))) AS r FROM {0}.sys.objects",
            ]));

    /// <summary>
    /// A column of another database's table is named by that database's collation, directly, through a synonym and in a view here. Where it tells case apart,
    /// <c>MIS.value()</c> beside the <c>xml</c> column <c>mis</c> calls the function here, whose mask it gives, and <c>N</c> beside <c>n</c> is the outer query's column.
    /// </summary>
    [Fact]
    public async Task Another_databases_columns_are_told_apart_by_its_own_collation() =>
        Assert.Equal("r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [{\"x\":2}] | r: [{\"x\":2}]", await AcrossAsync(
            "Latin1_General_100_CI_AS",
            "Latin1_General_100_CS_AS",
            ["CREATE TABLE dbo.sheet (mis xml NOT NULL, doc xml NOT NULL, n int NOT NULL); INSERT dbo.sheet VALUES (N'<a>1</a>', N'<a>1</a>', 1);"],
            [
                "CREATE TABLE dbo.t (N int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.t VALUES (1);", "CREATE SCHEMA MIS",
                "CREATE FUNCTION MIS.value (@p varchar(100), @t varchar(100)) RETURNS int AS BEGIN RETURN (SELECT MAX(N) FROM dbo.t); END",
                "CREATE SYNONYM dbo.named FOR {0}.dbo.sheet", "CREATE VIEW dbo.shown AS SELECT MIS.value('(/a)[1]', 'int') AS v FROM {0}.dbo.sheet",
            ],
            [
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', MIS.value('(/a)[1]', 'int')))) AS r FROM {0}.dbo.sheet",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', MIS.value('(/a)[1]', 'int')))) AS r FROM dbo.named",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', v))) AS r FROM dbo.shown",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', (SELECT TOP (1) N FROM {0}.dbo.sheet)))) AS r FROM dbo.t",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', (SELECT TOP (1) N FROM dbo.named)))) AS r FROM dbo.t",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', doc.value('(/a)[1]', 'int')))) AS r FROM {0}.dbo.sheet",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', (SELECT TOP (1) n FROM {0}.dbo.sheet)))) AS r FROM dbo.t",
            ]));

    /// <summary>A table of another database that ignores case is found by its name in another case from one that doesn't, and its mask with it.</summary>
    [Fact]
    public async Task Another_databases_tables_are_found_by_its_own_collation() =>
        Assert.Equal("r: [xxxx] | r: [xxxx] | r: [xxxx] | r: [xxxx]", await AcrossAsync(
            "Latin1_General_100_CS_AS",
            "Latin1_General_100_CI_AS",
            ["CREATE TABLE dbo.rack (m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.rack VALUES (1);"],
            [
                "CREATE SYNONYM dbo.named FOR {0}.dbo.RACK", "CREATE VIEW dbo.shown AS SELECT m FROM {0}.dbo.RACK",
                "CREATE FUNCTION dbo.reads () RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM {0}.dbo.RACK); END",
                "CREATE FUNCTION dbo.reads_named () RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.named); END",
            ],
            [
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', m))) AS r FROM {0}.dbo.RACK",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', m))) AS r FROM dbo.shown",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads()))) AS r",
                "SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads_named()))) AS r",
            ]));

    /// <summary>
    /// Where the database's collation tells case apart, a call in three parts beside a source whose alias is another database's name in another case calls that database's function. A database's
    /// name is compared by the server's collation, so the alias in the other case is refused as ambiguous (327). <c>nodes()</c> in <c>FROM</c> is the column's method whenever it has a column list, and the
    /// server refuses one whose name isn't a column's; without a list it is a function's.
    /// </summary>
    [Theory]
    [InlineData("{0}.mis.value('(/a)[1]', 'int')", "dbo.sheet AS {1}", "r: [xxxx]")]
    [InlineData("{0}.mis.value('(/a)[1]', 'int')", "(SELECT mis FROM dbo.sheet) AS {1}", "r: [xxxx]")]
    [InlineData("{1}.mis.value('(/a)[1]', 'int')", "dbo.sheet AS {1}", "! 327")]
    [InlineData("DBO.sheet.mis.value('(/a)[1]', 'int')", "dbo.sheet", "! 344")]
    [InlineData("n.c", "dbo.sheet CROSS APPLY MIS.nodes('/a') AS n(c)", "! 207")]
    [InlineData("n.c", "dbo.sheet AS {1} CROSS APPLY {0}.mis.nodes('/a') AS n(c)", "! 107")]
    [InlineData("n.c", "dbo.sheet CROSS APPLY code.nodes('/a') AS n(c)", "! 9506")]
    [InlineData("n.m", "dbo.sheet CROSS APPLY MIS.nodes('/a') AS n", "r: [xxxx]")]
    [InlineData("n.m", "dbo.sheet CROSS APPLY code.nodes('/a') AS n", "r: [xxxx]")]
    [InlineData("n.m", "dbo.sheet AS {1} CROSS APPLY {0}.mis.nodes('/a') AS n", "r: [xxxx]")]
    [InlineData("m", "dbo.sheet CROSS APPLY MIS.nodes('/a')", "r: [xxxx]")]
    [InlineData("n.c.value('.', 'int')", "dbo.sheet CROSS APPLY mis.nodes('/a') AS n(c)", "r: [{\"x\":2}]")]
    public async Task A_source_named_in_another_case_does_not_hide_another_databases_function(string call, string from, string expected) =>
        Assert.Equal(expected, await AcrossAsync(
            "Latin1_General_100_CS_AS",
            "Latin1_General_100_CS_AS",
            [
                "CREATE TABLE dbo.rack (m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.rack VALUES (1);", "CREATE SCHEMA mis",
                "CREATE FUNCTION mis.value (@p varchar(100), @t varchar(100)) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.rack); END",
                "CREATE FUNCTION mis.nodes (@p varchar(100)) RETURNS TABLE AS RETURN (SELECT m FROM dbo.rack)",
            ],
            [
                "CREATE TABLE dbo.sheet (mis xml NOT NULL, code int NOT NULL); INSERT dbo.sheet VALUES (N'<a>1</a>', 1);",
                "CREATE TABLE dbo.rack (m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.rack VALUES (1);", "CREATE SCHEMA MIS", "CREATE SCHEMA code",
                "CREATE FUNCTION MIS.nodes (@p varchar(100)) RETURNS TABLE AS RETURN (SELECT m FROM dbo.rack)",
                "CREATE FUNCTION code.nodes (@p varchar(100)) RETURNS TABLE AS RETURN (SELECT m FROM dbo.rack)",
            ],
            [$"SELECT JSON_OBJECT('x': LEN(CONCAT('a', {call}))) AS r FROM {from}"]));

    /// <summary>
    /// A call beside a column calls the function in the schema of the column's name, unless the column's type has a method of that exact name, and for a system CLR type of as many
    /// arguments: the server then refuses it as ambiguous (327). For each method haruspex lists (<see cref="TypeMethods"/>), and near misses of it. The database ignores case.
    /// </summary>
    [Fact]
    public async Task A_method_hides_a_function_only_by_its_exact_name_and_arguments()
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.sheet (xml xml NOT NULL, geography geography NOT NULL, geometry geometry NOT NULL, hierarchyid hierarchyid NOT NULL);", cancel);
        await scratch.ExecuteAsync("INSERT dbo.sheet VALUES (N'<a>1</a>', geography::Point(1, 2, 4326), geometry::Point(1, 2, 0), '/1/');", cancel);
        var asked = new List<(string Type, string Call, int Arguments, bool Hidden)>();
        foreach (var (type, method, arguments) in TypeMethods.Listed)
        {
            asked.Add((type, method, arguments, true));
            asked.Add((type, method, arguments + 1, false));
            asked.Add((type, method.ToUpperInvariant(), arguments, false));
        }

        foreach (var method in (string[])["value", "query", "exist"])
        {
            asked.AddRange(Enumerable.Range(0, 4).Select(n => (TypeMethods.Xml, method, n, true)));
            asked.Add((TypeMethods.Xml, method.ToUpperInvariant(), 1, false));
        }

        asked.AddRange([(TypeMethods.Xml, "modify", 1, false), (TypeMethods.Xml, "nodes", 1, false), (TypeMethods.Xml, "ToString", 0, false), ("geography", "Lat", 0, false), ("hierarchyid", "STAsText", 0, false)]);
        await using var connection = await scratch.OpenAsync(cancel);
        foreach (var type in asked.Select(a => a.Type).Distinct())
            await scratch.ExecuteAsync($"CREATE SCHEMA [{type}]", cancel);

        var wrong = new List<string>();
        foreach (var (type, call, arguments, hidden) in asked)
        {
            var parameters = string.Join(", ", Enumerable.Range(0, arguments).Select(n => $"@p{n} varchar(100)"));
            await scratch.ExecuteAsync($"CREATE OR ALTER FUNCTION [{type}].[{call}] ({parameters}) RETURNS int AS BEGIN RETURN 42; END", cancel);
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every query is this class's own.
            command.CommandText = $"SELECT [{type}].{call}({string.Join(", ", Enumerable.Repeat("'1'", arguments))}) AS r FROM dbo.sheet";
#pragma warning restore CA2100
            var read = await Sets(command, cancel);
            if (read != (hidden ? "! 327" : "r: 42") || TypeMethods.Has(type, call, arguments) != hidden)
                wrong.Add($"{type}.{call} of {arguments}: {read}");
            await scratch.ExecuteAsync($"DROP FUNCTION [{type}].[{call}]", cancel);
        }

        Assert.Empty(wrong);
    }

    /// <summary>
    /// <c>nodes()</c> in FROM, with a list of its columns, is the column's method only in lower case. In another case the call is of the function in the schema of the column's name, which
    /// can't have such a list (317), so no query that runs reads the function there.
    /// </summary>
    [Theory]
    [InlineData("doc.nodes('/a')", "r: 1")]
    [InlineData("s.doc.nodes('/a')", "r: 1")]
    [InlineData("doc.Nodes('/a')", "! 317")]
    [InlineData("doc.NODES('/a')", "! 317")]
    [InlineData("doc.Fills('/a')", "! 317")]
    public async Task Nodes_in_from_is_a_method_only_in_lower_case(string call, string expected)
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.sheet (doc xml NOT NULL);", cancel);
        await scratch.ExecuteAsync("INSERT dbo.sheet VALUES (N'<a>1</a>');", cancel);
        await scratch.ExecuteAsync("CREATE SCHEMA doc", cancel);
        await scratch.ExecuteAsync("CREATE FUNCTION doc.Nodes (@a varchar(20)) RETURNS TABLE AS RETURN (SELECT 1 AS v)", cancel);
        await scratch.ExecuteAsync("CREATE FUNCTION doc.Fills (@a varchar(20)) RETURNS @t TABLE (v int) AS BEGIN INSERT @t VALUES (1); RETURN; END", cancel);
        await using var connection = await scratch.OpenAsync(cancel);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every query is this class's own.
        command.CommandText = $"SELECT COUNT(*) AS r FROM dbo.sheet AS s CROSS APPLY {call} AS n(c)";
#pragma warning restore CA2100
        Assert.Equal(expected, await Sets(command, cancel));
    }

    /// <summary>
    /// A call in three parts calls the function of the database that has the source's name where the column's type has no methods, whatever the source. Where the type
    /// has them the server refuses the call as ambiguous (327).
    /// </summary>
    [Theory]
    [InlineData("SELECT {2} AS r FROM (SELECT {3} AS mis) AS {0}")]
    [InlineData("SELECT {2} AS r FROM (SELECT {3} AS mis UNION ALL SELECT {3}) AS {0}")]
    [InlineData("SELECT {2} AS r FROM dbo.sheet CROSS APPLY (SELECT {3} AS mis) AS {0}")]
    [InlineData("SELECT {2} AS r FROM (VALUES ({3})) AS {0}(mis)")]
    [InlineData("SELECT {2} AS r FROM dbo.shows_{4} AS {0}")]
    [InlineData("SELECT {2} AS r FROM dbo.gives_{4}() AS {0}")]
    [InlineData("SELECT {2} AS r FROM dbo.fills_{4}() AS {0}")]
    [InlineData("CREATE TABLE #t (mis {4} NOT NULL); INSERT #t VALUES ({3}); SELECT {2} AS r FROM #t AS {0}")]
    [InlineData("DECLARE @t TABLE (mis {4} NOT NULL); INSERT @t VALUES ({3}); SELECT {2} AS r FROM @t AS {0}")]
    [InlineData("SELECT {2} AS r FROM OPENJSON(N'{\"mis\":1}') WITH (mis {4} '$.mis') AS {0}", "int")]
    [InlineData("WITH {0} AS (SELECT {3} AS mis) SELECT {2} AS r FROM {0}")]
    public async Task A_column_whose_type_has_no_methods_does_not_hide_a_function_of_another_database(string query, string types = "int xml geography")
    {
        foreach (var type in types.Split(' '))
        {
            var value = type switch { "xml" => "CAST(N'<a>1</a>' AS xml)", "geography" => "CAST('POINT(1 2)' AS geography)", _ => "1" };
            var read = await AcrossAsync(
                "Latin1_General_100_CI_AS",
                "Latin1_General_100_CI_AS",
                [
                    "CREATE TABLE dbo.rack (m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.rack VALUES (1);", "CREATE SCHEMA mis",
                    "CREATE FUNCTION mis.value (@p varchar(100), @t varchar(100)) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.rack); END",
                    "CREATE FUNCTION mis.STAsText () RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.rack); END",
                ],
                [
                    $"CREATE TABLE dbo.sheet (mis {type} NOT NULL); INSERT dbo.sheet VALUES ({value});", $"CREATE VIEW dbo.shows_{type} AS SELECT mis FROM dbo.sheet",
                    $"CREATE FUNCTION dbo.gives_{type} () RETURNS TABLE AS RETURN (SELECT mis FROM dbo.sheet)",
                    $"CREATE FUNCTION dbo.fills_{type} () RETURNS @r TABLE (mis {type} NOT NULL) AS BEGIN INSERT @r VALUES ({value}); RETURN; END",
                ],
                [
                    query.Replace("{2}", $"JSON_OBJECT('x': LEN(CONCAT('a', {{0}}.mis.{(type == "geography" ? "STAsText()" : "value('(/a)[1]', 'int')")})))", StringComparison.Ordinal)
                        .Replace("{3}", value, StringComparison.Ordinal).Replace("{4}", type, StringComparison.Ordinal),
                ]);

            Assert.Equal((type, type == "int" ? "r: [xxxx]" : "! 327"), (type, string.Join(" | ", read.Split(" | ").Select(r => r.Replace("[xxxx];[xxxx]", "[xxxx]", StringComparison.Ordinal)))));
        }
    }

    /// <summary>
    /// What a caller without <c>UNMASK</c>, in both databases, reads from one that refers to another; <c>{0}</c> is the other's name, and <c>{1}</c> the same letters in another case.
    /// </summary>
    private async Task<string> AcrossAsync(string collation, string otherCollation, string[] there, string[] setup, string[] queries)
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var here = await server.ScratchAsync(collation);
        await using var held = await server.ScratchAsync(otherCollation);
        await using var connected = await held.OpenAsync(cancel);
        var name = $"[{connected.Database}]";
        var login = $"obs_mask_{Guid.NewGuid():N}";
        var password = $"Aa1-{Guid.NewGuid():N}";
        string Named(string sql) => sql.Replace("{0}", name, StringComparison.Ordinal).Replace("{1}", string.Concat(name.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c))), StringComparison.Ordinal);
        try
        {
            await held.ExecuteAsync($"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;", cancel);
            foreach (var (database, batches) in new[] { (held, there), (here, setup) })
            {
                foreach (var batch in batches.Append($"CREATE USER {login} FOR LOGIN {login}; GRANT SELECT, EXECUTE TO {login};"))
                    await database.ExecuteAsync(Named(batch), cancel);
            }

            await using var connection = await here.OpenAsync(cancel);
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every query is this class's own.
            command.CommandText = $"EXECUTE AS LOGIN = N'{login}'; {string.Join("; ", queries.Select(Named))}; REVERT;";
#pragma warning restore CA2100
            try
            {
                return await Sets(command, cancel);
            }
            finally
            {
                // Most of these queries fail, and an error skips the batch's own REVERT.
                await ScratchDatabase.RevertAsync(connection);
            }
        }
        finally
        {
            await here.ExecuteAsync($"IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN {login};", CancellationToken.None);
        }
    }

    /// <summary>
    /// A body gives the mask of what it reads in another database through a view, a function, a function's rows, a synonym there, or a synonym here for a view there.
    /// A call through a synonym here for a scalar function there is the exception: it isn't masked.
    /// </summary>
    [Fact]
    public async Task What_a_body_reads_in_another_database_masks_what_it_returns()
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var here = await server.ScratchAsync();
        await using var held = await server.ScratchAsync();
        await using var connected = await held.OpenAsync(cancel);
        var there = $"[{connected.Database}]";
        var login = $"obs_mask_{Guid.NewGuid():N}";
        var password = $"Aa1-{Guid.NewGuid():N}";
        (string Name, string Query)[] bodies =
        [
            ("obs_view", $"SELECT MAX(v) FROM {there}.dbo.v"), ("obs_scalar", $"SELECT {there}.dbo.f(1)"), ("obs_rows", $"SELECT MAX(v) FROM {there}.dbo.r(1)"),
            ("obs_synonym", $"SELECT MAX(m) FROM {there}.dbo.s"), ("obs_through", "SELECT MAX(v) FROM dbo.yv"), ("obs_called", "SELECT dbo.yf(1)"),
        ];
        try
        {
            foreach (var batch in (string[])
                [
                    "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.t VALUES (1, 1);",
                    "CREATE VIEW dbo.v AS SELECT m AS v FROM dbo.t", "CREATE FUNCTION dbo.f (@x int) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.t); END",
                    "CREATE FUNCTION dbo.r (@x int) RETURNS TABLE AS RETURN (SELECT m AS v FROM dbo.t)", "CREATE SYNONYM dbo.s FOR dbo.t",
                    $"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF; CREATE USER {login} FOR LOGIN {login}; GRANT SELECT, EXECUTE TO {login};",
                ])
            {
                await held.ExecuteAsync(batch, cancel);
            }

            foreach (var batch in (string[])
                [
                    $"CREATE SYNONYM dbo.yv FOR {there}.dbo.v; CREATE SYNONYM dbo.yf FOR {there}.dbo.f;",
                    .. bodies.Select(b => $"CREATE FUNCTION dbo.{b.Name} () RETURNS int AS BEGIN RETURN ({b.Query}); END"),
                    $"CREATE USER {login} FOR LOGIN {login}; GRANT SELECT, EXECUTE TO {login};",
                ])
            {
                await here.ExecuteAsync(batch, cancel);
            }

            await using var connection = await here.OpenAsync(cancel);
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every query is this class's own.
            command.CommandText = $"EXECUTE AS LOGIN = N'{login}'; {string.Join("; ", bodies.Select(b => $"SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.{b.Name}()))) AS {b.Name}"))}; REVERT;";
#pragma warning restore CA2100
            try
            {
                Assert.Equal("obs_view: [xxxx] | obs_scalar: [xxxx] | obs_rows: [xxxx] | obs_synonym: [xxxx] | obs_through: [xxxx] | obs_called: [{\"x\":2}]", await Sets(command, cancel));
            }
            finally
            {
                await ScratchDatabase.RevertAsync(connection);
            }
        }
        finally
        {
            await here.ExecuteAsync($"IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN {login};", CancellationToken.None);
        }
    }

    [Fact]
    public async Task Collate_keeps_the_mask()
    {
        string[] collated = ["s COLLATE Latin1_General_BIN2", "(s) COLLATE Latin1_General_BIN2", "s COLLATE Latin1_General_BIN2 + 'q'", "CAST(s AS nvarchar(20)) COLLATE Latin1_General_BIN2"];

        Assert.Equal(collated, await MaskedInJson(collated));
    }

    [Fact]
    public async Task What_only_chooses_or_orders_does_not_mask_the_result()
    {
        var observed = await AsReader(Rack,
            """
            SELECT JSON_OBJECT('a': COUNT(*) OVER (PARTITION BY m), 'b': RANK() OVER (ORDER BY m), 'c': NULLIF(a, m), 'd': CHOOSE(m, a, 8), 'e': CASE WHEN COUNT(m) OVER () > 0 THEN 1 ELSE 0 END,
                               'f': (SELECT GROUPING(m) FROM dbo.obs_rack GROUP BY m), 'g': dbo.obs_same((SELECT MAX(id) FROM dbo.obs_rack WHERE m = 1))) AS r
            FROM dbo.obs_rack
            """);

        Assert.Equal("r: [{\"a\":1,\"b\":1,\"c\":5,\"d\":5,\"e\":1,\"f\":0,\"g\":1}]", observed);
    }

    [Theory]
    [InlineData("bigint", "m")]
    [InlineData("tinyint", "m")]
    [InlineData("decimal(9,2)", "m + 1")]
    [InlineData("varchar(3)", "m")]
    [InlineData("char(20)", "s")]
    [InlineData("nvarchar(max)", "s COLLATE Latin1_General_BIN2")]
    [InlineData("varchar(20)", "(SELECT MAX(z.m) FROM dbo.obs_rack AS z)")]
    [InlineData("sql_variant", "s")]
    public async Task An_inline_functions_parameter_holds_its_arguments_mask_whatever_it_is_converted_to(string type, string argument)
    {
        var observed = await AsReader(
            [.. Rack,
             $"CREATE FUNCTION dbo.obs_inline (@x {type}, @y int = 3) RETURNS TABLE AS RETURN (SELECT JSON_OBJECT('q': @x) AS j, @y AS y)",
             $"CREATE FUNCTION dbo.obs_nested (@x {type}) RETURNS TABLE AS RETURN (SELECT f.j, f.y FROM dbo.obs_inline(@x, DEFAULT) AS f)"],
            $"SELECT f.j, f.y, n.j AS nested, n.y AS given FROM dbo.obs_rack CROSS APPLY dbo.obs_inline({argument}, DEFAULT) AS f CROSS APPLY dbo.obs_nested({argument}) AS n");

        // What the function computes from the argument is masked, through another function too. A default beside it isn't.
        Assert.Equal("j,y,nested,given: [xxxx],3,[xxxx],3", observed);
    }

    [Theory]
    [InlineData("m, a")]
    [InlineData("a, m")]
    public async Task Unpivot_masks_its_value_and_its_name_when_one_listed_column_is_masked(string listed)
    {
        var observed = await AsReader(Rack, $"SELECT id, v, c, JSON_OBJECT('x': c) AS j FROM dbo.obs_rack UNPIVOT (v FOR c IN ({listed})) AS u");

        Assert.Equal("id,v,c,j: 1,0,[xxxx],[xxxx];1,0,[xxxx],[xxxx]", observed);
        Assert.Equal("m,v,c: 0,1,[id];0,5,[a]", await AsReader(Rack, "SELECT m, v, c FROM dbo.obs_rack UNPIVOT (v FOR c IN (id, a)) AS u ORDER BY v"));
    }

    [Fact]
    public async Task A_char_parameter_given_a_mask_is_not_padded()
    {
        var observed = await AsReader(
            [.. Rack, "CREATE FUNCTION dbo.obs_inline (@x char(20)) RETURNS TABLE AS RETURN (SELECT @x AS x)"], "SELECT f.x FROM dbo.obs_rack CROSS APPLY dbo.obs_inline(s) AS f");

        Assert.Equal("x: [xxxx]", observed);
    }

    [Fact]
    public async Task Pivot_is_masked_by_what_it_aggregates_and_not_by_what_it_spreads()
    {
        const string Object = "SELECT JSON_OBJECT('x': [1]) AS r FROM ";

        Assert.Equal("r: [xxxx]", await AsReader(Rack, Object + "(SELECT id, m FROM dbo.obs_rack) AS s PIVOT (COUNT(m) FOR id IN ([1])) AS p"));
        Assert.Equal("r: [{\"x\":5}]", await AsReader(Rack, Object + "(SELECT m, a FROM dbo.obs_rack) AS s PIVOT (MAX(a) FOR m IN ([1])) AS p"));
    }

    [Theory]
    [InlineData(140, "[xxxx],[xxxx]")]
    [InlineData(150, "[{\"x\":7}],[xxxx]")]
    [InlineData(170, "[{\"x\":7}],[xxxx]")]
    public async Task A_users_function_is_masked_by_its_argument_as_the_level_inlines_it(int level, string expected)
    {
        // Inlined, a call is what its body computes, which the argument masks only where the result comes from it. Called, it is masked whatever the body does.
        var cancel = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync($"DECLARE @sql nvarchar(200) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET COMPATIBILITY_LEVEL = {level}'; EXEC (@sql);", cancel);
        foreach (var batch in (string[])[Reader, .. Rack])
            await scratch.ExecuteAsync(batch, cancel);

        await using var connection = await scratch.OpenAsync(cancel);
        await using var command = connection.CreateCommand();
        command.CommandText = "EXECUTE AS USER = N'obs_mask_reader'; SELECT JSON_OBJECT('x': dbo.obs_seven(m)) AS a, JSON_OBJECT('x': dbo.obs_same(m)) AS b FROM dbo.obs_rack; REVERT;";

        Assert.Equal($"a,b: {expected}", await Sets(command, cancel));
    }

    [Fact]
    public async Task A_condition_on_a_masked_column_leaves_the_value_it_chooses_unmasked()
    {
        var observed = await AsReader(
            ["CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, 4), (2, 2);"],
            "SELECT id, CASE WHEN n = 4 THEN 'a' ELSE 'b' END AS chosen, IIF(n = 2, 'y', 'n') AS picked FROM dbo.obs_mask WHERE n > 1 ORDER BY id");

        Assert.Equal("id,chosen,picked: 1,[a],[n];2,[b],[y]", observed);
    }

    [Fact]
    public async Task A_set_operation_s_column_is_masked_when_one_query_s_is()
    {
        var observed = await AsReader(
            ["CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, 4);"],
            "SELECT n AS v FROM dbo.obs_mask UNION ALL SELECT 42");

        Assert.Equal("v: 0;0", observed);
    }

    [Fact]
    public async Task Json_computed_from_a_masked_column_is_its_mask_and_not_json()
    {
        var observed = await AsReader(
            ["CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, 4);"],
            """
            SELECT JSON_OBJECT('n': n) AS made, (SELECT n FROM dbo.obs_mask FOR JSON PATH) AS nested FROM dbo.obs_mask;
            SELECT id, n FROM dbo.obs_mask FOR JSON PATH;
            SELECT id, (SELECT i.n FROM dbo.obs_mask AS i WHERE i.id = o.id FOR JSON PATH) AS kids FROM dbo.obs_mask AS o FOR JSON PATH
            """);

        // A column's own value is masked inside the JSON; JSON computed from one is written as its mask, without quotes.
        Assert.Equal(
            "made,nested: [xxxx],[xxxx] | JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [[{\"id\":1,\"n\":0}]] | JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [[{\"id\":1,\"kids\":xxxx}]]",
            observed);
    }

    [Fact]
    public async Task A_rowset_function_given_a_masked_argument_returns_every_column_as_its_mask()
    {
        var observed = await AsReader(
            [
                "CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL, s varchar(10) MASKED WITH (FUNCTION = 'default()') NOT NULL, j nvarchar(100) MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, 2, 'a,b', N'{\"k\":1}');",
                "CREATE FUNCTION dbo.obs_mask_rows (@x int) RETURNS @r TABLE (v char(6), c int CHECK (c BETWEEN 5 AND 9), b binary(4)) AS BEGIN INSERT @r VALUES ('ABCDEF', 7, 0x01020304); RETURN; END;",
                "CREATE FUNCTION dbo.obs_mask_reads () RETURNS @r TABLE (c int) AS BEGIN INSERT @r SELECT n + 5 FROM dbo.obs_mask; RETURN; END;",
                "CREATE FUNCTION dbo.obs_mask_inline (@x int) RETURNS TABLE AS RETURN SELECT @x AS x, 7 AS seven;",
            ],
            """
            SELECT p.ordinal FROM dbo.obs_mask AS t CROSS APPLY STRING_SPLIT(t.s, ',', 1) AS p ORDER BY p.ordinal;
            SELECT r.v, r.c, r.b FROM dbo.obs_mask AS t CROSS APPLY dbo.obs_mask_rows(t.n) AS r;
            SELECT j.[type] FROM dbo.obs_mask AS t CROSS APPLY OPENJSON(t.j) AS j;
            SELECT g.value FROM dbo.obs_mask AS t CROSS APPLY GENERATE_SERIES(1, t.n) AS g;
            SELECT f.x, f.seven FROM dbo.obs_mask AS t CROSS APPLY dbo.obs_mask_inline(t.n) AS f;
            SELECT c FROM dbo.obs_mask_reads()
            """);

        // Every column of a built-in or multi-statement function's rows is its mask, its literals and STRING_SPLIT's ordinal included,
        // as many rows as the stored value gives. An inline function is inlined: its literal stays. A body that inserts a value
        // computed from a masked column stores that value's mask, as a table variable does.
        Assert.Equal(
            "ordinal: 0;0 | v,c,b: [xxxx],0,0x30 | type: 0 | value: 0;0 | x,seven: 0,7 | c: 0",
            observed);
    }

    [Fact]
    public async Task Json_query_of_a_masked_column_in_a_for_json_is_its_mask_unquoted()
    {
        var observed = await AsReader(
            ["CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, j nvarchar(100) MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, N'{\"a\":{\"b\":1}}');"],
            "SELECT id, json_query(j) AS doc, json_query(j, '$.a') AS a FROM dbo.obs_mask FOR JSON PATH");

        Assert.Equal("JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [[{\"id\":1,\"doc\":xxxx,\"a\":xxxx}]]", observed);
    }

    [Fact]
    public async Task A_scalar_function_that_reads_a_masked_column_returns_its_mask()
    {
        var observed = await AsReader(
            [
                "CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, 4);",
                "CREATE FUNCTION dbo.obs_mask_inline (@id int) RETURNS int AS BEGIN RETURN (SELECT n FROM dbo.obs_mask WHERE id = @id); END;",
                "CREATE FUNCTION dbo.obs_mask_kept (@id int) RETURNS int WITH INLINE = OFF AS BEGIN DECLARE @v int = (SELECT n FROM dbo.obs_mask WHERE id = @id); RETURN 5; END;",
                "CREATE FUNCTION dbo.obs_mask_filtered (@id int) RETURNS int WITH INLINE = OFF AS BEGIN RETURN (SELECT id FROM dbo.obs_mask WHERE n = 4 AND id = @id); END;",
            ],
            "SELECT dbo.obs_mask_inline(1) * 0 + 5 AS inline_, dbo.obs_mask_kept(1) AS kept, dbo.obs_mask_filtered(1) AS filtered");

        // Even a constant returned after the body reads the column into a variable is masked; a function that only filters on one
        // returns its value, which inference doesn't tell apart (MaskedReaders), so it claims less there.
        Assert.Equal("inline_,kept,filtered: 0,0,1", observed);
    }

    [Fact]
    public async Task A_value_kept_in_a_variable_or_temporary_table_is_computed_on_as_any_value()
    {
        var observed = await AsReader(
            [
                "CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, 4);",
                "CREATE PROCEDURE dbo.obs_mask_kept AS DECLARE @v int = (SELECT n FROM dbo.obs_mask WHERE id = 1); SELECT @v AS v, @v * 0 + 5 AS five; CREATE TABLE #t (n int); INSERT #t SELECT n FROM dbo.obs_mask; SELECT n, n * 0 + 5 AS five FROM #t;",
            ],
            "EXEC dbo.obs_mask_kept");

        // The mask is what is kept, and what is computed from it later is not masked: inference keeps it masked, which claims less.
        Assert.Equal("v,five: 0,5 | n,five: 0,5", observed);
    }

    [Fact]
    public async Task A_masked_column_of_a_temporary_table_is_not_masked_to_the_session_that_made_it()
    {
        var observed = await AsReader([], "CREATE TABLE #obs_mask (n int MASKED WITH (FUNCTION = 'default()') NULL); INSERT #obs_mask VALUES (42); SELECT n FROM #obs_mask");

        Assert.Equal("n: 42", observed);
    }

    [Fact]
    public async Task A_view_a_procedure_and_their_callers_pass_the_mask_on()
    {
        var observed = await AsReader(
            [
                "CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL); INSERT dbo.obs_mask VALUES (1, 4);",
                "CREATE VIEW dbo.obs_mask_view AS SELECT id, n FROM dbo.obs_mask;",
                "CREATE PROCEDURE dbo.obs_mask_read AS SELECT d.n FROM (SELECT n FROM dbo.obs_mask_view) AS d;",
            ],
            "SELECT n FROM dbo.obs_mask_view; EXEC dbo.obs_mask_read");

        Assert.Equal("n: 0 | n: 0", observed);
    }

    [Fact]
    public async Task A_user_who_holds_unmask_reads_every_value_and_a_procedure_run_as_another_reads_with_its_permissions()
    {
        string[] setup =
        [
            "CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int MASKED WITH (FUNCTION = 'default()') NOT NULL CHECK (n BETWEEN 1 AND 5)); INSERT dbo.obs_mask VALUES (1, 4);",
            "CREATE USER obs_mask_unmasked WITHOUT LOGIN; GRANT SELECT TO obs_mask_unmasked; GRANT EXECUTE TO obs_mask_unmasked; GRANT UNMASK TO obs_mask_unmasked;",
            "CREATE PROCEDURE dbo.obs_mask_as_reader WITH EXECUTE AS 'obs_mask_reader' AS SELECT n FROM dbo.obs_mask;",
            "CREATE PROCEDURE dbo.obs_mask_as_owner WITH EXECUTE AS OWNER AS SELECT n FROM dbo.obs_mask;",
        ];

        Assert.Equal("n: 4 | n: 0", await AsReader(setup, "SELECT n FROM dbo.obs_mask; EXEC dbo.obs_mask_as_reader", "obs_mask_unmasked"));
        Assert.Equal("n: 4", await AsReader(setup, "EXEC dbo.obs_mask_as_owner"));
    }

    [Fact]
    public async Task A_mask_added_or_dropped_later_changes_the_column_s_mask_alone()
    {
        var observed = await AsReaderCommitted(
            [
                "CREATE TABLE dbo.obs_mask (id int NOT NULL PRIMARY KEY, n int NOT NULL, m varchar(5) MASKED WITH (FUNCTION = 'email()') NULL); INSERT dbo.obs_mask VALUES (1, 4, 'a@b.c');",
                "ALTER TABLE dbo.obs_mask ALTER COLUMN n ADD MASKED WITH (FUNCTION = 'default()'); ALTER TABLE dbo.obs_mask ALTER COLUMN m DROP MASKED;",
            ],
            """
            SELECT n, m FROM dbo.obs_mask;
            SELECT c.name, TYPE_NAME(c.user_type_id) AS type, c.max_length, c.is_nullable, c.is_masked FROM sys.columns AS c WHERE c.object_id = OBJECT_ID('dbo.obs_mask') ORDER BY c.column_id
            """);

        Assert.Equal("n,m: 0,[a@b.c] | name,type,max_length,is_nullable,is_masked: [id],[int],4,false,false;[n],[int],4,false,true;[m],[varchar],5,true,false", observed);
    }
}

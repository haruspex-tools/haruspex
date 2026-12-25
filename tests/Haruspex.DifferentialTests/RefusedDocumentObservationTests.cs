using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses a module for because of the columns a <c>FOR XML</c> writes its document from, and for <c>FOR XML</c> or <c>FOR JSON</c> where
/// rows are taken, are what haruspex warns of (docs/decisions/0234). Each list has what is refused beside the nearest that is taken.
/// <c>BindingObservationTests.RefusedDocuments</c> has the documents of <c>FOR JSON</c>, and <c>AUTO</c> over no table.
/// </summary>
public class RefusedDocumentObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, n nvarchar(20) NULL, x xml NULL, b varbinary(20) NULL, i image NULL, rv rowversion, s sql_variant NULL);
        CREATE TABLE dbo.h (id int NULL, v int NULL);
        """;

    private static readonly int[] Levels = [100, 160, 170];

    /// <summary>Two documents that are refused and one that is taken, for each place one stands in.</summary>
    private static readonly string[] Placed = ["SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW", "SELECT g.n, g.id AS [@id] FROM dbo.g AS g FOR XML PATH", "SELECT g.id, g.n FROM dbo.g AS g FOR XML RAW"];

    /// <summary>The clauses <see cref="ForRows"/> is asked with.</summary>
    private static readonly string[] Clauses = ["FOR JSON PATH", "FOR JSON AUTO", "FOR XML PATH", "FOR XML RAW, TYPE"];

    /// <summary>The modes a binary column is written in.</summary>
    private static readonly string[] BinaryModes = ["RAW", "RAW, ELEMENTS", "RAW, BINARY BASE64", "EXPLICIT", "EXPLICIT, BINARY BASE64"];

    /// <summary>Names as <c>PATH</c> reads them; the last are taken.</summary>
    private static readonly string[] Paths =
    [
        "g.n, g.id AS [@id]", "g.n AS [a/b], g.id AS [a/@id]", "g.n AS a, g.id AS [a/@id]", "g.n AS [a/b/c], g.id AS [a/@id]", "g.id + 1, g.id AS [@id]", "g.x, g.id AS [@id]",
        "g.n AS [*], g.id AS [@id]", "g.n AS [node()], g.id AS [@id]", "g.n AS [text()], g.id AS [@id]", "g.n AS [data()], g.id AS [@id]", "g.n AS [comment()], g.id AS [@id]", "g.n AS [processing-instruction(p)], g.id AS [@id]",
        "g.n AS [a/text()], g.id AS [a/@id]", "g.id AS [a/@id], g.id AS [@id]", "g.id AS [@id], g.n, g.id AS [@id]", "(SELECT h.v AS a FROM dbo.h AS h FOR XML PATH, TYPE), g.id AS [@id]", "*, g.id AS [@id]", "g.n AS [é], g.id AS [@id]",
        "g.id AS [@id], g.id AS [@id]", "g.id AS [a/@id], g.id AS [a/b/@id], g.n AS [a/b/@n], g.id AS [a/b/@id]", "NULL AS [@id], g.id AS [@id]", "g.b AS [@id], g.id AS [@id]",
        "g.x AS [@x]", "g.n, g.x AS [@x]", "g.id AS [@x], g.x AS [@x]", "g.n, g.id AS [@id], g.x AS [@x]",
        "g.id AS [@id], g.n", "g.n AS [a/b], g.id AS [c/@id]", "g.id AS [@id], g.id AS [@ID]", "g.id AS [a/@id], g.id AS [A/@id]", "g.id AS [a/@id], g.n AS b, g.id AS [a/@id]", "g.id AS [a/@id], g.id + 1, g.id AS [a/@id]", "g.id AS [a/b/c], g.id AS [a/d/@id]",
        "g.id, g.n AS id", "g.n AS a, g.id AS [a/b]", "g.id AS [@id], g.n AS [text()]",
    ];

    /// <summary>What a row's element is named: none has nowhere for the row's own attributes.</summary>
    private static readonly string[] WithoutRows = ["g.id AS [@id]", "g.n, g.id AS [@id]", "g.x AS [@x]", "g.n AS [a/b], g.id AS [a/@id], g.id AS [@id]", "g.id AS [a/@id], g.id AS [a/@id]", "g.id AS [a/@id], g.n AS [a/b]", "g.id"];

    /// <summary>Columns as <c>RAW</c> and <c>AUTO</c> write them; the last are taken.</summary>
    private static readonly string[] Attributes =
    [
        "g.id, g.id", "g.id, g.n AS id", "*, g.id", "1 AS a, 2 AS a", "g.id, (SELECT h.v AS a FROM dbo.h AS h FOR XML PATH) AS id", "g.x AS a, g.id AS a, g.n AS a", "g.id AS [a b], g.n AS [a b]", "NULL AS a, g.id AS a", "g.s, g.id AS s",
        "g.id + 1", "g.id, COUNT(*) OVER ()", "NULL", "CAST(g.n AS sql_variant)", "(SELECT h.v AS a FROM dbo.h AS h FOR XML PATH)", "(SELECT h.v AS a FROM dbo.h AS h FOR JSON PATH)", "g.id, g.id, g.id + 1", "g.id + 1, g.id, g.id",
        "g.id", "g.id, g.n AS ID", "g.id, g.n AS [id ]", "g.x, g.x", "g.x AS id, g.id", "g.x.query('/a')", "CAST(g.n AS xml)", "g.id, (SELECT h.v AS a FROM dbo.h AS h FOR XML PATH, TYPE)", "g.rv",
    ];

    /// <summary>Binary columns, which <c>RAW</c> and <c>EXPLICIT</c> take only with <c>BINARY BASE64</c>.</summary>
    private static readonly string[] Binaries = ["g.b", "g.i", "0x01 AS a", "CAST(NULL AS varbinary(4)) AS a", "g.id, g.id, g.b", "g.b, g.id + 1", "g.id + 1, g.b", "0x01", "g.b, g.b", "g.rv, g.id"];

    /// <summary>What <c>AUTO</c> reads one table of; the last read two, whose columns go to elements of their own.</summary>
    private static readonly string[] OneSource =
    [
        "SELECT v.a, v.a FROM (VALUES (1)) AS v (a)", "SELECT q.a, q.b AS a FROM (SELECT g.id AS a, h.id AS b FROM dbo.g AS g JOIN dbo.h AS h ON h.id = g.id) AS q", "SELECT t.a, t.a FROM @t AS t", "SELECT c.id, c.id FROM c", "SELECT h.v AS a, COUNT(*) AS a FROM dbo.h AS h GROUP BY h.v",
        "SELECT g.id, h.id + 1 FROM dbo.g AS g JOIN dbo.h AS h ON h.id = g.id",
        "SELECT g.id, h.id FROM dbo.g AS g JOIN dbo.h AS h ON h.id = g.id",
    ];

    /// <summary>A statement's own document with <c>TYPE</c>, and without it, where the server creates the procedure.</summary>
    private static readonly string[] Owns =
    [
        "SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW", "SELECT g.id + 1 FROM dbo.g AS g FOR XML AUTO", "SELECT g.id, g.id FROM dbo.g AS g FOR XML AUTO", "SELECT g.n, g.id AS [@id] FROM dbo.g AS g FOR XML PATH", "SELECT g.id AS [@id], g.id AS [@id] FROM dbo.g AS g FOR XML PATH",
        "SELECT g.id, g.id FROM dbo.g AS g FOR XML EXPLICIT", "SELECT g.b FROM dbo.g AS g FOR XML RAW", "(SELECT g.id, g.id FROM dbo.g AS g) FOR XML RAW", "SELECT g.id, g.id AS id FROM dbo.g AS g UNION ALL SELECT h.id, h.v FROM dbo.h AS h FOR XML RAW",
        "SELECT g.id, g.id AS id FROM dbo.g AS g INTERSECT SELECT h.id, h.v FROM dbo.h AS h FOR XML RAW", "SELECT g.n, g.id AS [@id] FROM dbo.g AS g UNION SELECT 'a', h.v FROM dbo.h AS h FOR XML PATH", "SELECT g.id, g.n FROM dbo.g AS g FOR XML RAW",
    ];

    /// <summary>Statements with <c>FOR XML</c> or <c>FOR JSON</c> where rows are taken, and what stands beside one; {0} is the clause. The last are taken.</summary>
    private static readonly string[] ForRows =
    [
        "DECLARE k CURSOR LOCAL FOR SELECT g.id FROM dbo.g AS g {0}", "DECLARE @k CURSOR; SET @k = CURSOR FOR SELECT g.id FROM dbo.g AS g {0}", "SELECT g.id INTO #a FROM dbo.g AS g {0}", "SELECT m.id INTO #a FROM dbo.missing AS m {0}",
        "DECLARE k CURSOR LOCAL FOR SELECT m.id FROM dbo.missing AS m {0}", "DECLARE k CURSOR LOCAL FOR SELECT g.id FROM dbo.g AS g UNION SELECT h.id FROM dbo.h AS h {0}", "DECLARE k CURSOR LOCAL FOR SELECT g.id FROM dbo.g AS g INTERSECT SELECT h.id FROM dbo.h AS h {0}",
        "DECLARE k CURSOR LOCAL FOR SELECT g.id FROM dbo.g AS g UNION SELECT h.id, h.v FROM dbo.h AS h {0}", "SELECT g.id INTO #a FROM dbo.g AS g UNION SELECT h.id FROM dbo.h AS h {0}", "DECLARE k CURSOR LOCAL FOR (SELECT g.id FROM dbo.g AS g) {0}",
        "IF 1 = 0 BEGIN DECLARE k CURSOR LOCAL FOR SELECT g.id FROM dbo.g AS g {0} END",

        // Beside what else the server refuses as it reads the text, in the text's order.
        "SELECT -'a' AS k INTO #a FROM dbo.g AS g {0}", "SELECT g.id INTO #a FROM dbo.g AS g {0}; SELECT -'a' AS k", "WITH c AS (SELECT 1 AS a) SELECT 1 AS a INTO #a {0}", "WITH c AS (SELECT 1 AS a) SELECT 1 AS a; SELECT g.id INTO #a FROM dbo.g AS g {0}",
        "PRINT (SELECT 1); SELECT g.id INTO #a FROM dbo.g AS g {0}", "SELECT g.id INTO #a FROM dbo.g AS g {0}; PRINT (SELECT 1)", "SELECT g.id INTO #a FROM dbo.g AS g FOR BROWSE; SELECT g.id INTO #b FROM dbo.g AS g {0}", "SELECT g.id INTO #a FROM dbo.g AS g {0}; SELECT g.id INTO #b FROM dbo.g AS g FOR BROWSE",
        "SELECT (SELECT g.id FROM dbo.g AS g UNION SELECT h.id FROM dbo.h AS h {0}) AS j INTO #a FROM dbo.g AS g {0}", "SELECT g.missing FROM dbo.g AS g; SELECT g.id INTO #a FROM dbo.g AS g {0}",
        "DECLARE k CURSOR LOCAL FOR SELECT (SELECT g.id FROM dbo.g AS g {0}) AS j", "SELECT (SELECT g.id FROM dbo.g AS g {0}) AS j INTO #a", "DECLARE k CURSOR LOCAL FOR SELECT d.a FROM (SELECT g.id FROM dbo.g AS g {0}) AS d (a)",
    ];

    [Fact]
    public async Task A_document_s_attributes_come_before_its_content_and_once_each() =>
        await Compared(
            [
                .. Paths.Select(p => AsValue($"SELECT {p} FROM dbo.g AS g FOR XML PATH")), .. Paths.Select(p => AsValue($"SELECT {p} FROM dbo.g AS g FOR XML PATH('r'), ROOT('q'), ELEMENTS XSINIL, TYPE")),
                .. WithoutRows.Select(p => AsValue($"SELECT {p} FROM dbo.g AS g FOR XML PATH('')")),
            ],
            least: 20);

    [Fact]
    public async Task A_document_of_attributes_has_a_name_of_its_own_for_each_column()
    {
        string[] modes = ["RAW", "RAW('r'), ROOT('q')", "RAW, TYPE", "RAW, XMLSCHEMA", "RAW, ELEMENTS", "RAW, ELEMENTS ABSENT", "RAW(''), ELEMENTS", "RAW('')", "AUTO", "AUTO, ELEMENTS"];
        await Compared([.. modes.SelectMany(m => Attributes.Where(a => Said(a, m)).Select(a => AsValue($"SELECT {a} FROM dbo.g AS g FOR XML {m}")))], least: 100, "6847");

        // Nothing is said of a binary column in AUTO, of a sql_variant with a schema, nor of what a method of xml gives.
        static bool Said(string columns, string mode) => mode switch
        {
            "AUTO" or "AUTO, ELEMENTS" => !columns.StartsWith('*'),
            "RAW, XMLSCHEMA" => !columns.StartsWith('*') && !columns.Contains("AS sql_variant", StringComparison.Ordinal),
            "RAW('')" => !columns.Contains(".query(", StringComparison.Ordinal),
            _ => true,
        };
    }

    [Fact]
    public async Task A_document_of_one_table_s_columns_is_one_element() =>
        await Compared([.. OneSource.Select(a => $"DECLARE @t TABLE (a int); WITH c AS (SELECT h.id FROM dbo.h AS h) {AsValue($"{a} FOR XML AUTO")} FROM c")], least: 1);

    [Fact]
    public async Task A_binary_column_is_written_only_as_base64() =>
        await Compared(
            [
                .. BinaryModes.SelectMany(m => Binaries.Select(b => AsValue($"SELECT {b} FROM dbo.g AS g FOR XML {m}"))),
                AsValue("SELECT 1 AS Tag, NULL AS Parent, g.b AS [r!1!b] FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 1 AS Tag, NULL AS Parent, g.b AS [r!1!b] FROM dbo.g AS g FOR XML EXPLICIT, BINARY BASE64"),
                AsValue("SELECT g.id, g.b FROM dbo.g AS g FOR XML AUTO"), AsValue("SELECT g.b FROM dbo.g AS g FOR XML PATH"),
            ],
            least: 8,
            "6820");

    [Fact]
    public async Task An_explicit_document_has_three_columns_at_least() =>
        await Compared(
            [
                AsValue("SELECT g.id, g.n FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 1 FOR XML EXPLICIT"), AsValue("SELECT * FROM dbo.h AS h FOR XML EXPLICIT"),
                AsValue("SELECT 1 AS Tag, NULL AS Parent, g.id AS [r!1!id] FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 1 AS TAG, NULL AS parent, g.id AS [r!1!id] FROM dbo.g AS g FOR XML EXPLICIT"),
            ],
            least: 2);

    [Fact]
    public async Task A_statement_s_own_document_is_checked_at_create_with_type() =>
        await Compared([.. Owns, .. Owns.Select(o => $"{o}, TYPE"), .. Owns.Select(o => $"IF 1 = 0 BEGIN {o}, TYPE END")], least: Owns.Length + 2);

    [Fact]
    public async Task A_document_for_a_cursor_or_a_select_into_is_refused() =>
        await Compared([.. Clauses.SelectMany(c => ForRows.Select(f => string.Format(CultureInfo.InvariantCulture, f, c)))], least: 12);

    [Fact]
    public async Task A_document_is_refused_wherever_it_is_a_value_or_a_relation_and_after_what_its_query_holds() =>
        await Compared(
            [
                .. Placed.SelectMany(d => new[]
                {
                    $"SELECT d.a FROM ({d}) AS d (a)", $"WITH d (a) AS ({d}) SELECT d.a FROM d", $"WITH d (a) AS ({d}) SELECT 5 AS z FROM dbo.h AS h", $"DECLARE @x nvarchar(max) = ({d})", $"IF EXISTS ({d}) SELECT 5 AS z", $"IF 1 = 0 {AsValue(d)}",
                    $"INSERT dbo.h (id) SELECT LEN(({d}))", $"SELECT (SELECT 1 AS a INTERSECT {d}) AS z", $"SELECT h.id, q.a FROM dbo.h AS h CROSS APPLY ({d}) AS q (a)",
                }).Where(s => !s.Contains("INTERSECT SELECT g.id, g.n ", StringComparison.Ordinal)),
                AsValue("SELECT g.id, g.id, SUM(g.b) AS s FROM dbo.g AS g FOR XML RAW"), AsValue("SELECT g.id, g.id, SUM(g.id) AS s FROM dbo.g AS g FOR XML RAW"), AsValue("SELECT g.id, g.id FROM dbo.g AS g ORDER BY 7 FOR XML RAW"), AsValue("SELECT TOP ('a') g.id, g.id FROM dbo.g AS g FOR XML RAW"),
                AsValue("SELECT g.id, g.id FROM dbo.g AS g WHERE g.x = 1 FOR XML RAW"), AsValue("SELECT g.id, g.id, (SELECT h.id + 1 FROM dbo.h AS h FOR XML RAW) AS q FROM dbo.g AS g FOR XML RAW"),
                "SELECT d.a FROM (SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW) AS d (a, b)", "SELECT (SELECT g.id, g.id FROM dbo.g AS g FOR JSON PATH) AS j, (SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW) AS k", "SELECT (SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW) AS j, (SELECT g.id, g.id FROM dbo.g AS g FOR JSON PATH) AS k",
                "SELECT (SELECT g.id, h.id FROM dbo.h AS h FOR XML RAW) AS j FROM dbo.g AS g",
            ],
            least: 8);

    [Theory]
    [InlineData("CREATE VIEW {0} AS {1}")]
    [InlineData("CREATE FUNCTION {0} () RETURNS TABLE AS RETURN ({1})")]
    public async Task A_view_s_or_inline_function_s_own_document_is_checked_at_create(string module)
    {
        string[] queries =
        [
            "SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW", "SELECT g.id + 1 FROM dbo.g AS g FOR XML RAW", "SELECT g.n, g.id AS [@id] FROM dbo.g AS g FOR XML PATH", "SELECT g.id FROM dbo.g AS g FOR XML EXPLICIT, TYPE",
            "SELECT d.a FROM (SELECT g.id, g.n FROM dbo.g AS g FOR XML RAW) AS d (a)",
        ];
        foreach (var level in Levels)
            await At(level);

        async Task At(int level)
        {
            var token = TestContext.Current.CancellationToken;
            await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            await scratch.ExecuteAsync(Schema, token);
            await using var session = await scratch.SessionAsync(token);
            string[] definitions = [.. queries.Select((q, i) => string.Format(CultureInfo.InvariantCulture, module, $"dbo.m{i}", q))];
            var warned = RefusedModules.Warned(Schema, definitions, level);
            for (var i = 0; i < definitions.Length; i++)
                Assert.Equal((definitions[i], await RefusedModules.FirstError(session, definitions[i], token)), (definitions[i], warned.GetValueOrDefault($"dbo.m{i}")));
            Assert.Equal(queries.Length - 1, warned.Count);
        }
    }

    [Theory]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    public async Task A_document_the_server_refuses_is_refused_alike_at_the_levels_between(int level) =>
        await RefusedModules.Compared(
            server,
            Schema,
            [
                AsValue("SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW"), AsValue("SELECT g.id + 1 FROM dbo.g AS g FOR XML RAW"), AsValue("SELECT g.b FROM dbo.g AS g FOR XML RAW"), AsValue("SELECT g.id FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT g.n, g.id AS [@id] FROM dbo.g AS g FOR XML PATH"),
                AsValue("SELECT g.x AS [@x] FROM dbo.g AS g FOR XML PATH"), AsValue("SELECT g.id AS [@id] FROM dbo.g AS g FOR XML PATH('')"), "SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW, TYPE", "SELECT g.id INTO #a FROM dbo.g AS g FOR XML RAW", "SELECT g.id INTO #a FROM dbo.g AS g FOR JSON PATH",
                "SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW",
            ],
            level,
            least: 1);

    [Theory]
    [InlineData("FOR XML RAW")]
    [InlineData("FOR XML AUTO")]
    [InlineData("FOR JSON PATH")]
    [InlineData("FOR JSON AUTO")]
    public async Task A_select_that_sets_a_variable_with_a_for_clause_fails_each_call_but_of_an_inlined_function(string clause)
    {
        foreach (var level in Levels)
            await At(level);

        async Task At(int level)
        {
            var token = TestContext.Current.CancellationToken;
            await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            await scratch.ExecuteAsync($"{Schema} INSERT dbo.h VALUES (3, 4);", token);
            await scratch.ExecuteAsync($"CREATE FUNCTION dbo.f () RETURNS int AS BEGIN DECLARE @v int; SELECT @v = h.v FROM dbo.h AS h {clause}; RETURN @v; END", token);
            await using var session = await scratch.SessionAsync(token);
            string[] bodies =
            [
                $"DECLARE @v int; SELECT @v = h.v FROM dbo.h AS h {clause}; SELECT 5 AS z",
                $"DECLARE @v int = 0; IF @v = 1 SELECT @v = h.v FROM dbo.h AS h {clause}; SELECT 5 AS z",
                $"DECLARE @v int; BEGIN TRY SELECT @v = h.v FROM dbo.h AS h {clause}; END TRY BEGIN CATCH SELECT 6 AS z; END CATCH; SELECT 5 AS z",
            ];
            foreach (var body in bodies)
            {
                Assert.Null(await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.p AS {body}", token));
                Assert.Equal((level, body, "6819"), (level, body, await RefusedModules.FirstError(session, "EXEC dbo.p", token)));
            }

            await using var called = session.Command("SELECT dbo.f()");
            if (level < 150)
                Assert.Equal(6819, (await Assert.ThrowsAsync<SqlException>(() => called.ExecuteScalarAsync(token))).Number);
            else
                Assert.Equal(4, await called.ExecuteScalarAsync(token));
        }
    }

    private static string AsValue(string query) => $"SELECT ({query}) AS z";

    private async Task Compared(IReadOnlyList<string> statements, int least, params string[] @unchecked)
    {
        foreach (var level in Levels)
            await RefusedModules.Compared(server, Schema, statements, level, least, @unchecked);
    }
}

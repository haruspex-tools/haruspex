using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses a module for because of the columns a <c>FOR XML</c> writes its document from, and for <c>FOR XML</c> or <c>FOR JSON</c> where
/// rows are taken, are what haruspex warns of (docs/decisions/0234). Each list has what is refused beside the nearest that is taken.
/// <c>RefusedDocumentObservationTests</c> has the documents of <c>FOR JSON</c>, and <c>AUTO</c> over no table.
/// </summary>
public class RefusedXmlDocumentObservationTests(SqlServerFixture server)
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

    /// <summary>What a path ends in to write a text, a comment or an instruction, which no <c>xml</c> can be, and last the two that take one.</summary>
    private static readonly string[] Texts = ["text()", "data()", "comment()", "processing-instruction(p)", "*", "node()"];

    /// <summary>Names as <c>PATH</c> reads them; the last are taken.</summary>
    private static readonly string[] Paths =
    [
        "g.n, g.id AS [@id]", "g.n AS [a/b], g.id AS [a/@id]", "g.n AS a, g.id AS [a/@id]", "g.n AS [a/b/c], g.id AS [a/@id]", "g.id + 1, g.id AS [@id]", "g.x, g.id AS [@id]",
        "g.n AS [*], g.id AS [@id]", "g.n AS [node()], g.id AS [@id]", "g.n AS [text()], g.id AS [@id]", "g.n AS [data()], g.id AS [@id]", "g.n AS [comment()], g.id AS [@id]", "g.n AS [processing-instruction(p)], g.id AS [@id]",
        "g.n AS [a/text()], g.id AS [a/@id]", "g.id AS [a/@id], g.id AS [@id]", "g.id AS [@id], g.n, g.id AS [@id]", "(SELECT h.v AS a FROM dbo.h AS h FOR XML PATH, TYPE), g.id AS [@id]", "*, g.id AS [@id]", "g.n AS [é], g.id AS [@id]",
        "g.id AS [@id], g.id AS [@id]", "g.id AS [a/@id], g.id AS [a/b/@id], g.n AS [a/b/@n], g.id AS [a/b/@id]", "NULL AS [@id], g.id AS [@id]", "g.b AS [@id], g.id AS [@id]",
        .. Texts.SelectMany(t => new[] { $"g.x AS [{t}]", $"g.x AS [a/{t}], g.n AS [1a]", $"g.n AS [1a], g.x AS [{t}]", $"g.x AS [{t}], g.id AS [@id]", $"g.id AS [a/@i], g.x AS [a/{t}]", $"g.n AS [{t}]" }),
        "g.x AS [@x]", "g.n, g.x AS [@x]", "g.id AS [@x], g.x AS [@x]", "g.n, g.id AS [@id], g.x AS [@x]",
        "g.id AS [@id], g.n", "g.n AS [a/b], g.id AS [c/@id]", "g.id AS [@id], g.id AS [@ID]", "g.id AS [a/@id], g.id AS [A/@id]", "g.id AS [a/@id], g.n AS b, g.id AS [a/@id]", "g.id AS [a/@id], g.id + 1, g.id AS [a/@id]", "g.id AS [a/b/c], g.id AS [a/d/@id]",
        "g.id, g.n AS id", "g.n AS a, g.id AS [a/b]", "g.id AS [@id], g.n AS [text()]",
    ];

    /// <summary>Names of a <c>PATH</c>'s column, of which the server looks at each step in turn.</summary>
    private static readonly string[] Steps =
    [
        "a", "a/b", "a/@b", "@a", "a.b-c_d", "_a", "a1", "é", "x/é", "日", "xml", "xml-a", "XMLNS", "xml:lang", "@xml:lang", "xml:lang/a", "*", "a/*", "text()", "a/data()", "node()", "comment()", "processing-instruction(p)",
        "/", "/a", "a/", "a//b", "a/@b/", "/1a", "1a/", "text()/", "@/a", "a//1b", "1a//b", "e:a//b", "xmlns//a", "text()//a",
        "@", "@@a", "@a/b", "a/@b/c", "a b", " a", "a ", "1a", "-a", ".", "..", "a!b", "a$", "a(b", "foo()", "TEXT()", "text( )", "node()/a", "a/text()/b", "@text()", "*/a", "@*", "a*", "a/ b", "1a/e:b",
        "e:a", "@e:a", "a/e:b", "e:a/b", "xsi:a", "@xsi:nil", "XML:a", "e:b/1a", "e:a/xmlns", "xmlns", "@xmlns", "a/xmlns", "a/xmlns/b", "xmlns/1a", "xmlns:a", "processing-instruction()", "processing-instruction(xml)",
    ];

    private static readonly string[] Directives = ["element", "elementxsinil", "xml", "hide", "cdata", "xmltext", "id", "idref", "idrefs", "nmtoken", "nmtokens"];

    /// <summary>What <c>EXPLICIT</c> writes after its tag and its parent; the last of each kind are taken.</summary>
    private static readonly string[] ExplicitColumns =
    [
        "g.id", "g.id + 1", "g.id AS a", "g.id AS [r!]", "g.id AS [r!!a]", "g.id AS [!1!a]", "g.id AS [!1]", "g.id AS [!]", "g.id AS [!!]", "g.id AS [r!x!a]", "g.id AS [r!0!a]", "g.id AS [r!00!a]", "g.id AS [r!-1!a]", "g.id AS [r!+1!a]", "g.id AS [r! 1!a]", "g.id AS [r!1.0!a]",
        "g.id AS [r!1!a], g.id AS b", "g.id AS b, g.id AS [r!1!a]", "g.id AS [r!1!a!bad]", "g.id AS [r!1!a!]", "g.id AS [r!1!!]", "g.id AS [!!!]", "g.id AS [!1!a!bad]", "g.id AS [!1!a!element]", "g.id AS [r!x!a!bad]", "g.id AS [r!0!a!bad]", "g.id AS [r!1!a!bad!x]", "g.id AS [r!1!a!element ]",
        "g.id AS [r!1!a!attribute]", "g.id AS [r!1!a!entity]", "g.id AS [r!1!a!cdata!element]", "g.x AS [r!1!!cdata]", "g.x AS [r!1!!cdata], g.id AS b", "g.id AS [r!1!a], g.id AS [q!1!b]", "g.id AS [r!1!a], g.id AS [R!01!b]",
        "g.id AS [r!1!a], g.id AS [q!1!b], g.id AS b", "g.id AS [r!1!a], g.id AS [q!1!b!bad]", "g.id AS [r!1!a], g.id AS b, g.id AS [q!1!b]", "g.id AS [r!1!a!xmltext], g.id AS [r!1!b!xmltext], g.id AS b", "g.id AS [r!1!a!xmltext], g.id AS [q!2!b!xmltext], g.id AS b",
        "g.id AS [r!1]", "g.id AS [r!1!]", "g.id AS [r!1!a]", "g.id AS [r!01!a]", "g.id AS [r!2!a]", "g.id AS [r!300!a]", "g.id AS [1r!1!a b]", "g.id AS [ r!1!1a]", "g.id AS [a:r!1!xmlns]", "g.id AS [r!1!é]", "g.x AS [r!1!a]", "g.id AS [r!1!a], g.n AS [r!1!a]", "g.id AS [r!1!a], g.n AS [q!2!n]",
        .. Directives.SelectMany(d => new[] { $"g.id AS [r!1!a!{d}]", $"g.id AS [r!1!!{d.ToUpperInvariant()}]" }), "g.id AS [r!1!a!xml!hide]",
    ];

    /// <summary>What stands as an <c>EXPLICIT</c>'s tag or its parent, which are each an <c>int</c>, and the parent can be <c>NULL</c>.</summary>
    private static readonly string[] Tags =
    [
        "g.id", "1", "0", "-1", "(1)", "1 + 1", "@i", "g.id % 2", "ISNULL(g.id, 0)", "ISNULL(NULL, 1)", "CASE WHEN g.id = 1 THEN 1 END", "NULLIF(g.id, 1)", "CAST(NULL AS int)", "COUNT(*) OVER ()", "SUM(CAST(1 AS smallint)) OVER ()", "ABS(CAST(1 AS smallint))", "(SELECT 1)", "(SELECT NULL)", "NULL + 1",
        "NULL", "(NULL)", "'1'", "g.n", "g.s", "g.x", "1.0", "1e0", "2147483648", "CAST(1 AS bit)", "CAST(1 AS tinyint)", "CAST(NULL AS smallint)", "CAST(1 AS decimal(9, 0))", "@s", "COUNT_BIG(*) OVER ()", "ROW_NUMBER() OVER (ORDER BY g.id)", "NULLIF(1000, 1)",
    ];

    private static readonly string[] Tagged = ["1 AS tag, NULL AS PARENT", "1 AS [Tag ], NULL AS Parent", "1 AS b, NULL AS c", "1, NULL", "NULL AS Parent, 1 AS Tag", "1 AS Parent, 1 AS Tag", "1 AS Tag, 1 AS b", "1 AS b, 1 AS Parent"];

    /// <summary>Set operations for <c>EXPLICIT</c>, whose tag and parent are of the type of all their queries.</summary>
    private static readonly string[] TaggedQueries =
    [
        "SELECT 1 AS Tag, NULL AS Parent, 1 AS [r!1!a] UNION ALL SELECT 2, 1, 5", "SELECT 1 AS Tag, NULL AS Parent, 1 AS [r!1!a] UNION ALL SELECT 2, NULL, 5", "SELECT NULL AS Tag, NULL AS Parent, 1 AS [r!1!a] UNION ALL SELECT 2, 1, 5",
        "SELECT CAST(1 AS smallint) AS Tag, NULL AS Parent, 1 AS [r!1!a] UNION ALL SELECT 2, 1, 5", "SELECT 1 AS Tag, NULL AS Parent, 1 AS [r!1!a] UNION ALL SELECT CAST(2 AS bigint), 1, 5", "SELECT 1 AS Tag, NULL AS Parent, 1 AS [r!1!a] UNION ALL SELECT 2, CAST(1 AS smallint), 5",
        "SELECT 1 AS b, NULL AS Parent, 1 AS [r!1!a] UNION ALL SELECT 2 AS Tag, 1, 5", "SELECT 1 AS Tag, NULL AS Parent, 1 AS b UNION ALL SELECT 2, 1, 5 AS [r!1!a]",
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
            least: 8);

    [Fact]
    public async Task An_explicit_document_has_three_columns_at_least() =>
        await Compared(
            [
                AsValue("SELECT g.id, g.n FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 1 FOR XML EXPLICIT"), AsValue("SELECT * FROM dbo.h AS h FOR XML EXPLICIT"),
                AsValue("SELECT 1 AS Tag, NULL AS Parent, g.id AS [r!1!id] FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 1 AS TAG, NULL AS parent, g.id AS [r!1!id] FROM dbo.g AS g FOR XML EXPLICIT"),
            ],
            least: 2);

    [Fact]
    public async Task An_explicit_document_s_columns_name_an_element_and_a_tag() =>
        await Compared([.. ExplicitColumns.Select(c => AsValue($"SELECT 1 AS Tag, NULL AS Parent, {c} FROM dbo.g AS g FOR XML EXPLICIT"))], least: 30, "6817", "6827", "6843");

    [Fact]
    public async Task An_explicit_document_starts_with_a_tag_and_a_parent() =>
        await Compared(
            [
                .. Tags.Select(t => $"DECLARE @i int = 1, @s smallint = 1; {AsValue($"SELECT {t} AS Tag, 0 AS Parent, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT")}"),
                .. Tags.Select(t => $"DECLARE @i int = 1, @s smallint = 1; {AsValue($"SELECT 1 AS Tag, {t} AS Parent, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT")}"),
                .. Tagged.Select(t => AsValue($"SELECT {t}, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT")), .. TaggedQueries.Select(q => $"{q} FOR XML EXPLICIT, TYPE"),
                .. TaggedQueries.Select(q => AsValue($"SELECT d.* FROM (SELECT 1 AS o) AS o CROSS JOIN ({q}) AS d FOR XML EXPLICIT")),
                AsValue("SELECT q.t AS Tag, q.p AS Parent, 1 AS [r!1!a] FROM (SELECT NULL AS p, 1 AS t) AS q FOR XML EXPLICIT"), AsValue("SELECT q.t AS Tag, q.p AS Parent, 1 AS [r!1!a] FROM (SELECT CAST(1 AS smallint) AS p, 1 AS t) AS q FOR XML EXPLICIT"),
            ],
            least: 40);

    [Fact]
    public async Task A_path_is_refused_for_the_first_of_its_steps_that_is_none() =>
        await Compared(
            [
                .. Steps.Select(n => AsValue($"SELECT g.n AS [{n}] FROM dbo.g AS g FOR XML PATH")), .. Steps.Where(n => !n.StartsWith('@') && n != "日").Select(n => AsValue($"SELECT g.n AS [{n}], g.id AS [@id] FROM dbo.g AS g FOR XML PATH")),
                .. Steps.Select(n => AsValue($"SELECT g.id AS k, g.n AS [{n}] FROM dbo.g AS g FOR XML PATH('')")),
                .. Steps.Where(n => n.Contains("xsi", StringComparison.Ordinal)).Select(n => AsValue($"SELECT g.n AS [{n}] FROM dbo.g AS g FOR XML PATH, ELEMENTS XSINIL")),
            ],
            least: 46,
            "6854",
            "6879");

    [Fact]
    public async Task A_row_s_or_a_root_s_name_is_an_xml_name()
    {
        string[] names = ["r", "a.b-c_d", "_", "é", "xml", "xml:a", "XMLNS", "1a", "a b", " ", "a/b", "@a", "*", "text()", "-a", "a:b", "xsi:a", "xmlns", "xmlns:a", ""];
        string[] modes = ["PATH('{0}')", "RAW('{0}')", "RAW('{0}'), ELEMENTS", "PATH, ROOT('{0}')", "RAW, ROOT('{0}')", "AUTO, ROOT('{0}')", "AUTO, ELEMENTS, ROOT('{0}')", "RAW('{0}'), XMLSCHEMA"];
        await Compared([.. modes.SelectMany(m => names.Select(n => AsValue($"SELECT g.n FROM dbo.g AS g FOR XML {string.Format(CultureInfo.InvariantCulture, m, n)}")))], least: 50, "6863");
    }

    /// <summary>
    /// No mode writes a <c>geography</c> or a <c>geometry</c>, each a <c>hierarchyid</c>. <c>PATH</c> looks for one before anything else, <c>EXPLICIT</c> beside the binary columns, and <c>RAW</c> and
    /// <c>AUTO</c> as they come to each column.
    /// </summary>
    [Fact]
    public async Task A_document_holds_no_spatial_value()
    {
        const string Places = "CREATE TABLE dbo.s (id int NOT NULL PRIMARY KEY, o geography NULL, m geometry NULL, h hierarchyid NULL, b varbinary(9) NULL, x xml NULL);";
        string[] modes =
        [
            "RAW", "RAW, ELEMENTS", "RAW('a b')", "RAW('')", "RAW, XMLSCHEMA", "RAW, XMLDATA", "RAW, BINARY BASE64", "AUTO", "AUTO, ELEMENTS", "AUTO, ROOT('1a')", "AUTO, BINARY BASE64", "PATH", "PATH('')", "PATH('a b')", "PATH, ROOT('')", "PATH, XMLDATA",
            "EXPLICIT", "EXPLICIT, ELEMENTS", "EXPLICIT, ROOT('1a')", "EXPLICIT, BINARY BASE64",
        ];
        string[] columns =
        [
            "s.{0}", "s.{0} AS q, s.id + 1", "s.id + 1, s.{0} AS q", "CAST(s.{0} AS {1})", "s.{0} AS [@a b]", "s.id AS [a b], s.{0}", "s.{0} AS q, s.id AS q, s.id AS q", "s.x AS [@x], s.{0}", "CASE WHEN s.id = 1 THEN s.{0} END AS q",
            "s.{0}, NULL AS Parent, s.id AS [r!1!a]", "1 AS Tag, s.{0} AS Parent, s.id AS [r!1!a]", "1 AS Tag, NULL AS Parent, s.{0} AS [r!1!a]", "1 AS Tag, NULL AS Parent, s.id AS b, s.{0} AS [r!1!a]",
        ];
        (string Name, string Type)[] types = [("o", "geography"), ("m", "geometry"), ("h", "hierarchyid")];
        List<string> statements = [.. from mode in modes from column in columns from type in types select AsValue($"SELECT {string.Format(CultureInfo.InvariantCulture, column, type.Name, type.Type)} FROM dbo.s AS s FOR XML {mode}")];

        // Beside a binary column, whose error in AUTO is another.
        string[] besideBytes = ["s.b, s.{0}", "s.{0}, s.b", "1 AS Tag, s.b AS Parent, s.{0} AS [r!1!a]"];
        foreach (var mode in modes.Where(m => !m.StartsWith("AUTO", StringComparison.Ordinal)))
            statements.AddRange(from column in besideBytes from type in types select AsValue($"SELECT {string.Format(CultureInfo.InvariantCulture, column, type.Name)} FROM dbo.s AS s FOR XML {mode}"));

        // What a method gives isn't one.
        statements.AddRange(from mode in modes.Where(m => m is "RAW" or "AUTO" or "PATH") from type in types select AsValue($"SELECT s.id, s.{type.Name}.ToString() AS q FROM dbo.s AS s FOR XML {mode}"));

        foreach (var level in server.Levels([.. Levels]))
            await RefusedModules.Compared(server, Places, statements, level, least: 60, "6855", "6860");
    }

    [Fact]
    public async Task A_prefix_is_taken_where_it_is_declared()
    {
        string[] queries =
        [
            "SELECT g.n AS [e:a] FROM dbo.g AS g FOR XML PATH", "SELECT g.n FROM dbo.g AS g FOR XML PATH('e:r')", "SELECT g.n FROM dbo.g AS g FOR XML RAW, ROOT('e:r')", "SELECT g.n AS [1a] FROM dbo.g AS g FOR XML PATH", "SELECT g.n AS [a//b] FROM dbo.g AS g FOR XML PATH",
            "SELECT g.n AS [xmlns] FROM dbo.g AS g FOR XML PATH", "SELECT 1 AS Tag, NULL AS Parent, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT", "SELECT g.id AS a, g.b FROM dbo.g AS g FOR XML EXPLICIT", "SELECT g.id FROM dbo.g AS g FOR XML EXPLICIT, ROOT('1a')",
            "SELECT g.id FROM dbo.g AS g FOR XML EXPLICIT, ELEMENTS", "SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW", "SELECT g.id AS [a b], g.id AS [a b] FROM dbo.g AS g FOR XML RAW",
        ];
        const string With = "WITH XMLNAMESPACES ('urn:e' AS e)";
        await Compared(
            [
                .. queries.Select(q => $"{With} {AsValue(q)}"), .. queries.Select(q => $"{With} SELECT 1 AS a; {AsValue(q)}"), .. queries.Select(q => $"{AsValue(q)}; {With} SELECT 1 AS a"),
                .. queries.Select(q => $"{With}, c AS (SELECT 1 AS a) SELECT ({q}) AS z FROM c"), .. queries.Select(q => $"{With} UPDATE h SET h.v = LEN(({q})) FROM dbo.h AS h"),
            ],
            least: 11);

        // Beside a name with a colon or xmlns, or a table's in AUTO, one named twice comes later, and haruspex says nothing.
        string[] twice = ["SELECT g.id AS [xmlns], g.id AS [xmlns] FROM dbo.g AS g FOR XML RAW", "SELECT g.id AS [q:a], g.id AS [q:a] FROM dbo.g AS g FOR XML RAW", "SELECT g.id AS [a:], g.id AS [a:] FROM dbo.g AS g FOR XML RAW", "SELECT xmlns.id, xmlns.id FROM dbo.g AS xmlns FOR XML AUTO"];
        await Compared([.. twice.Select(q => $"{With} {AsValue(q)}")], least: 0, "6846", "6850", "6867");
        await Compared([.. twice.Select(AsValue)], least: 0);
    }

    [Theory]
    [InlineData("SELECT (SELECT k.b FROM dbo.k AS k FOR XML AUTO) AS [c d] FOR XML PATH, TYPE", "6831", "SELECT (SELECT k.id FROM dbo.k AS k FOR XML AUTO) AS [c d] FOR XML PATH, TYPE")]
    [InlineData("SELECT (SELECT k.b FROM dbo.k AS k FOR XML AUTO) AS a; SELECT (SELECT 1 AS [c d] FOR XML PATH) AS b", "6831", "SELECT (SELECT k.id FROM dbo.k AS k FOR XML AUTO) AS a; SELECT (SELECT 1 AS [c d] FOR XML PATH) AS b")]
    [InlineData("WITH XMLNAMESPACES ('u' AS p) SELECT (SELECT k.id AS [xmlns] FROM dbo.k AS k FOR XML AUTO) AS [c d] FOR XML PATH, TYPE", "6867", "WITH XMLNAMESPACES ('u' AS p) SELECT (SELECT k.id FROM dbo.k AS k FOR XML AUTO) AS [c d] FOR XML PATH, TYPE")]
    [InlineData("SELECT (SELECT 1 AS [c d] FOR XML PATH) AS b, (SELECT k.b FROM dbo.k AS k FOR XML AUTO) AS a", "6850", null)]
    public async Task A_document_that_isn_t_read_may_be_refused_before_one_that_is(string body, string error, string? alone)
    {
        var token = TestContext.Current.CancellationToken;
        const string Table = "CREATE TABLE dbo.k (id int NULL, b varbinary(9) NULL);";
        var definition = $"CREATE PROCEDURE dbo.p AS {body}";
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Table, token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(error, await RefusedModules.FirstError(session, definition, token));

        // The fault named is given once the other document has none.
        if (alone is not null)
            Assert.Equal("6850", await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS {alone}", token));
        Assert.Contains("(error 6850)", Assert.Single(RefusedModules.Messages(Table, [definition], 170)), StringComparison.Ordinal);
    }

    /// <summary>Two faults of one document, in each order: the server refuses it for one, and it isn't always the first written.</summary>
    [Fact]
    public async Task Which_fault_of_a_document_comes_first()
    {
        string[] attributes = ["g.id + 1", "g.b", "g.id, g.id", "g.id"];
        string[] rows = ["", "('1a')", "('a:b')", "('')"];
        string[] roots = ["", ", ROOT('1b')", ", ROOT('c:d')", ", ROOT('')"];
        string[] paths = ["g.n AS [/a]", "g.n AS [1a]", "g.n AS [e:a]", "g.n AS [xmlns]", "g.x AS [@x]", "g.n AS q, g.id AS [q/@i]", "g.n AS q, g.id AS [@i]", "g.id AS [w/@i], g.id AS [w/@i]", "g.id AS [@k]"];
        string[] tags = ["1 AS Tag", "'a' AS Tag", "NULL AS Tag", "1 AS b", "'a' AS b", "g.b AS Tag"];
        string[] parents = ["NULL AS Parent", "'a' AS Parent", "NULL AS c", "'a' AS c", "g.b AS c"];
        string[] data = ["g.id AS [r!1!a]", "g.id AS b", "g.id AS [r!1!a!bad]", "g.id AS [r!x!a!bad]", "g.b AS b", "g.id + 1"];
        await Compared(
            [
                .. attributes.SelectMany(_ => attributes, (a, b) => $"{a}, {b}").Concat(attributes).SelectMany(_ => rows, (c, r) => $"SELECT {c} FROM dbo.g AS g FOR XML RAW{r}").SelectMany(_ => roots, (q, r) => AsValue(q + r)),
                .. paths.SelectMany(_ => rows, (c, r) => $"SELECT {c} FROM dbo.g AS g FOR XML PATH{r}").SelectMany(_ => roots, (q, r) => AsValue(q + r)),
                .. paths.SelectMany(_ => paths, (a, b) => AsValue($"SELECT {a}, {b} FROM dbo.g AS g FOR XML PATH")),
                .. tags.SelectMany(_ => parents, (t, p) => $"{t}, {p}").SelectMany(_ => data, (s, d) => AsValue($"SELECT {s}, {d} FROM dbo.g AS g FOR XML EXPLICIT")),
                .. data.SelectMany(_ => data, (a, b) => AsValue($"SELECT 1 AS Tag, NULL AS Parent, {a}, {b} FROM dbo.g AS g FOR XML EXPLICIT")),
                .. tags.SelectMany(_ => roots, (t, r) => AsValue($"SELECT {t}, NULL AS Parent, g.id AS b FROM dbo.g AS g FOR XML EXPLICIT{r}")), .. tags.SelectMany(_ => roots, (t, r) => AsValue($"SELECT {t} FROM dbo.g AS g FOR XML EXPLICIT{r}")),
                .. tags.SelectMany(_ => roots, (t, r) => AsValue($"SELECT {t}, NULL AS Parent, g.b AS b FROM dbo.g AS g FOR XML EXPLICIT, ELEMENTS XSINIL{r}")), AsValue("SELECT g.id FROM dbo.g AS g FOR XML EXPLICIT, ELEMENTS"), AsValue("SELECT g.id FROM dbo.g AS g FOR XML EXPLICIT, ELEMENTS ABSENT"),
            ],
            least: 4);
    }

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
            "SELECT g.n AS [1a] FROM dbo.g AS g FOR XML PATH", "SELECT g.n FROM dbo.g AS g FOR XML PATH, ROOT('a b')", "SELECT 1 AS Tag, NULL AS Parent, g.id AS b FROM dbo.g AS g FOR XML EXPLICIT",
            "SELECT d.a FROM (SELECT g.id, g.n FROM dbo.g AS g FOR XML RAW) AS d (a)",
        ];
        foreach (var level in server.Levels([.. Levels]))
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
                AsValue("SELECT g.x AS [@x] FROM dbo.g AS g FOR XML PATH"), AsValue("SELECT g.id AS [@id] FROM dbo.g AS g FOR XML PATH('')"),
                AsValue("SELECT 1 AS Tag, NULL AS Parent, g.id FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 1 AS Tag, NULL AS Parent, g.id AS [r!1!a!bad] FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 'a' AS Tag, NULL AS Parent, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT"),
                AsValue("SELECT 1 AS Tag, 'a' AS Parent, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT"), AsValue("SELECT 1 AS a, NULL AS Parent, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT"), $"WITH XMLNAMESPACES ('urn:e' AS e) {AsValue("SELECT 1 AS Tag, NULL AS Parent, g.id AS [r!1!a] FROM dbo.g AS g FOR XML EXPLICIT")}",
                AsValue("SELECT g.n AS [a//b] FROM dbo.g AS g FOR XML PATH"), AsValue("SELECT g.n AS [1a] FROM dbo.g AS g FOR XML PATH"), AsValue("SELECT g.n AS [e:a] FROM dbo.g AS g FOR XML PATH"), AsValue("SELECT g.n AS [xmlns] FROM dbo.g AS g FOR XML PATH"),
                AsValue("SELECT g.n FROM dbo.g AS g FOR XML PATH('a b')"), AsValue("SELECT g.n FROM dbo.g AS g FOR XML RAW, ROOT('')"), AsValue("SELECT g.n AS [a/@b] FROM dbo.g AS g FOR XML PATH('r'), ROOT('q')"), "SELECT g.id, g.id FROM dbo.g AS g FOR XML RAW, TYPE", "SELECT g.id INTO #a FROM dbo.g AS g FOR XML RAW", "SELECT g.id INTO #a FROM dbo.g AS g FOR JSON PATH",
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
        foreach (var level in server.Levels([.. Levels]))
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
        foreach (var level in server.Levels([.. Levels]))
            await RefusedModules.Compared(server, Schema, statements, level, least, @unchecked);
    }
}

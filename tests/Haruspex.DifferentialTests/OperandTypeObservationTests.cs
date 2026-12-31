using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The type each form of operand is checked as is the one haruspex takes it for (<c>OperandTypes</c>). Each is put beside the eight
/// operands that tell the types of <c>OperandPairs</c> apart: the server refuses each statement with the error the table gives the
/// type haruspex found, or takes it, and haruspex warns of those and no others.
/// </summary>
public partial class OperandTypeObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TYPE dbo.code FROM nvarchar(12) NULL;
        GO
        CREATE TABLE dbo.g (id int NOT NULL, bt bit, ti tinyint, i int, bi bigint, d decimal(9,2), m money, f float, r real, c char(5), v varchar(20), vm varchar(max), nc nchar(5), nv nvarchar(20), nvm nvarchar(max),
            b varbinary(8), bm varbinary(max), dd date, t time(3), dt datetime, sdt smalldatetime, dt2 datetime2(3), dto datetimeoffset(3), g uniqueidentifier, x xml, j json, sv sql_variant, rv timestamp,
            code dbo.code, twice AS i * 2, joined AS v + nv, geo geography, geom geometry, h hierarchyid);
        GO
        CREATE TABLE dbo.probe (vm varchar(max), rv timestamp, dd date, x xml, sv sql_variant, v varchar(20), dt datetime);
        GO
        CREATE VIEW dbo.w AS SELECT d AS amount, dd AS due, v + nv AS label, CASE WHEN i = 1 THEN dt END AS at FROM dbo.g;
        GO
        CREATE VIEW dbo.ww AS SELECT w.*, g.x FROM dbo.w AS w CROSS JOIN dbo.g AS g;
        GO
        CREATE FUNCTION dbo.rate(@x int) RETURNS decimal(9,2) AS BEGIN RETURN 1; END;
        GO
        CREATE FUNCTION dbo.lines(@d date) RETURNS TABLE AS RETURN SELECT @d AS due, i AS n FROM dbo.g;
        GO
        CREATE VIEW dbo.hole AS SELECT NULL AS n;
        GO
        CREATE FUNCTION dbo.gap() RETURNS TABLE AS RETURN SELECT NULL AS n;
        GO
        CREATE FUNCTION dbo.filled() RETURNS @r TABLE (dd date, x xml) AS BEGIN RETURN; END;
        GO
        """;

    /// <summary>The schema above, without its one column of a type 2022 lacks, which no statement here reads.</summary>
    private string Tables => server.Has(ServerFeature.JsonType) ? Schema : Schema.Replace(" j json,", "", StringComparison.Ordinal);

    /// <summary>What tells the types apart: an operator, with the operand (E) on either side.</summary>
    private static readonly string[] Probes = ["{0} = p.vm", "{0} - p.rv", "{0} = p.dd", "{0} = p.x", "p.rv LIKE {0}", "{0} = p.sv", "{0} % p.v", "{0} = p.dt"];

    /// <summary>Each form of operand haruspex knows the type of, over <c>dbo.g</c> unless it has a FROM of its own.</summary>
    private static readonly string[] Operands =
    [
        "g.i", "(g.d)", "g.code", "g.twice", "g.joined", "g.x",

        // Types of the CLR, each as it is declared.
        "g.geo", "g.geom", "g.h", "CAST(NULL AS geography)", "CAST('/' AS hierarchyid)", "CONVERT(geometry, g.vm)", "TRY_CAST(g.b AS hierarchyid)", "ISNULL(g.h, NULL)", "COALESCE(NULL, g.geo)", "IIF(g.i = 1, g.h, g.h)",
        "(SELECT MAX(k.h) FROM dbo.g AS k)", "(SELECT e.a FROM (SELECT k.geom AS a FROM dbo.g AS k) AS e)", "(SELECT e.a FROM (SELECT k.h AS a FROM dbo.g AS k UNION ALL SELECT k.h FROM dbo.g AS k) AS e)",

        // Literals.
        "1", "2147483648", "1.5", "1e0", "$1", "'a'", "N'a'", "''", "0x01",

        // Conversions.
        "CAST(g.v AS date)", "CAST(NULL AS date)", "CONVERT(varchar, g.i)", "CONVERT(nvarchar(max), g.i)", "TRY_CAST(g.v AS time)", "TRY_CONVERT(float, g.v)", "CAST(g.v AS xml)",

        // Operators.
        "+g.dd", "-g.d", "~g.i", "g.i + g.d", "g.i + 1", "g.m * g.i", "g.f / g.i", "g.d % g.i", "g.v + g.nv", "g.v + g.vm", "g.b + g.b", "g.dt + 1", "g.dt - g.dt", "g.i & g.bt", "g.bt | g.bt", "(g.i << 2)",
        "(g.b << 2)", "g.v || g.nv", "g.v || g.i", "g.bi - g.ti", "g.r + g.d", "g.i / 2", "-g.i * g.d", "-g.i * g.i % g.d", "g.v + g.c", "g.nv + 'a'", "g.v || 'a' + g.nv", "g.i & 1 + g.bi",

        // Values taken together.
        "ISNULL(g.d, 0)", "ISNULL(g.v, g.nv)", "ISNULL(g.dd, NULL)", "ISNULL(g.dt, '2020-01-01')", "COALESCE(g.i, g.d)", "COALESCE(g.v, g.nv)", "COALESCE(g.v, g.nvm)", "COALESCE(NULL, g.dd)", "COALESCE(g.dd, g.dt)", "COALESCE(g.i, g.f)",
        "CASE WHEN g.i = 1 THEN g.dd END", "CASE WHEN g.i = 1 THEN g.i ELSE g.d END", "CASE g.i WHEN 1 THEN NULL WHEN 2 THEN g.v ELSE g.nv END", "IIF(g.i = 1, g.dt2, g.dt)", "IIF(g.i = 1, NULL, g.g)", "NULLIF(g.d, 0)", "NULLIF(g.dd, g.dt)", "NULLIF(5, g.i)", "NULLIF(300, NULL)", "NULLIF(2147483648, g.i)",
        "CASE WHEN g.i = 1 THEN g.bt ELSE g.i END", "CASE WHEN g.i = 1 THEN g.v ELSE g.i END", "CASE WHEN g.i = 1 THEN g.v ELSE g.dt END", "CASE WHEN g.i = 1 THEN g.b ELSE g.b END", "COALESCE(g.m, g.d)", "COALESCE(g.t, g.v)", "COALESCE(g.x, NULL)",

        // Functions.
        "GETDATE()", "GETUTCDATE()", "CURRENT_TIMESTAMP", "SYSDATETIME()", "SYSUTCDATETIME()", "SYSDATETIMEOFFSET()", "DATETIMEFROMPARTS(2020, 1, 1, 0, 0, 0, 0)", "SMALLDATETIMEFROMPARTS(2020, 1, 1, 0, 0)", "DATETIME2FROMPARTS(2020, 1, 1, 0, 0, 0, 0, 0)",
        "DATETIMEOFFSETFROMPARTS(2020, 1, 1, 0, 0, 0, 0, 0, 0, 0)", "TODATETIMEOFFSET(g.dt2, '+01:00')", "SWITCHOFFSET(g.dto, '+01:00')", "g.dt2 AT TIME ZONE 'UTC'", "EOMONTH(g.dd)", "DATEFROMPARTS(2020, 1, 1)", "TIMEFROMPARTS(1, 0, 0, 0, 0)",
        "DATEDIFF(day, g.dd, g.dt)", "DATEDIFF_BIG(day, g.dd, g.dt)", "DATEPART(year, g.dd)", "YEAR(g.dd)", "MONTH(g.dd)", "DAY(g.dd)", "DATEADD(day, 1, g.dd)", "DATEADD(day, 1, g.dt)", "DATEADD(hour, 1, g.t)", "DATEADD(day, 1, g.dto)", "DATENAME(day, g.dd)",
        "ISDATE(g.v)", "ISNUMERIC(g.v)", "ASCII(g.v)", "UNICODE(g.nv)", "DIFFERENCE(g.v, g.v)", "CHECKSUM(g.i)", "OBJECT_ID(N'dbo.g')", "ERROR_NUMBER()", "ERROR_SEVERITY()", "ERROR_STATE()", "ERROR_LINE()", "ERROR_PROCEDURE()", "ERROR_MESSAGE()", "ROWCOUNT_BIG()",
        "SCOPE_IDENTITY()", "IDENT_CURRENT(N'dbo.g')", "@@ROWCOUNT", "@@ERROR", "@@TRANCOUNT", "@@FETCH_STATUS", "@@NESTLEVEL", "@@PROCID", "@@IDENTITY", "PI()", "RAND()", "SQRT(g.i)", "SQUARE(g.i)", "EXP(g.i)", "LOG(g.i)", "LOG10(g.i)", "NEWID()", "DB_NAME()", "OBJECT_NAME(1)", "SCHEMA_NAME()", "USER_NAME()",
        "SUSER_SNAME()", "HOST_NAME()", "APP_NAME()", "ORIGINAL_LOGIN()", "CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "USER", "QUOTENAME(g.v)", "FORMAT(g.i, N'0')", "NCHAR(65)", "CHAR(65)", "STR(g.f)", "SPACE(3)", "HASHBYTES('SHA2_256', g.v)", "SERVERPROPERTY('Edition')", "SESSION_CONTEXT(N'a')",
        "UPPER(g.v)", "LOWER(g.nv)", "LTRIM(g.v)", "RTRIM(g.nv)", "REVERSE(g.v)", "SUBSTRING(g.v, 1, 2)", "SUBSTRING(g.nv, 1, 2)", "LEFT(g.v, 2)", "RIGHT(g.nv, 2)", "UPPER(g.c)", "ABS(g.d)", "ABS(g.i)", "ABS(g.m)", "CEILING(g.d)", "FLOOR(g.f)", "ROUND(g.d, 1)", "ROUND(g.r, 1)",
        "dbo.rate(1)",

        // XML's methods.
        "(g.x).exist('/a')", "(g.x).query('/a')", "(g.x).value('(/a)[1]', 'int')", "(g.x).value('(/a)[1]', 'date')", "(g.x).value('(/a)[1]', 'varchar(20)')", "(g.x).value('(/a)[1]', 'nvarchar(max)')", "(g.x).value('(/a)[1]', 'varbinary(8)')",
        "(g.x).value('(/a)[1]', 'decimal(9,2)')", "(g.x).value('(/a)[1]', 'datetime')", "(g.x).value('(/a)[1]', 'uniqueidentifier')", "(SELECT e.a FROM (SELECT (h.x).value('(/a)[1]', 'time(3)') AS a FROM dbo.g AS h) AS e)",

        // Aggregates and window functions, in a query of their own.
        "(SELECT COUNT(*) FROM dbo.g)", "(SELECT COUNT_BIG(*) FROM dbo.g)", "(SELECT SUM(h.i) FROM dbo.g AS h)", "(SELECT AVG(h.d) FROM dbo.g AS h)", "(SELECT SUM(h.f) FROM dbo.g AS h)", "(SELECT MAX(h.dd) FROM dbo.g AS h)", "(SELECT MIN(h.v) FROM dbo.g AS h)", "(SELECT MAX(h.g) FROM dbo.g AS h)",
        "(SELECT TOP 1 ROW_NUMBER() OVER (ORDER BY h.i) FROM dbo.g AS h)", "(SELECT TOP 1 LAG(h.dd) OVER (ORDER BY h.i) FROM dbo.g AS h)", "(SELECT TOP 1 FIRST_VALUE(h.v) OVER (ORDER BY h.i) FROM dbo.g AS h)", "(SELECT TOP 1 SUM(h.m) OVER (ORDER BY h.i) FROM dbo.g AS h)", "(SELECT TOP 1 MAX(h.dt) OVER (PARTITION BY h.i) FROM dbo.g AS h)",

        // Columns of other sources.
        "(SELECT w.amount FROM dbo.w AS w)", "(SELECT w.due FROM dbo.w AS w)", "(SELECT w.label FROM dbo.w AS w)", "(SELECT w.at FROM dbo.w AS w)", "(SELECT ww.due FROM dbo.ww AS ww)", "(SELECT ww.x FROM dbo.ww AS ww)",
        "(SELECT l.due FROM dbo.lines('2020-01-01') AS l)", "(SELECT l.dd FROM dbo.filled() AS l)", "(SELECT e.a FROM (SELECT h.dd AS a FROM dbo.g AS h) AS e)", "(SELECT e.a FROM (VALUES (g.i), (g.d)) AS e (a))", "(SELECT e.b FROM (VALUES (1, g.dd), (2, g.dd)) AS e (a, b))",
        "(SELECT e.a FROM (SELECT h.v FROM dbo.g AS h UNION ALL SELECT h.nv FROM dbo.g AS h) AS e (a))", "(SELECT e.a FROM (SELECT h.dd AS a FROM dbo.g AS h UNION SELECT h.dt FROM dbo.g AS h) AS e)", "(SELECT e.a FROM (SELECT h.d + h.i AS a FROM dbo.g AS h) AS e)", "(SELECT e.dd FROM (SELECT h.* FROM dbo.g AS h) AS e)",
    ];

    /// <summary>
    /// What the server refuses and haruspex says nothing of: a function whose body holds statements never counts as surely created (docs/decisions/0260).
    /// </summary>
    private static readonly string[] Unsaid =
    [
        "dbo.rate(1) = p.dd", "dbo.rate(1) = p.x", "dbo.rate(1) % p.v",
        "(SELECT l.dd FROM dbo.filled() AS l) - p.rv", "(SELECT l.dd FROM dbo.filled() AS l) = p.x", "(SELECT l.dd FROM dbo.filled() AS l) % p.v",
    ];

    /// <summary>Sources whose column <c>n</c> is only NULL, and is the NULL literal to what reads it.</summary>
    private static readonly string[] Nulls =
    [
        "(SELECT NULL AS n) AS e", "(SELECT (NULL) AS n) AS e", "(SELECT -NULL AS n) AS e", "(SELECT -(+NULL) AS n) AS e", "(SELECT ~NULL AS n) AS e", "(SELECT NULL + NULL AS n) AS e", "(SELECT NULL * -NULL AS n) AS e", "(SELECT -NULL + NULL AS n) AS e",
        "(SELECT NULL || NULL AS n) AS e", "(SELECT ISNULL(NULL, NULL) AS n) AS e", "(SELECT CHOOSE(1, NULL, NULL) AS n) AS e", "(SELECT GREATEST(NULL, NULL) AS n) AS e", "(SELECT LEAST(NULL, NULL) AS n) AS e",

        // Over another such column.
        "(SELECT d.n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT d.* FROM (SELECT NULL AS n) AS d) AS e", "(SELECT ~d.n AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT d.n - d.n AS n FROM (SELECT NULL AS n) AS d) AS e",
        "(SELECT ISNULL(d.n, NULL) AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT COALESCE(d.n, NULL) AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT COALESCE(d.n, d.n + d.n) AS n FROM (SELECT NULL AS n) AS d) AS e",
        "(SELECT NULLIF(d.n, 1) AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT NULLIF(+d.n, 'a') AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT CASE WHEN 1 = 1 THEN d.n END AS n FROM (SELECT NULL AS n) AS d) AS e",
        "(SELECT CASE 1 WHEN 1 THEN NULL ELSE d.n END AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT IIF(1 = 1, d.n, NULL) AS n FROM (SELECT NULL AS n) AS d) AS e",
        "(SELECT TOP (1) NULL AS n FROM dbo.g) AS e", "(SELECT DISTINCT NULL AS n FROM dbo.g) AS e", "(SELECT d.n FROM (SELECT NULL AS n) AS d GROUP BY ROLLUP (d.n)) AS e", "(SELECT d.n FROM dbo.g AS h LEFT JOIN (SELECT NULL AS n) AS d ON 1 = 0) AS e",
        "(SELECT d.n FROM dbo.g AS h OUTER APPLY (SELECT NULL AS n WHERE h.i = 1) AS d) AS e",

        // Set operations, VALUES, PIVOT and UNPIVOT.
        "(SELECT NULL AS n UNION ALL SELECT NULL) AS e", "(SELECT NULL AS n UNION SELECT -NULL) AS e", "(SELECT NULL AS n EXCEPT SELECT NULL) AS e", "(SELECT NULL AS n INTERSECT (SELECT NULL UNION ALL SELECT NULL)) AS e",
        "(VALUES (NULL)) AS e (n)", "(VALUES (NULL), (NULL + NULL)) AS e (n)",
        "(SELECT NULL AS n, i, bi FROM dbo.g) AS s PIVOT (MAX(bi) FOR i IN ([1], [2])) AS e", "(SELECT NULL AS n, i, twice FROM dbo.g) AS s UNPIVOT (val FOR col IN (i, twice)) AS e", "(SELECT NULL AS a, NULL AS b) AS s UNPIVOT (n FOR col IN (a, b)) AS e",
    ];

    /// <summary>Sources whose column <c>n</c> is NULL in every row and has a type all the same, an <c>int</c> where none is written.</summary>
    private static readonly string[] TypedNulls =
    [
        "dbo.hole AS e", "dbo.gap() AS e", "(SELECT (SELECT NULL) AS n) AS e", "(SELECT -d.n AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT -(d.n) AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT -(NULL + NULL) AS n) AS e", "(SELECT -ISNULL(NULL, NULL) AS n) AS e",
        "(SELECT -NULL * NULL AS n) AS e", "(SELECT ~(-d.n) AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT CAST(NULL AS date) AS n) AS e", "(SELECT ISNULL(NULL, d.n) AS n FROM (SELECT CAST(NULL AS date) AS n) AS d) AS e",
        "(SELECT COALESCE(d.n, 5) AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT COALESCE(d.n, 'a') AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT NULLIF(5, d.n) AS n FROM (SELECT NULL AS n) AS d) AS e", "(SELECT UPPER(NULL) AS n) AS e", "(SELECT ABS(NULL) AS n) AS e", "(SELECT CONCAT(NULL, NULL) AS n) AS e",
        "(SELECT NULL AS n UNION ALL SELECT CAST(NULL AS date)) AS e", "(SELECT CAST(NULL AS date) AS n EXCEPT SELECT NULL) AS e", "(SELECT NULL AS n UNION ALL SELECT 'a' UNION ALL SELECT NULL) AS e", "(VALUES (NULL), (CAST(NULL AS date))) AS e (n)",
    ];

    /// <summary>What is done with a value, {0}, of a source, {1}, which the server checks by its type.</summary>
    private static readonly string[] Uses =
    [
        "SELECT {0} & 1.5 AS z FROM {1}", "SELECT {0} & {0} AS z FROM {1}", "SELECT {0} + p.dd AS z FROM {1} CROSS JOIN dbo.probe AS p", "SELECT {0} + p.dt AS z FROM {1} CROSS JOIN dbo.probe AS p", "SELECT {0} % p.v AS z FROM {1} CROSS JOIN dbo.probe AS p", "SELECT {0} || p.x AS z FROM {1} CROSS JOIN dbo.probe AS p",
        "SELECT 5 AS z FROM {1} CROSS JOIN dbo.probe AS p WHERE {0} = p.dd", "SELECT 5 AS z FROM {1} CROSS JOIN dbo.probe AS p WHERE {0} = p.x", "SELECT 5 AS z FROM {1} CROSS JOIN dbo.probe AS p WHERE p.dd BETWEEN {0} AND {0}", "SELECT 5 AS z FROM {1} CROSS JOIN dbo.probe AS p WHERE {0} IN (p.dd, NULL)", "SELECT 5 AS z FROM {1} CROSS JOIN dbo.probe AS p WHERE {0} LIKE p.v",
        "SELECT CAST({0} AS date) AS z FROM {1}", "SELECT CAST({0} AS xml) AS z FROM {1}", "SELECT CONVERT(uniqueidentifier, {0}) AS z FROM {1}", "SELECT ISNULL({0}, p.dd) AS z FROM {1} CROSS JOIN dbo.probe AS p", "SELECT COALESCE({0}, p.x) AS z FROM {1} CROSS JOIN dbo.probe AS p", "SELECT IIF(1 = 1, {0}, p.dd) AS z FROM {1} CROSS JOIN dbo.probe AS p",
        "INSERT INTO dbo.probe (dd) SELECT {0} FROM {1}", "INSERT INTO dbo.probe (x) SELECT {0} FROM {1}", "UPDATE p SET dd = {0} FROM dbo.probe AS p CROSS JOIN {1}", "SELECT {0} AS z FROM {1} UNION ALL SELECT p.dd FROM dbo.probe AS p", "SELECT {0} AS z FROM {1} ORDER BY {0}", "SELECT COUNT(*) AS z FROM {1} GROUP BY {0}", "SELECT DATEADD(day, 1, {0}) AS z FROM {1}",
    ];

    private static readonly string[] Signs = ["-", "~", "+"];

    private static readonly string[] Symbols = ["+", "-", "*", "/", "%", "&", "|", "^", "<<", ">>", "||"];

    [Fact]
    public async Task Operators_without_parentheses_are_checked_as_the_server_groups_them()
    {
        string[] values = ["g.i", "g.v", "g.b", "g.dt", "g.d"];
        List<string> statements =
        [
            .. from one in Symbols
               from two in Symbols
               from a in values
               from b in values
               from c in values
               select $"SELECT {a} {one} {b} {two} {c} AS z FROM dbo.g AS g",
            .. from sign in Signs
               from one in Symbols
               from a in values
               from b in values
               select $"SELECT {sign}{a} {one} {b} AS z FROM dbo.g AS g",
        ];

        // Nothing is said over a string or binary value beside another type, whose result isn't modelled.
        await CompareAsync(statements, s => s.Contains("g.v ", StringComparison.Ordinal) || s.Contains("g.b ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_form_of_operand_is_checked_as_the_type_haruspex_takes_it_for()
    {
        List<string> statements = [.. Operands.SelectMany(o => Probes.Select(p => Statement(p, string.Format(CultureInfo.InvariantCulture, p, o))))];
        await CompareAsync(statements, unsaid: [.. Unsaid.Select(p => Statement(p, p))]);

        static string Statement(string form, string probe) => form.Contains('=', StringComparison.Ordinal) || form.Contains("LIKE", StringComparison.Ordinal)
            ? $"SELECT 5 AS z FROM dbo.g AS g CROSS JOIN dbo.probe AS p WHERE {probe}"
            : $"SELECT {probe} AS z FROM dbo.g AS g CROSS JOIN dbo.probe AS p";
    }

    [Fact]
    public async Task A_minus_before_a_literal_a_bit_s_least_and_a_branch_of_unknown_type_are_named_as_the_server_does()
    {
        string[] signs = ["-'x'", "-N'x'", "-0x01", "-('x')", "-(('x'))", "- -'x'", "-'x' * 2", "-'x' + 2", "2 * -'x'", "~'x'", "~0x01", "-g.v", "-UPPER('x')", "-('x' + 'y')", "-CAST('x' AS varchar(5))", "-COALESCE(g.v, 'a')"];

        // MIN and MAX refuse a bit themselves, which isn't looked for, so nothing is said of an operator over one.
        string[] bits = ["MAX(g.bt) OVER () + NULL", "MIN(g.bt) OVER () & 1.5", "(SELECT MAX(h.bt) FROM dbo.g AS h) & 1.5", "FIRST_VALUE(g.bt) OVER (ORDER BY g.i) + NULL"];

        // LEN's type isn't followed, and is what makes the whole an int, which the server takes.
        string[] branches = ["CASE WHEN g.i = 1 THEN LEN(g.v) ELSE 'a' END & 'b'", "COALESCE(LEN(g.v), 'a') & 'b'", "IIF(g.i = 1, LEN(g.v), 'a') & 'b'", "CASE WHEN g.i = 1 THEN 'c' ELSE 'a' END & 'b'"];
        await CompareAsync([.. signs.Concat(bits).Concat(branches).Select(e => $"SELECT {e} AS z FROM dbo.g AS g")], s => s.Contains("MAX(", StringComparison.Ordinal) || s.Contains("MIN(", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task The_least_int_is_an_int_only_where_the_signs_before_it_make_it_negative(int level)
    {
        string[] numbers =
        [
            "-2147483648", "- 2147483648", "-/* a */2147483648", "-(2147483648)", "-((2147483648))", "(-2147483648)", "-(-2147483648)", "- -2147483648", "-(-(-2147483648))", "- - -2147483648", "2147483648", "+2147483648", "-+2147483648", "+-2147483648", "-(+2147483648)", "+(-2147483648)",
            "-02147483648", "-2147483648.0", "-2147483648.", "-2147483649", "-2147483647", "-(2147483648 + 0)", "-2147483648 + 0", "-2147483648 % 7", "-2147483648 / 7", "(-2147483648) / 7", "7 / -2147483648", "ISNULL(-2147483648, 1)", "COALESCE(-2147483648, 1)", "IIF(1 = 1, -2147483648, 2)",
            "NULLIF(-2147483648, 1)", "-NULLIF(2147483648, 1)", "-ISNULL(2147483648, 1)", "(SELECT -2147483648)", "-(SELECT 2147483648)",
        ];
        string[] uses = ["SELECT ~({0}) AS z;", "SELECT ({0}) & 1 AS z;", "SELECT 1 | ({0}) AS z;", "SELECT 1 AS z WHERE ~({0}) = 1;"];
        string[] bare = ["SELECT ~-2147483648 AS z;", "SELECT ~2147483648 AS z;", "SELECT -2147483648 & 1 AS z;", "SELECT 2147483648 & 1 AS z;", "SELECT 1 ^ -2147483648 AS z;", "SELECT -2147483648 ^ -2147483648 AS z;"];
        await RefusedModules.Compared(server, "CREATE TABLE dbo.g (i int);", [.. numbers.SelectMany(n => uses.Select(u => string.Format(CultureInfo.InvariantCulture, u, n))), .. bare], level, 60);
    }

    [Fact]
    public async Task A_column_that_is_only_null_is_the_null_literal_to_what_reads_it_unless_something_gives_it_a_type()
    {
        List<string> statements = [.. Nulls.Concat(TypedNulls).SelectMany(f => Uses.Select(u => Over(u, f)))];

        // A CTE's too, but a recursive one's has its anchor's type.
        string[] ctes = ["WITH e AS (SELECT NULL AS n)", "WITH e (n) AS (SELECT NULL UNION ALL SELECT NULL)", "WITH d AS (SELECT NULL AS n), e AS (SELECT n FROM d)", "WITH e AS (SELECT NULL AS n, 1 AS i UNION ALL SELECT e.n, e.i + 1 FROM e WHERE e.i < 3)"];
        statements.AddRange(ctes.SelectMany(c => Uses.Select(u => $"{c} {Over(u, "e")}")));

        // Nothing is said over a PIVOT or an UNPIVOT, nor of what CONCAT gives.
        await CompareAsync(statements, s => s.Contains("PIVOT", StringComparison.Ordinal) || s.Contains("CONCAT(", StringComparison.Ordinal));

        static string Over(string use, string from) => string.Format(CultureInfo.InvariantCulture, use, "e.n", from);
    }

    /// <summary>Holds that haruspex warns of the statements the server refuses and no others, each with the server's error.</summary>
    /// <param name="statements">The statements.</param>
    /// <param name="silent">The statements of which haruspex may say nothing, though the server refuses them; none when null.</param>
    /// <param name="unsaid">The statements of which haruspex says nothing and which the server refuses; none when null.</param>
    private async Task CompareAsync(List<string> statements, Func<string, bool>? silent = null, HashSet<string>? unsaid = null)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Batches().Split(Tables).Where(b => !string.IsNullOrWhiteSpace(b)))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        // 2022 refuses || where it reads it, whatever is on either side.
        var lacking = statements.Where(s => !server.HasAllIn(s)).ToList();
        Assert.DoesNotContain(null, await RefusedModules.OnlyErrors(session, [.. lacking.Select(s => $"CREATE PROCEDURE dbo.lacking AS {s};")], token));
        statements = [.. statements.Except(lacking)];
        unsaid?.ExceptWith(lacking);
        var errors = await RefusedStatements.OfAsync(session, statements);
        var warned = Warned(statements);

        var differences = unsaid?.Except(statements).Select(s => $"{s}: listed as unsaid, and not tried").ToList() ?? [];
        for (var i = 0; i < statements.Count; i++)
        {
            var expected = errors[i]?.ToString(CultureInfo.InvariantCulture);
            var said = warned.GetValueOrDefault(i);
            if (unsaid?.Contains(statements[i]) == true)
            {
                if (said is not null || expected is null)
                    differences.Add($"{statements[i]}: listed as unsaid, haruspex {said ?? "says nothing"}, SQL Server {expected ?? "takes it"}");
                continue;
            }

            if (said is null && silent?.Invoke(statements[i]) == true)
                continue;
            if (said != expected && !(said == "257 or 260" && expected is "257" or "260"))
                differences.Add($"{statements[i]}: haruspex {said ?? "says nothing"}, SQL Server {expected ?? "takes it"}");
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {statements.Count} differ:\n" + string.Join("\n", differences));
    }

    /// <summary>The error haruspex warns that each statement refuses a procedure of its own with, by the statement's place.</summary>
    private Dictionary<int, string> Warned(List<string> statements)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-operands-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), Tables);
            File.WriteAllText(Path.Join(dir.FullName, "many.sql"), string.Join("\nGO\n", statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s};"))));
            File.WriteAllText(Path.Join(dir.FullName, "one.sql"), "CREATE PROCEDURE dbo.one AS SELECT 1 AS one;");
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: 170);
            Assert.Empty(project.Diagnostics);
            var outcome = project.Infer(project.Select([ObjectPattern.Parse("dbo.one")]).Procedures);
            return outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject).Select(d => Warning().Match(d.Message))
                .ToDictionary(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m => m.Groups[2].Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [GeneratedRegex(@"^GO\r?$", RegexOptions.Multiline)]
    private static partial Regex Batches();

    [GeneratedRegex(@"^dbo\.p(\d+): .*\(error ([^)]*)\), so ")]
    private static partial Regex Warning();
}

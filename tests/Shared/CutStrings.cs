using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.TestSupport;

/// <summary>
/// Strings a function cuts, or changes, by characters, whose length SQL Server makes from the widest character of the string's
/// collation: what the unit tests say haruspex claims, and what the differential tests check against the server.
/// </summary>
internal static class CutStrings
{
    /// <summary><c>c1</c> and <c>doc</c> are of a collation of their own, whose characters are one byte or unit wide, and
    /// <c>n8</c> is of a UTF-8 one.</summary>
    public const string Tables = """
        CREATE TABLE dbo.crate (
            i int NOT NULL, v varchar(10) NOT NULL, n nvarchar(10) NOT NULL, c char(10) NOT NULL, b varbinary(10) NOT NULL, d date NOT NULL,
            wide varchar(5000) NOT NULL, far nvarchar(4000) NOT NULL, c1 varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL,
            doc nvarchar(40) COLLATE Latin1_General_100_CI_AS NOT NULL, n8 nvarchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NOT NULL,
            made AS (c1 + 'a'));
        """;

    public const string Row = "INSERT dbo.crate VALUES (7, 'abcdefghij', N'abcdefghij', 'abcdefghij', 0x61626364656667, '2026-12-24', 'abc', N'abc', 'abcdefghij', N'{\"a\":\"abcdefghij\"}', N'abcdefghij');";

    /// <summary>The objects the forms read, each a batch.</summary>
    public static readonly IReadOnlyList<string> Objects =
    [
        "CREATE VIEW dbo.crates AS SELECT c.v, c.c1, c.v + 'a' AS longer FROM dbo.crate AS c;",
        "CREATE FUNCTION dbo.crate_rows() RETURNS TABLE AS RETURN (SELECT c.v FROM dbo.crate AS c);",
        "CREATE FUNCTION dbo.crate_table() RETURNS @t TABLE (v varchar(10)) AS BEGIN INSERT @t SELECT c.v FROM dbo.crate AS c; RETURN END;",
        "CREATE FUNCTION dbo.crate_text(@s varchar(10)) RETURNS varchar(10) AS BEGIN RETURN @s END;",
    ];

    /// <summary>Each form: what its query is preceded by, the string, and what it is read from.</summary>
    /// <param name="Before">Statements before the <c>SELECT</c>, or its <c>WITH</c>.</param>
    /// <param name="String">The expression.</param>
    /// <param name="From">The <c>FROM</c>, with whatever follows it.</param>
    internal sealed record Form(string Before, string String, string From)
    {
        /// <summary>The procedure's body, whose one column is <c>x</c>.</summary>
        public string Body(string into = "") => $"{Before} SELECT {String} AS x {into} {From}";
    }

    private const string From = "FROM dbo.crate AS c";

    private static Form Of(string expression) => new("", expression, From);

    public static readonly IReadOnlyDictionary<string, Form> Forms = new Dictionary<string, Form>
    {
        // Each function.
        ["left"] = Of("LEFT(c.v, 3)"),
        ["left_one"] = Of("LEFT(c.v, 1)"),
        ["left_none"] = Of("LEFT(c.v, 0)"),
        ["left_all"] = Of("LEFT(c.v, 10)"),
        ["left_past"] = Of("LEFT(c.v, 50)"),
        ["left_by_column"] = Of("LEFT(c.v, c.i)"),
        ["left_national"] = Of("LEFT(c.n, 3)"),
        ["left_fixed"] = Of("LEFT(c.c, 3)"),
        ["left_binary"] = Of("LEFT(c.b, 3)"),
        ["left_wide"] = Of("LEFT(c.wide, 1500)"),
        ["left_far"] = Of("LEFT(c.far, 1500)"),
        ["right"] = Of("RIGHT(c.v, 3)"),
        ["right_national"] = Of("RIGHT(c.n, 3)"),
        ["substring"] = Of("SUBSTRING(c.v, 2, 3)"),
        ["substring_national"] = Of("SUBSTRING(c.n, 2, 3)"),
        ["substring_binary"] = Of("SUBSTRING(c.b, 2, 3)"),
        ["upper"] = Of("UPPER(c.v)"),
        ["upper_fixed"] = Of("UPPER(c.c)"),
        ["upper_national"] = Of("UPPER(c.n)"),
        ["upper_wide"] = Of("UPPER(c.wide)"),
        ["lower"] = Of("LOWER(c.v)"),
        ["stuff"] = Of("STUFF(c.v, 2, 3, 'xy')"),
        ["stuff_nothing"] = Of("STUFF(c.v, 2, 0, 'xy')"),
        ["stuff_at_end"] = Of("STUFF(c.v, 10, 1, 'xy')"),
        ["stuff_most"] = Of("STUFF(c.v, 1, 10, 'xy')"),
        ["stuff_national"] = Of("STUFF(c.n, 2, 8, N'xy')"),
        ["stuff_national_by_replacement"] = Of("STUFF(c.v, 2, 8, N'xy')"),
        ["stuff_rest"] = Of("STUFF(c.v, 5, 2147483647, 'xy')"),
        ["stuff_national_most_counted"] = Of("STUFF(c.n, 5, 1073741823, N'xy')"),
        ["stuff_wide"] = Of("STUFF(c.wide, 1000, 4500, 'xy')"),
        ["nested"] = Of("LEFT(UPPER(c.v), 3)"),

        // Each kind of string.
        ["literal"] = Of("LEFT('abcdefghij', 3)"),
        ["variable"] = new("DECLARE @p varchar(10) = 'abcdefghij';", "LEFT(@p, 3)", ""),
        ["sum"] = Of("LEFT(c.v + 'a', 3)"),
        ["cast_number"] = Of("LEFT(CAST(c.i AS varchar(10)), 3)"),
        ["cast_national"] = Of("LEFT(CAST(c.v AS nvarchar(10)), 3)"),
        ["is_null"] = Of("LEFT(ISNULL(c.v, 'q'), 3)"),
        ["case_when"] = Of("LEFT(CASE WHEN c.i = 7 THEN c.v ELSE 'q' END, 3)"),
        ["month_name"] = Of("LEFT(DATENAME(month, c.d), 3)"),
        ["database_name"] = Of("LEFT(DB_NAME(), 3)"),
        ["lag"] = Of("LEFT(LAG(c.v) OVER (ORDER BY c.i), 3)"),
        ["lead_own_collation"] = Of("LEFT(LEAD(c.c1, 1, 'q') OVER (ORDER BY c.i), 3)"),
        ["lag_of_cut"] = Of("LAG(LEFT(c.v, 3), 1, 'q') OVER (ORDER BY c.i)"),
        ["called"] = Of("LEFT(dbo.crate_text(c.v), 3)"),
        ["parenthesised"] = Of("(LEFT((c.v), 3))"),
        ["counted"] = new("", "LEFT(CAST(COUNT(*) AS varchar(10)), 3)", From),
        ["distinct"] = new("", "LEFT(c.v, 3)", From + " GROUP BY c.v ORDER BY c.v"),

        // Another collation than the database's.
        ["own_collation"] = Of("LEFT(c.c1, 3)"),
        ["collated"] = Of("LEFT(c.v COLLATE Latin1_General_100_CI_AS, 3)"),
        ["collated_utf8"] = Of("LEFT(c.v COLLATE Latin1_General_100_CI_AS_SC_UTF8, 3)"),
        ["collated_japanese"] = Of("LEFT(c.v COLLATE Japanese_CI_AS, 3)"),
        ["collated_supplementary"] = Of("LEFT(c.n COLLATE Latin1_General_100_CI_AS_SC, 3)"),
        ["collated_140"] = Of("LEFT(c.n COLLATE Japanese_XJIS_140_CI_AS, 3)"),
        ["collated_default"] = Of("LEFT(c.c1 COLLATE DATABASE_DEFAULT, 3)"),
        ["cut_then_collated"] = Of("LEFT(c.v, 3) COLLATE Latin1_General_100_CI_AS"),

        // SQL Server ignores a COLLATE over a national string that changes only whether its collation is a UTF-8 one, and a varchar
        // made of the string shows which it has.
        ["national_collated"] = new("", "LEFT(CAST(q.z AS varchar(10)), 3)", "FROM (SELECT c.n8 COLLATE Latin1_General_100_CI_AS_SC AS z FROM dbo.crate AS c) AS q"),
        ["national_collated_twice"] = new("", "LEFT(CAST(q.z AS varchar(10)), 3)", "FROM (SELECT (c.n8 COLLATE Greek_CI_AS) COLLATE Latin1_General_100_CI_AS_SC AS z FROM dbo.crate AS c) AS q"),
        ["bytes_collated"] = new("", "LEFT(CAST(q.z AS varchar(10)), 3)", "FROM (SELECT c.v COLLATE Latin1_General_100_CI_AS_SC AS z FROM dbo.crate AS c) AS q"),
        ["json_document_collated"] = new("", "LEFT(q.a, 3)", "FROM OPENJSON(N'{\"a\":\"abcdef\"}' COLLATE Latin1_General_100_CI_AS_SC) WITH (a varchar(10)) AS q"),
        ["json_document_collated_utf8"] = new("", "LEFT(q.a, 3)", "FROM OPENJSON(N'{\"a\":\"abcdef\"}' COLLATE Latin1_General_100_CI_AS_SC_UTF8) WITH (a varchar(10)) AS q"),
        ["json_national_collate"] = new("", "LEFT(CAST(q.a AS varchar(10)), 3)", "FROM OPENJSON(N'{\"a\":\"abcdef\"}') WITH (a nvarchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8) AS q"),

        // Through a relation.
        ["derived"] = new("", "LEFT(q.v, 3)", "FROM (SELECT c.v FROM dbo.crate AS c) AS q"),
        ["derived_own_collation"] = new("", "LEFT(q.c1, 3)", "FROM (SELECT c.c1 FROM dbo.crate AS c) AS q"),
        ["derived_star"] = new("", "LEFT(q.c1, 3)", "FROM (SELECT * FROM dbo.crate) AS q"),
        ["cte"] = new("WITH q AS (SELECT c.v FROM dbo.crate AS c)", "LEFT(q.v, 3)", "FROM q"),
        ["recursive"] = new("WITH q AS (SELECT c.c1, 1 AS k FROM dbo.crate AS c UNION ALL SELECT q.c1, q.k + 1 FROM q WHERE q.k < 3)", "LEFT(q.c1, 3)", "FROM q"),
        ["united"] = new("", "LEFT(q.v, 3)", "FROM (SELECT c.v FROM dbo.crate AS c UNION ALL SELECT 'abc') AS q"),
        ["view"] = new("", "LEFT(q.v, 3)", "FROM dbo.crates AS q"),
        ["view_own_collation"] = new("", "LEFT(q.c1, 3)", "FROM dbo.crates AS q"),
        ["view_sum"] = new("", "LEFT(q.longer, 3)", "FROM dbo.crates AS q"),
        ["inline_function"] = new("", "LEFT(q.v, 3)", "FROM dbo.crate_rows() AS q"),
        ["table_function"] = new("", "LEFT(q.v, 3)", "FROM dbo.crate_table() AS q"),
        ["values_list"] = new("", "LEFT(q.v, 3)", "FROM (VALUES ('abcdefghij'), ('b')) AS q(v)"),
        ["split"] = new("", "LEFT(q.value, 3)", "FROM dbo.crate AS c CROSS APPLY STRING_SPLIT(c.v, ',') AS q"),
        ["split_own_collation"] = new("", "LEFT(q.value, 3)", "FROM dbo.crate AS c CROSS APPLY STRING_SPLIT(c.c1, ',') AS q"),
        ["json_key"] = new("", "LEFT(q.[key], 3)", "FROM OPENJSON(N'{\"abcdef\":1}') AS q"),
        ["json_with"] = new("", "LEFT(q.a, 3)", "FROM OPENJSON(N'{\"a\":\"abcdef\"}') WITH (a varchar(10)) AS q"),
        ["json_with_own_document"] = new("", "LEFT(q.a, 3)", "FROM dbo.crate AS c CROSS APPLY OPENJSON(c.doc) WITH (a varchar(10)) AS q"),
        ["json_with_collated_document"] = new("", "LEFT(q.a, 3)", "FROM OPENJSON(N'{\"a\":\"abcdef\"}' COLLATE Latin1_General_100_CI_AS) WITH (a varchar(10)) AS q"),
        ["json_with_document_or_literal"] = new("", "LEFT(q.a, 3)", "FROM dbo.crate AS c CROSS APPLY OPENJSON(ISNULL(c.doc, N'{}')) WITH (a varchar(10)) AS q"),
        ["json_with_built_document"] = new("", "LEFT(q.a, 3)", "FROM dbo.crate AS c CROSS APPLY OPENJSON((SELECT c.v AS a FOR JSON PATH)) WITH (a varchar(10)) AS q"),
        ["json_with_json_document"] = new("", "LEFT(q.a, 3)", "FROM dbo.crate AS c CROSS APPLY OPENJSON(CAST(c.doc AS json)) WITH (a varchar(10)) AS q"),
        ["json_with_collate"] = new("", "LEFT(q.a, 3)", "FROM OPENJSON(N'{\"a\":\"abcdef\"}') WITH (a varchar(10) COLLATE Latin1_General_100_CI_AS) AS q"),
        ["json_with_collate_utf8"] = new("", "LEFT(q.a, 3)", "FROM dbo.crate AS c CROSS APPLY OPENJSON(c.doc) WITH (a varchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8) AS q"),
        ["json_with_collate_default"] = new("", "LEFT(q.a, 3)", "FROM dbo.crate AS c CROSS APPLY OPENJSON(c.doc) WITH (a varchar(10) COLLATE DATABASE_DEFAULT) AS q"),
        ["json_value_own_document"] = new("", "LEFT(CAST(q.value AS nvarchar(10)), 3)", "FROM dbo.crate AS c CROSS APPLY OPENJSON(c.doc) AS q"),
        ["unpivoted"] = new("", "LEFT(q.w, 3)", "FROM (SELECT c.c1, c.c1 AS c2 FROM dbo.crate AS c) AS s UNPIVOT (w FOR k IN (c1, c2)) AS q"),
        ["pivoted"] = new("", "LEFT(q.[7], 3)", "FROM (SELECT c.i, c.v FROM dbo.crate AS c) AS s PIVOT (MAX(v) FOR i IN ([7])) AS q"),
        ["table_variable"] = new("DECLARE @t TABLE (v varchar(10)); INSERT @t SELECT c.v FROM dbo.crate AS c;", "LEFT(q.v, 3)", "FROM @t AS q"),
        ["temporary"] = new("CREATE TABLE #t (v varchar(10)); INSERT #t SELECT c.v FROM dbo.crate AS c;", "LEFT(q.v, 3)", "FROM #t AS q"),
        ["temporary_collated_default"] = new("CREATE TABLE #t (v varchar(10) COLLATE DATABASE_DEFAULT); INSERT #t SELECT c.v FROM dbo.crate AS c;", "LEFT(q.v, 3)", "FROM #t AS q"),
        ["selected_into"] = new("SELECT c.v, 'abcdefghij' AS w INTO #t FROM dbo.crate AS c;", "LEFT(q.v, 3)", "FROM #t AS q"),
        ["selected_into_literal"] = new("SELECT c.v, 'abcdefghij' AS w INTO #t FROM dbo.crate AS c;", "LEFT(q.w, 3)", "FROM #t AS q"),
        ["selected_into_own_collation"] = new("SELECT c.c1 INTO #t FROM dbo.crate AS c;", "LEFT(q.c1, 3)", "FROM #t AS q"),
        ["computed"] = Of("LEFT(c.made, 3)"),
        ["temporary_altered"] = new(
            "CREATE TABLE #t (v varchar(10) COLLATE Latin1_General_100_CI_AS); IF DB_NAME() = 'master' ALTER TABLE #t ALTER COLUMN v varchar(10) COLLATE DATABASE_DEFAULT; INSERT #t SELECT c.v FROM dbo.crate AS c;",
            "LEFT(q.v, 3)",
            "FROM #t AS q"),

        ["temporary_replaced"] = new(
            "CREATE TABLE #t (k int, v varchar(10) COLLATE Latin1_General_100_CI_AS); IF DB_NAME() = 'master' BEGIN ALTER TABLE #t DROP COLUMN v; ALTER TABLE #t ADD v varchar(10) COLLATE DATABASE_DEFAULT; END;",
            "LEFT(q.v, 3)",
            "FROM #t AS q"),

        // Two collations in one string: the one a COLLATE names is the string's.
        ["sum_collated"] = Of("LEFT(c.v + c.c1 COLLATE Latin1_General_100_CI_AS, 3)"),
        ["stuff_collated_replacement"] = Of("STUFF(c.v, 2, 3, c.c1 COLLATE Latin1_General_100_CI_AS)"),
        ["united_collated"] = new("", "LEFT(q.v, 3)", "FROM (SELECT c.v FROM dbo.crate AS c UNION ALL SELECT o.c1 COLLATE Latin1_General_100_CI_AS FROM dbo.crate AS o) AS q"),
        ["values_list_collated"] = new("", "LEFT(q.v, 3)", "FROM dbo.crate AS c CROSS APPLY (VALUES (c.v), (c.c1 COLLATE Latin1_General_100_CI_AS)) AS q(v)"),
        ["split_collated"] = new("", "LEFT(q.value, 3)", "FROM dbo.crate AS c CROSS APPLY STRING_SPLIT(c.v, CAST(',' AS varchar(1)) COLLATE Latin1_General_100_CI_AS) AS q"),

        // What a CASE or an IIF tests gives no collation, and a subquery gives its one column's.
        ["tested_exists"] = Of("LEFT(IIF(EXISTS (SELECT 1 FROM dbo.crate AS o), c.v, 'q'), 3)"),
        ["tested_not_exists_national"] = Of("LEFT(IIF(NOT EXISTS (SELECT 1 FROM dbo.crate AS o WHERE o.i = 0), c.n, N'q'), 3)"),
        ["tested_other_collation"] = Of("LEFT(CASE WHEN c.c1 = 'a' THEN c.v ELSE 'q' END, 3)"),
        ["tested_in_subquery"] = Of("LEFT(CASE WHEN 'a' IN (SELECT o.c1 COLLATE Japanese_CI_AS FROM dbo.crate AS o) THEN c.v ELSE 'q' END, 3)"),
        ["tested_simply"] = Of("LEFT(CASE (SELECT MAX(o.c1) FROM dbo.crate AS o) WHEN 'a' THEN c.v ELSE 'q' END, 3)"),
        ["tested_result_own_collation"] = Of("LEFT(IIF(EXISTS (SELECT 1 FROM dbo.crate AS o), c.c1, 'q'), 3)"),
        ["subquery_aggregated"] = Of("LEFT((SELECT STRING_AGG(o.v, ', ') FROM dbo.crate AS o), 3)"),
        ["subquery_aggregated_national"] = Of("LEFT((SELECT STRING_AGG(q.a, N', ') FROM (VALUES (N'abcdef')) AS q(a)), 3)"),
        ["subquery_aggregated_own_collation"] = Of("LEFT((SELECT STRING_AGG(o.c1, ', ') FROM dbo.crate AS o), 3)"),
        ["subquery_in_subquery"] = Of("LEFT((SELECT (SELECT c.c1)), 3)"),
        ["subquery_collated_inside"] = Of("LEFT((SELECT TOP (1) o.v COLLATE Japanese_CI_AS FROM dbo.crate AS o), 3)"),
        ["subquery_collated_outside"] = Of("LEFT((SELECT MAX(o.v) FROM dbo.crate AS o) COLLATE Japanese_CI_AS, 3)"),
        ["subquery_united"] = Of("LEFT((SELECT o.v FROM dbo.crate AS o UNION ALL SELECT 'q' WHERE 1 = 0), 3)"),
        ["subquery_counted"] = Of("LEFT(CAST((SELECT COUNT(*) FROM dbo.crate AS o) AS varchar(10)), 3)"),
        ["subquery_or_literal"] = Of("LEFT(ISNULL((SELECT MAX(o.v) FROM dbo.crate AS o), 'q'), 3)"),
        ["subquery_own_or_literal"] = Of("LEFT(ISNULL((SELECT MAX(o.c1) FROM dbo.crate AS o), 'q'), 3)"),
        ["subquery_own_collation"] = Of("LEFT((SELECT MAX(o.c1) FROM dbo.crate AS o), 3)"),
        ["subquery"] = Of("LEFT((SELECT MAX(o.v) FROM dbo.crate AS o), 3)"),
    };

    /// <summary>A cut of the names <c>UNPIVOT</c> gives, which are <c>nvarchar</c>, and one of a <c>varchar</c> made of them.</summary>
    public static readonly IReadOnlyDictionary<string, Form> OfNames = new Dictionary<string, Form>
    {
        ["names"] = new("", "LEFT(q.k, 3)", "FROM (SELECT c.c1, c.c1 AS c2 FROM dbo.crate AS c) AS s UNPIVOT (w FOR k IN (c1, c2)) AS q"),
        ["names_as_bytes"] = new("", "LEFT(CAST(q.k AS varchar(9)), 3)", "FROM (SELECT c.i AS i1 FROM dbo.crate AS c) AS s UNPIVOT (w FOR k IN (i1)) AS q"),
    };

    /// <summary>What reads a cut string, <c>#</c>, for a value whose type, nullability and claims its length doesn't change.</summary>
    public static readonly IReadOnlyDictionary<string, string> AnyLength = new Dictionary<string, string>
    {
        ["len"] = "LEN(#)",
        ["len_in_brackets"] = "LEN((#))",
        ["datalength"] = "DATALENGTH(#)",
        ["charindex_in"] = "CHARINDEX('a', #)",
        ["charindex_of"] = "CHARINDEX(#, c.v)",
        ["charindex_from"] = "CHARINDEX('a', #, c.i)",
        ["patindex"] = "PATINDEX('%a%', #)",
        ["ascii"] = "ASCII(#)",
        ["unicode"] = "UNICODE(#)",
        ["isdate"] = "ISDATE(#)",
        ["isnumeric"] = "ISNUMERIC(#)",
        ["cast_int"] = "CAST(# AS int)",
        ["convert_bigint"] = "CONVERT(bigint, #)",
        ["try_cast_int"] = "TRY_CAST(# AS int)",
        ["try_convert_date"] = "TRY_CONVERT(date, #)",
        ["try_convert_styled"] = "TRY_CONVERT(datetime2(3), #, 112)",
        ["try_convert_time"] = "TRY_CONVERT(time(2), #)",
        ["try_cast_offset"] = "TRY_CAST(# AS datetimeoffset(7))",
        ["try_cast_bit"] = "TRY_CAST(# AS bit)",
        ["try_cast_money"] = "TRY_CAST(# AS money)",
        ["try_cast_float"] = "TRY_CAST(# AS float)",
        ["cast_decimal"] = "CAST(# AS decimal(9, 1))",
        ["try_cast_decimal"] = "TRY_CAST(# AS decimal(38, 20))",
        ["try_cast_guid"] = "TRY_CAST(# AS uniqueidentifier)",
        ["parse"] = "PARSE(# AS int)",
        ["try_parse"] = "TRY_PARSE(# AS date USING 'en-GB')",
        ["try_parse_decimal"] = "TRY_PARSE(# AS decimal(9, 2))",
        ["added_to"] = "2000 + TRY_CONVERT(int, #)",
        ["null_if_outside"] = "NULLIF(TRY_CONVERT(int, #), 0)",

        // Through what gives a string whose length alone depends on the cut's.
        ["null_if"] = "TRY_CAST(NULLIF(#, '') AS int)",
        ["joined"] = "TRY_CAST('20' + # AS int)",
        ["joined_both"] = "LEN(# + '-' + (#))",
        ["trimmed"] = "TRY_CAST(TRIM(#) AS int)",
        ["trimmed_left"] = "LEN(LTRIM(#))",
        ["trimmed_right"] = "ASCII(RTRIM(#))",
        ["cut_again"] = "TRY_CAST(SUBSTRING(#, 1, 2) AS int)",
        ["changed"] = "CHARINDEX('A', UPPER(#))",

        // A predicate reads the string and gives none of its type.
        ["equal"] = "IIF(# = 'abc', 1, 0)",
        ["like"] = "CASE WHEN # LIKE 'a%' THEN 1 ELSE 0 END",
        ["in"] = "CASE WHEN # IN ('a', 'abc') THEN 1 END",
        ["between"] = "IIF(# BETWEEN 'a' AND 'b', 1, 0)",
        ["is_null"] = "IIF(# IS NULL, 1, 0)",
        ["simple_case"] = "CASE # WHEN 'a' THEN 1 WHEN 'abc' THEN 2 ELSE 3 END",
        ["exists"] = "IIF(EXISTS (SELECT 1 FROM dbo.crate AS o WHERE o.v = #), 1, 0)",
    };

    /// <summary>Strings whose length the collation decides, for <see cref="AnyLength"/>.</summary>
    public static readonly IReadOnlyList<string> Cuts =
    [
        "LEFT(c.v, 3)", "RIGHT(c.n, 2)", "SUBSTRING(c.v, 1, 8)", "STUFF(c.v, 2, 3, 'xy')", "UPPER(c.v)", "LOWER(c.wide)", "SUBSTRING(c.far, 1, 1500)", "LEFT('12', 1)",
        "LEFT(NULLIF(c.v, 'q'), 2)",
    ];

    /// <summary>A form of <see cref="AnyLength"/> that reads one of <see cref="Cuts"/>.</summary>
    public static Form Reading(string reader, string cut) => Of(AnyLength[reader].Replace("#", cut, StringComparison.Ordinal));

    /// <summary>The forms whose collation haruspex doesn't follow, wherever the database's is known: a temporary table's column
    /// is of tempdb's, or of what one of two paths made it, a computed column's isn't read, and what is made of two strings, or of STRING_SPLIT's two, may have either's.</summary>
    public static readonly IReadOnlySet<string> NotFollowed = new HashSet<string>
    {
        "temporary", "temporary_altered", "temporary_replaced", "computed", "tested_result_own_collation", "subquery_own_collation", "subquery_aggregated_own_collation", "subquery_own_or_literal", "split_own_collation", "split_collated", "sum_collated",
        "stuff_collated_replacement", "united_collated", "values_list_collated", "json_with_document_or_literal", "json_with_built_document",
        "json_with_json_document", "json_value_own_document",
    };

    /// <summary>The forms whose collation haruspex follows only where the database's is as wide.</summary>
    public static readonly IReadOnlySet<string> SometimesFollowed = new HashSet<string>
    {
        "national_collated", "national_collated_twice", "bytes_collated", "json_document_collated", "json_document_collated_utf8", "json_national_collate",
        "lead_own_collation",
    };

    /// <summary>The forms that are unknown where the collation is, since they read a string whose own length it decides.</summary>
    public static readonly IReadOnlySet<string> CutTwice = new HashSet<string> { "nested", "lag_of_cut" };

    /// <summary>What haruspex claims of a procedure of <paramref name="body"/> in a database of <paramref name="collation"/>,
    /// or of one not known.</summary>
    /// <param name="body">The procedure's body.</param>
    /// <param name="collation">The database's collation, or null.</param>
    /// <param name="more">More of the script, after the procedure.</param>
    /// <param name="catalog">The collation its names are compared by, or null where nothing says.</param>
    public static IrDocument Infer(string body, string? collation, string more = "", string? catalog = null)
    {
        using var dir = new TempDirectory();
        dir.File("db/crate.sql", Tables);
        dir.File("db/objects.sql", string.Join("\nGO\n", Objects));
        dir.File("db/form.sql", $"CREATE PROCEDURE dbo.form AS\n{body}\nGO\n{more}");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"), collation, catalogCollation: catalog);
        Assert.Empty(project.Diagnostics);
        return project.Infer(project.Select([ObjectPattern.Parse("dbo.form")]).Procedures).Expected();
    }

    /// <summary>The SQL type haruspex claims of a form's column, or <c>unknown</c>.</summary>
    public static string Claimed(string form, string? collation) => Sql(Infer(Forms[form].Body(), collation));

    /// <summary>The same where <c>ISNULL</c> reads the string, which keeps its type: a length that isn't known is unknown there,
    /// and never the widest.</summary>
    public static string ClaimedInside(string form, string? collation)
    {
        var (before, text, from) = Forms[form];
        return Sql(Infer($"{before} SELECT ISNULL({text}, '') AS x {from}", collation));
    }

    /// <summary>What haruspex claims of a document's one column but its reasons to be null: its type, with any bounds and values.</summary>
    public static string Claims(IrDocument doc) => Assert.Single(IrNavigation.Fields(doc)).Type.ToString();

    /// <summary>The SQL type of a document's one column, or <c>unknown</c>.</summary>
    public static string Sql(IrDocument doc) => Assert.Single(IrNavigation.Fields(doc)).Type is IrScalar scalar ? scalar.Sql ?? "(none)" : "unknown";
}

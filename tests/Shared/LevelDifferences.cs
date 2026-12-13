namespace Haruspex.TestSupport;

/// <summary>
/// What SQL Server was observed to do differently at one compatibility level than at another: the rows of the tables in
/// <c>docs/sql-server-versions.md</c>. One list holds the page from both sides: <c>LevelDifferenceObservationTests</c> runs each
/// row's procedure on the server at every level, and <c>SqlServerVersionsPageTests</c> compares the page with the list and
/// what haruspex infers of the same procedure.
/// </summary>
internal static class LevelDifferences
{
    /// <summary>The scripts each row's procedure reads: one invented table, then its one row.</summary>
    public const string Table =
        "CREATE TABLE dbo.part (id int NOT NULL PRIMARY KEY, name nvarchar(20) NOT NULL, ratio decimal(38,38) NOT NULL, made_at datetime NOT NULL);";

    public const string Row = "INSERT dbo.part VALUES (1, N'ab', 0.5, '2026-01-02T03:04:05.677');";

    /// <summary>What a level lacks: the procedure is refused below it, with an error number, and answers from it.</summary>
    public static IReadOnlyList<LevelDifference> Lacking { get; } =
    [
        new("`TRY_CONVERT`", "SELECT TRY_CONVERT(int, p.id) AS a FROM dbo.part AS p;", 110, new("195"), new("1")),
        new("`PERCENTILE_CONT`", "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY p.id) OVER () AS a FROM dbo.part AS p;", 110, new("10762"), new("1")),
        new("`PERCENTILE_DISC`", "SELECT PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY p.id) OVER () AS a FROM dbo.part AS p;", 110, new("10762"), new("1")),
        new("`STRING_AGG` with `WITHIN GROUP`", "SELECT STRING_AGG(p.name, N',') WITHIN GROUP (ORDER BY p.id) AS a FROM dbo.part AS p;", 110, new("102"), new("ab")),
        new("`STRING_SPLIT`", "SELECT v.value AS a FROM STRING_SPLIT(N'ab', N',') AS v;", 130, new("208"), new("ab")),
        new("`OPENJSON`", "SELECT v.value AS a FROM OPENJSON(N'[1]') AS v;", 130, new("208"), new("1")),
        new("`OPENJSON` with `WITH`", "SELECT v.a FROM OPENJSON(N'[{\"a\":1}]') WITH (a int) AS v;", 130, new("319"), new("1")),
        new("`GENERATE_SERIES`", "SELECT v.value AS a FROM GENERATE_SERIES(1, 1) AS v;", 160, new("208"), new("1")),
        new("The `WINDOW` clause", "SELECT ROW_NUMBER() OVER w AS a FROM dbo.part AS p WINDOW w AS (ORDER BY p.id);", 160, new("102"), new("1")),
        new("`TRIM` with `LEADING`, `TRAILING` or `BOTH`", "SELECT CONCAT(TRIM(LEADING N'a' FROM p.name), TRIM(TRAILING N'b' FROM p.name), TRIM(BOTH N'b' FROM p.name)) AS a FROM dbo.part AS p;", 160, new("102"), new("baa")),
        new("`REGEXP_LIKE`", "SELECT p.id AS a FROM dbo.part AS p WHERE REGEXP_LIKE(p.name, N'a');", 170, new("195"), new("1")),
        new("`REGEXP_MATCHES`", "SELECT m.match_id AS a FROM REGEXP_MATCHES(N'ab', N'a') AS m;", 170, new("208"), new("1")),
        new("`REGEXP_SPLIT_TO_TABLE`", "SELECT m.value AS a FROM REGEXP_SPLIT_TO_TABLE(N'ab', N',') AS m;", 170, new("208"), new("ab")),
        new("`AI_GENERATE_CHUNKS`", "SELECT c.chunk AS a FROM AI_GENERATE_CHUNKS(SOURCE = N'ab', CHUNK_TYPE = FIXED, CHUNK_SIZE = 10) AS c;", 170, new("102"), new("ab")),
    ];

    /// <summary>What every level runs and answers differently. Each answer's short form is the one the page shows.</summary>
    public static IReadOnlyList<LevelDifference> Answering { get; } =
    [
        new("JSON converted to its own type with a style, inside `FOR JSON`", "SELECT (SELECT CONVERT(nvarchar(max), JSON_OBJECT('id': p.id), 0) AS j FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS a FROM dbo.part AS p;",
            130, new("{\"j\":{\"id\":1}}", "JSON"), new("{\"j\":\"{\\\"id\\\":1}\"}", "text")),
        new("A `CASE` over JSON that tests `IS NOT NULL` of a column never null, inside `JSON_OBJECT`, with `OPTION (RECOMPILE)`", "SELECT JSON_OBJECT('j': CASE WHEN p.id IS NOT NULL THEN JSON_OBJECT('id': p.id) END) AS a FROM dbo.part AS p OPTION (RECOMPILE);",
            160, new("{\"j\":{\"id\":1}}", "JSON"), new("{\"j\":\"{\\\"id\\\":1}\"}", "text")),
        new("`SIGN` of a `decimal(38,38)`, with `NUMERIC_ROUNDABORT` on", "SELECT SIGN(p.ratio) AS a FROM dbo.part AS p;", 130, new("8115"), new("1.0000000000000000000000000000", "1"))
        {
            Session = "SET NUMERIC_ROUNDABORT ON;",
        },
        new("`datetime` converted to `datetime2(7)`", "SELECT CONVERT(varchar(30), CONVERT(datetime2(7), p.made_at), 121) AS a FROM dbo.part AS p;",
            130, new("2026-01-02 03:04:05.6770000", ".6770000"), new("2026-01-02 03:04:05.6766667", ".6766667")),
    ];
}

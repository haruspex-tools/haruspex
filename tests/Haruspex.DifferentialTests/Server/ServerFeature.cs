namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A construct that SQL Server 2022 lacks and 2025 has. A test says what it needs by one of these (<see cref="SqlServerFixture.NeedsAsync"/>),
/// so that what a run on 2022 leaves out is named, and <c>ServerFeatureTests</c> runs each one's sample, so that no name is untrue: 2025
/// takes it, and 2022 refuses it with the error here.
/// </summary>
/// <param name="Name">The construct, as a test skipped for it says it.</param>
/// <param name="Sample">A batch that uses it, which 2025 runs at its own level.</param>
/// <param name="Error">The error 2022 gives the sample.</param>
public sealed record ServerFeature(string Name, string Sample, int Error)
{
    public static ServerFeature Level170 { get; } = new("compatibility level 170", "ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 170;", 15048);

    public static ServerFeature JsonType { get; } = new("the type json", "DECLARE @d json = N'{}';", 2715);

    public static ServerFeature VectorType { get; } = new("the type vector", "DECLARE @v vector(2) = N'[1,2]';", 2715);

    public static ServerFeature JsonArrayAgg { get; } = new("JSON_ARRAYAGG", "SELECT JSON_ARRAYAGG(1) AS a;", 195);

    public static ServerFeature JsonObjectAgg { get; } = new("JSON_OBJECTAGG", "SELECT JSON_OBJECTAGG('k': 1) AS a;", 102);

    public static ServerFeature JsonContains { get; } = new("JSON_CONTAINS", "SELECT JSON_CONTAINS(CAST(N'{\"a\":1}' AS json), 1, '$.a') AS a;", 243);

    public static ServerFeature JsonPathWildcard { get; } = new("a wildcard or a range in a JSON path", "SELECT JSON_QUERY(N'{\"k\":[1,2]}', '$.k[*]') AS a;", 13607);

    public static ServerFeature Regexp { get; } = new("the REGEXP functions", "SELECT REGEXP_COUNT(N'aa', N'a') AS a;", 195);

    public static ServerFeature RegexpRows { get; } = new("REGEXP_MATCHES and REGEXP_SPLIT_TO_TABLE", "SELECT m.match_id FROM REGEXP_MATCHES(N'aa', N'a') AS m;", 208);

    public static ServerFeature Unistr { get; } = new("UNISTR", "SELECT UNISTR(N'\\0041') AS a;", 195);

    public static ServerFeature Base64 { get; } = new("BASE64_ENCODE and BASE64_DECODE", "SELECT BASE64_ENCODE(0x01) AS a;", 195);

    public static ServerFeature Product { get; } = new("PRODUCT", "SELECT PRODUCT(v.n) AS a FROM (VALUES (2), (3)) AS v (n);", 195);

    public static ServerFeature CurrentDate { get; } = new("CURRENT_DATE", "SELECT CURRENT_DATE AS a;", 156);

    public static ServerFeature FuzzyMatching { get; } = new(
        "EDIT_DISTANCE and the functions beside it",
        "SELECT EDIT_DISTANCE('a' COLLATE Latin1_General_100_CI_AS, 'b' COLLATE Latin1_General_100_CI_AS) AS a;",
        195)
    {
        Setting = "ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;",
    };

    public static ServerFeature PreviewFeatures { get; } = new("PREVIEW_FEATURES", "ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;", 102);

    public static ServerFeature DoubleBar { get; } = new("|| between strings", "SELECT 'a' || 'b' AS a;", 102);

    public static ServerFeature TableAsSelect { get; } = new("CREATE TABLE … WITH (DISTRIBUTION) AS SELECT", "CREATE TABLE #made WITH (DISTRIBUTION = ROUND_ROBIN) AS SELECT 1 AS a;", 102);

    public static ServerFeature Chunks { get; } = new(
        "AI_GENERATE_CHUNKS",
        "SELECT c.chunk FROM AI_GENERATE_CHUNKS(SOURCE = 'abc', CHUNK_TYPE = FIXED, CHUNK_SIZE = 2) AS c;",
        102)
    {
        Setting = "ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;",
    };

    public static ServerFeature ExternalModels { get; } = new("sys.external_models", "SELECT COUNT(*) AS a FROM sys.external_models;", 208);

    /// <summary>A batch that lets 2025 run the sample, which 2022 isn't sent; null for none.</summary>
    public string? Setting { get; init; }

    /// <summary>Every one, for the test of their samples.</summary>
    public static IReadOnlyList<ServerFeature> All { get; } =
        [.. typeof(ServerFeature).GetProperties().Where(p => p.PropertyType == typeof(ServerFeature)).Select(p => (ServerFeature)p.GetValue(null)!)];

    public override string ToString() => Name;
}

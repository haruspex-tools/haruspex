using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Each construct a compatibility level lacks: unknown at a level known to lack it, with a reason that names the level it needs
/// and says what the server does, and typed at that level, above it and where the level isn't known. The server's side is
/// <c>Each_construct_the_level_table_names_is_refused_below_its_level_and_taken_from_it</c>.
/// Why: docs/decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md.
/// </summary>
public class LevelRefusalTests
{
    private const string Tables = """
        CREATE TABLE dbo.kiln (id int NOT NULL PRIMARY KEY, name varchar(20) NOT NULL, temp int NOT NULL, notes nvarchar(max) NULL);
        GO
        CREATE TABLE dbo.glaze (id int NOT NULL, name nvarchar(20) NOT NULL) AS NODE;
        GO
        CREATE TABLE dbo.layer (coat int NOT NULL) AS EDGE;
        GO
        """;

    /// <summary>Every shortest path from a glaze along layers.</summary>
    private const string Paths = "FROM dbo.glaze AS g, dbo.layer FOR PATH AS l, dbo.glaze FOR PATH AS h WHERE MATCH(SHORTEST_PATH(g(-(l)->h)+))";

    /// <summary>
    /// Each construct, a procedure whose column <c>a</c> reads it, the least level that has it, and whether below that level the
    /// call fails when it runs (true) or the server refuses the module that holds it (false).
    /// </summary>
    public static TheoryData<string, string, int, bool> Constructs { get; } = new()
    {
        { "try_convert", "SELECT TRY_CONVERT(int, k.name) AS a FROM dbo.kiln AS k;", 110, false },
        { "percentile_cont", "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY k.temp) OVER () AS a FROM dbo.kiln AS k;", 110, false },
        { "percentile_disc", "SELECT PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY k.temp) OVER () AS a FROM dbo.kiln AS k;", 110, false },
        { "approx_percentile_cont", "SELECT APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY k.temp) AS a FROM dbo.kiln AS k;", 110, false },
        { "approx_percentile_disc", "SELECT APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY k.temp) AS a FROM dbo.kiln AS k;", 110, false },
        { "string_agg_ordered", "SELECT STRING_AGG(k.name, ',') WITHIN GROUP (ORDER BY k.id) AS a FROM dbo.kiln AS k;", 110, false },
        { "path_count", $"SELECT COUNT(h.id) WITHIN GROUP (GRAPH PATH) AS a {Paths};", 110, false },
        { "path_last_value", $"SELECT LAST_VALUE(h.name) WITHIN GROUP (GRAPH PATH) AS a {Paths};", 110, false },
        { "openjson", "SELECT j.[key] AS a FROM dbo.kiln AS k CROSS APPLY OPENJSON(k.notes) AS j;", 130, true },
        { "openjson_with", "SELECT j.coat AS a FROM dbo.kiln AS k CROSS APPLY OPENJSON(k.notes) WITH (coat int) AS j;", 130, false },
        { "string_split", "SELECT s.value AS a FROM dbo.kiln AS k CROSS APPLY STRING_SPLIT(k.name, ',') AS s;", 130, true },
        { "generate_series", "SELECT s.value AS a FROM GENERATE_SERIES(1, 3) AS s;", 160, true },
        { "named_window", "SELECT SUM(k.temp) OVER w AS a FROM dbo.kiln AS k WINDOW w AS (ORDER BY k.id);", 160, false },
        { "trim_side", "SELECT TRIM(LEADING 'x' FROM k.name) AS a FROM dbo.kiln AS k;", 160, false },
        { "regexp_matches", "SELECT m.match_id AS a FROM dbo.kiln AS k CROSS APPLY REGEXP_MATCHES(k.name, 'a') AS m;", 170, true },
        { "regexp_split_to_table", "SELECT m.value AS a FROM dbo.kiln AS k CROSS APPLY REGEXP_SPLIT_TO_TABLE(k.name, ',') AS m;", 170, true },
        { "ai_generate_chunks", "SELECT c.chunk AS a FROM dbo.kiln AS k CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = k.name, CHUNK_TYPE = FIXED, CHUNK_SIZE = 10) AS c;", 170, false },
    };

    private static IrField Field(IrDocument doc)
    {
        var results = doc.Objects[0].Results ?? throw new InvalidOperationException("The results are unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail)));
        var row = (IrRef)((IrArray)Assert.Single(results).Type).Items;
        return Assert.Single(doc.Types[row.Name].Fields, f => f.Name == "a");
    }

    [Theory]
    [MemberData(nameof(Constructs))]
    public void A_construct_is_unknown_at_each_level_known_to_lack_it_and_typed_from_its_level(string name, string body, int from, bool whenRun)
    {
        var procedure = ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}");
        foreach (var level in HaruspexConfig.CompatibilityLevels)
        {
            var doc = InferProcedure.InferAtLevel(level, ("tables.sql", Tables), procedure);
            if (level < from && !whenRun)
            {
                // Refused as the procedure is created, so it never exists and returns nothing (decision 0232).
                Assert.Null(doc.Objects[0].Results);
                var refused = Assert.Single(doc.Unknowns, u => u.Object == "dbo.p" && u.Path == "results");
                Assert.Contains($" needs compatibility level {from}; at the project's, {level}, SQL Server refuses it (error ", refused.Detail, StringComparison.Ordinal);
                Assert.Contains($"so the procedure cannot be created; raise the database's compatibility level to {from}, or write it without ", refused.Detail, StringComparison.Ordinal);
                continue;
            }

            var field = Field(doc);
            if (level >= from)
            {
                Assert.True(field.Type is not IrUnknownType, $"{name} at {level}: {string.Join("; ", doc.Unknowns.Select(u => u.Detail))}");
                continue;
            }

            Assert.True(field.Type is IrUnknownType, $"{name} at {level} is typed");
            var said = Assert.Single(doc.Unknowns, u => u.Detail.Contains("needs compatibility level", StringComparison.Ordinal));
            Assert.Equal(IrUnknownReason.UnsupportedSource, said.Reason);
            Assert.Contains($" needs compatibility level {from}; at the project's, {level}, SQL Server ", said.Detail, StringComparison.Ordinal);
            Assert.EndsWith(": the call fails when it runs, and a view or inline function that reads it cannot be created.", said.Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Constructs))]
    public void A_construct_is_typed_where_the_level_is_not_known(string name, string body, int from, bool whenRun)
    {
        // Below its level the statement is an error, never other columns, so typing it claims nothing a level can break.
        _ = (from, whenRun);
        var doc = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));
        Assert.True(Field(doc).Type is not IrUnknownType, $"{name}: {string.Join("; ", doc.Unknowns.Select(u => u.Detail))}");
    }

    [Fact]
    public void Openjson_with_names_both_errors_the_server_gives_by_how_its_columns_are_written()
    {
        // 319 for a column without a path and 102 for one with a path, both at CREATE: a reason naming one alone would be wrong of the other.
        var doc = InferProcedure.InferAtLevel(120, ("tables.sql", Tables), ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT j.coat AS a FROM dbo.kiln AS k CROSS APPLY OPENJSON(k.notes) WITH (coat int '$.coat') AS j;"));
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("SQL Server refuses it (error 319 or 102)", StringComparison.Ordinal));
    }
}

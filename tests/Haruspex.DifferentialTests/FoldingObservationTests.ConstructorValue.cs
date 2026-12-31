using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// How a CASE over JSON nests directly as a value of <c>json_object</c> or <c>json_array</c>: by the type of each result, the query it is
/// in, and what the plan folds.
/// </summary>
public partial class FoldingObservationTests
{
    /// <summary>JSON of a type shorter than <c>nvarchar(max)</c>.</summary>
    private const string ShortJson = "JSON_QUERY('[1]')";

    /// <summary>JSON of type <c>nvarchar(max)</c>, built here.</summary>
    private const string MaxJson = "JSON_ARRAY(2)";
    private const string RowsJson = "(SELECT 3 AS a FOR JSON PATH)";
    private const string StoredJson = "t.doc";

    // Each writes an array, so a value nested as text has a quote before its bracket. The last two have the constructor in another.
    private static readonly string[] Constructors = ["JSON_OBJECT('j': {0})", "JSON_ARRAY({0})", "JSON_OBJECT('j': JSON_OBJECT('k': {0}))", "JSON_ARRAY(JSON_ARRAY({0}))"];

    /// <summary>
    /// How the CASE nests in every constructor, level and plan, against <paramref name="expected"/>, given the level and whether the plan is
    /// made for this run (<c>RECOMPILE</c>): each that differs.
    /// </summary>
    private async Task<string> NotAsExpected(IEnumerable<(string Case, string From, Func<int, bool, bool> IsText)> expected)
    {
        var token = TestContext.Current.CancellationToken;
        await server.RequireAsync();
        var cases = expected.Where(c => server.Has(ServerFeature.JsonType) || !(c.Case.Contains(StoredJson, StringComparison.Ordinal) || !server.HasAllIn(c.Case))).ToList();
        var wrong = new List<string>();
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync($"CREATE TABLE dbo.t (i int NOT NULL, n int NULL, doc {(server.Has(ServerFeature.JsonType) ? "json" : "nvarchar(max)")} NOT NULL); INSERT dbo.t VALUES (2, 2, '[4]');", token);
        foreach (var level in server.Levels(Levels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            await using var connection = await scratch.OpenAsync(token);
            foreach (var (written, from, isText) in cases)
            {
                foreach (var constructor in Constructors)
                {
                    foreach (var recompiled in new[] { false, true })
                    {
                        var query = $"DECLARE @n int = 2; SELECT {string.Format(CultureInfo.InvariantCulture, constructor, written)} {from}{(recompiled ? " OPTION (RECOMPILE)" : "")}";
                        await using var command = Command(connection, "EXEC sp_executesql @q;", query);
                        var answer = (string)(await command.ExecuteScalarAsync(token))!;
                        if (answer.Contains("\"[", StringComparison.Ordinal) != isText(level, recompiled))
                            wrong.Add($"{level.ToString(CultureInfo.InvariantCulture)}: {query}: {answer}");
                    }
                }
            }
        }

        return string.Join("\n", wrong);
    }

    [Fact]
    public async Task A_case_whose_last_result_is_max_json_is_json_in_a_constructor_unless_the_plan_folds_it_to_a_short_one()
    {
        const string From = "FROM dbo.t AS t";
        (string Condition, Func<int, bool, bool> Folded)[] conditions =
        [
            ("t.n = 2", (_, _) => false),
            ("t.n IS NOT NULL", (_, _) => false),
            ("t.i IS NOT NULL", (level, recompiled) => recompiled && level < 160),
            ("@n = 2", (_, recompiled) => recompiled),
            ("1 = 1", (_, _) => true),
        ];
        var cases = new List<(string, string, Func<int, bool, bool>)>();
        foreach (var (condition, folded) in conditions)
        {
            foreach (var last in new[] { MaxJson, RowsJson })
            {
                cases.Add(($"IIF({condition}, {ShortJson}, {last})", From, folded));
                cases.Add(($"IIF({condition}, {MaxJson}, {last})", From, (_, _) => false));
                cases.Add(($"IIF({condition}, {RowsJson}, {last})", From, (_, _) => false));
            }

            // The other way round it is text, unless it is folded to the first.
            cases.Add(($"IIF({condition}, {MaxJson}, {ShortJson})", From, (level, recompiled) => !folded(level, recompiled)));
            cases.Add(($"CASE WHEN {condition} THEN {MaxJson} END", From, (level, recompiled) => !folded(level, recompiled)));

            // ShortJson ones alone, and one beside one of type json, are always JSON.
            cases.Add(($"IIF({condition}, {ShortJson}, {ShortJson})", From, (_, _) => false));
            cases.Add(($"CASE WHEN {condition} THEN {ShortJson} END", From, (_, _) => false));
            cases.Add(($"IIF({condition}, {ShortJson}, {StoredJson})", From, (_, _) => false));
            cases.Add(($"IIF({condition}, {MaxJson}, {StoredJson})", From, (_, _) => false));
            cases.Add(($"IIF({condition}, CAST('[5]' AS json), {MaxJson})", From, (_, _) => false));
            cases.Add(($"IIF({condition}, JSON_ARRAY(5 RETURNING json), {MaxJson})", From, (_, _) => false));
        }

        Assert.Equal("", await NotAsExpected(cases));
    }

    [Fact]
    public async Task A_case_over_max_json_is_text_in_a_constructor_of_a_query_without_from_unless_it_is_folded_or_a_result_is_a_subquery()
    {
        Assert.Equal("", await NotAsExpected(
        [
            ($"IIF(@n = 2, {MaxJson}, {MaxJson})", "", (_, recompiled) => !recompiled),
            ($"IIF(1 = 1, {MaxJson}, {MaxJson})", "", (_, _) => false),
            ($"IIF(@n = 2, {RowsJson}, {MaxJson})", "", (_, _) => false),
            ($"IIF(@n = 2, {MaxJson}, {RowsJson})", "", (_, _) => false),
            ($"IIF(@n = 2, {ShortJson}, {RowsJson})", "", (_, recompiled) => recompiled),
            ($"IIF(@n = 2, {ShortJson}, {MaxJson})", "", (_, _) => true),
            ($"IIF(@n = 2, {ShortJson}, {ShortJson})", "", (_, _) => false),
        ]));
    }

    [Fact]
    public async Task Json_query_around_a_case_is_json_in_a_constructor_whatever_folds()
    {
        string[] conditions = ["@n = 2", "1 = 1", "@n = 3"];
        string[] results = [ShortJson, MaxJson, RowsJson];
        string[] sources = ["", "FROM dbo.t AS t"];
        Assert.Equal("", await NotAsExpected(
            from condition in conditions
            from first in results
            from last in results
            from source in sources
            select ($"JSON_QUERY(IIF({condition}, {first}, {last}))", source, (Func<int, bool, bool>)((_, _) => false))));
    }
}

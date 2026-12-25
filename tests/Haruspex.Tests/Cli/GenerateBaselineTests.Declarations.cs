using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// What a combined run says of values only a path override could type, where the baseline leaves them unknown and the release
/// types them: each unknown the summary counts under what the warnings say is named by one warning, which gives a remedy only
/// where it works.
/// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class GenerateBaselineTests
{
    /// <summary>The deployed procedure, which reads what it returns from a temporary table a call that isn't followed fills.</summary>
    private const string GetOrderAfterCall = "CREATE PROCEDURE shop.get_order @order_id int AS\nCREATE TABLE #t (order_id int NOT NULL, status varchar(10) NOT NULL);\nINSERT INTO #t (order_id, status) EXEC (N'SELECT order_id, status FROM shop.orders;');\nSELECT t.order_id, t.status FROM #t AS t;";

    /// <summary>Why the deployed procedure's values are unknown, as the baseline says it.</summary>
    private const string AfterCall = "dynamic-sql: #t may be changed by the call at procedures.sql:3:1, which is not followed: EXEC (N'SELECT order_id, status FROM shop.orders;') runs dynamic SQL, a string built when the procedure runs, so its result sets are not known";

    /// <summary>
    /// What HAR6048 says of the deployed procedure's unknown values, by the baseline as the command line gives it: both, or only
    /// the order's id where the config file overrides the status.
    /// </summary>
    private static string ValuesUnknown(string baseline, bool both = true)
    {
        var (paths, values, them, their, are) = both
            ? ("results[0][].order_id, results[0][].status", "values are unknown, since the baseline's are", "them", "their paths", "they are")
            : ("results[0][].order_id", "value is unknown, since the baseline's is", "it", "its path", "it is");
        var remedy = baseline.EndsWith(".json", StringComparison.Ordinal)
            ? $"The baseline {baseline} is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file, where overriding {their} under \"paths\" with \"type\" and \"import\" types {them}, in the release too, in place of what it infers."
            : $"To type {them}, override {their} under \"paths\" with \"type\" and \"import\": the {(both ? "overrides type" : "override types")} {them} in both databases, in the release in place of what it infers, and in the baseline {baseline}, which is read with the config file.";
        return $"db/procedures.sql:1:1: warning HAR6048: shop.get_order {paths}: the combined {values} ({AfterCall}). {remedy} Otherwise {are} known once the baseline moves on to a release that types {them}.\n";
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void Values_only_the_baseline_leaves_unknown_in_listed_results_are_said_once_and_check_says_the_same(string baseline)
    {
        // The release types what the deployed procedure reads after a call that isn't followed. The combined values are the
        // baseline's unknowns, which the summary counts under what the warnings say, so one warning says it, with a remedy that
        // works for this kind of baseline.
        using var folder = Project(GetOrderAfterCall, GetOrder);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Equal(ValuesUnknown(baseline), error);
        Assert.Contains("  2  unknown in the baseline only, as the warnings say\n", output, StringComparison.Ordinal);
        Assert.Equal(["results[0][].order_id", "results[0][].status"], IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Unknowns.Select(u => u.Path));
        EachCountedUnknownIsNamedOnce(folder, output, error);

        // check reads the baseline by the same rules (decision 0068).
        var (checkExit, _, checkError) = Run(folder, "check", "--baseline", baseline);
        Assert.Equal(0, checkExit);
        Assert.Equal(ValuesUnknown(baseline), checkError);

        // A plain run of the release types them, and says nothing.
        var (plainExit, _, plainError) = Run(folder, "generate");
        Assert.Equal(0, plainExit);
        Assert.Equal("", plainError);

        // Against the baseline again, the listing of what changed names them as the summary does: the baseline's alone.
        (_, output, _) = Run(folder, "generate", "--baseline", baseline);
        Assert.Contains("  + shop.get_order results[0][].order_id: unknown in the baseline only\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("only a declaration can give", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void Values_the_release_leaves_unknown_too_are_said_once_by_the_release_s_own_warning(string baseline)
    {
        // Both databases read the values after the call, so the combined unknowns are the release's, which HAR4205 names as in a
        // plain run; nothing names them a second time.
        using var folder = Project(GetOrderAfterCall, GetOrderAfterCall);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Equal(["warning HAR4205"], error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Regex.Match(l, "(warning|error) HAR[0-9]+").Value));
        EachCountedUnknownIsNamedOnce(folder, output, error);

        // They are the release's, so the summary counts them as a plain run does.
        Assert.Contains("  2  results only a declaration can give, as the warnings say\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown in the baseline only", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void A_value_the_config_file_overrides_is_said_once_by_whichever_warning_covers_it(string baseline)
    {
        // An override of one of the two paths: a source baseline takes it, so only the other is unknown and said; an IR baseline
        // doesn't, so the claim is out of effect and HAR6048 names it among the claims, and the new warning names only the other.
        using var folder = Project(GetOrderAfterCall, GetOrder);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + """, "procedures": { "shop.get_order": { "paths": { "[].status": { "type": "StatusSchema", "import": "@app/status", "why": "Statuses follow the status format." } } } } }""");

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        var lines = error.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(ValuesUnknown(baseline, both: false).TrimEnd('\n'), lines);
        Assert.Equal(baseline.EndsWith(".json", StringComparison.Ordinal) ? 2 : 1, lines.Length);
        EachCountedUnknownIsNamedOnce(folder, output, error);

        // The override types the release's value too, in place of what it infers, without a word: which is why the warning says so.
        var (plainExit, _, plainError) = Run(folder, "generate");
        Assert.Equal(0, plainExit);
        Assert.Equal("", plainError);
        Assert.Contains("status: StatusSchema,", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
    }

    /// <summary>
    /// Every unknown in the written IR with no note of its own, which the summary counts under what the warnings say, is named by
    /// exactly one warning that says what is unknown there (HAR4204, HAR4205 or HAR6048), and the summary's lines count them all.
    /// </summary>
    private static void EachCountedUnknownIsNamedOnce(TempDirectory folder, string output, string error)
    {
        var counted = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Unknowns
            .Where(u => ConfigApplication.Declarable.Contains(u.Reason))
            .Select(u => $"{u.Object} {u.Path}")
            .ToList();
        var named = error.Split('\n', StringSplitOptions.RemoveEmptyEntries).SelectMany(Named).ToList();
        foreach (var unknown in counted)
            Assert.Single(named, n => n == unknown);
        var summed = Regex.Matches(output, @"^ +([0-9]+)  (results only a declaration can give|unknown in the baseline only), as the warnings say$", RegexOptions.Multiline)
            .Sum(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(counted.Count, summed);
    }

    /// <summary>What one warning line names as unknown, each as <c>object path</c>; nothing for a line that names no unknown.</summary>
    private static IEnumerable<string> Named(string line)
    {
        if (Regex.Match(line, @"warning HAR4205: (\S+): (.+?) (?:is|are) unknown:") is { Success: true } values)
            return values.Groups[2].Value.Split(", ").Select(p => $"{values.Groups[1].Value} {p}");
        if (Regex.Match(line, @"warning HAR4205: (\S+): (.+?): Its type is known, and it may be null because of an unknown here:") is { Success: true } nullable)
            return nullable.Groups[2].Value.Split(", ").Select(p => $"{nullable.Groups[1].Value} {p}");
        if (Regex.Match(line, @"warning HAR4204: (\S+): its result sets are unknown") is { Success: true } results)
            return [$"{results.Groups[1].Value} results"];
        if (Regex.Match(line, @"warning HAR6048: (\S+) results: (?:its result sets can't be listed|the claims declared of its results aren't in effect \(.*?\), since the baseline's result sets can't be listed)") is { Success: true } unlisted)
            return [$"{unlisted.Groups[1].Value} results"];
        if (Regex.Match(line, @"warning HAR6048: (\S+) (.+?): the combined values? may be null, since the baseline's rests? on an unknown") is { Success: true } resting)
            return resting.Groups[2].Value.Split(", ").Select(p => $"{resting.Groups[1].Value} {p}");
        if (Regex.Match(line, @"warning HAR6048: (\S+) (.+?): the combined values? (?:is|are) unknown") is { Success: true } unknown)
            return unknown.Groups[2].Value.Split(", ").Select(p => $"{unknown.Groups[1].Value} {p}");
        if (Regex.Match(line, @"warning HAR6048: (\S+) results: the claims declared of its results aren't in effect where the baseline's values are wider \((.*?)\)\.") is { Success: true } widened)
            return Regex.Matches(widened.Groups[2].Value, @"(results\[[^ ;]*?) (?:of a declared type|not null|with exact values)").Select(m => $"{widened.Groups[1].Value} {m.Groups[1].Value}");
        return [];
    }

    [Fact]
    public void A_value_of_known_type_the_baseline_leaves_null_for_an_unknown_is_told_to_be_declared_never_null_not_typed()
    {
        // The deployed procedure assigns a value read after a call that isn't followed to a variable of a declared type, so the
        // variable keeps its type and may be null for the unknown (decision 0223). The release reads the column itself.
        const string Released = "CREATE PROCEDURE shop.get_order @order_id int AS\nDECLARE @s varchar(10);\nCREATE TABLE #t (status varchar(10) NOT NULL);\nINSERT INTO #t (status) EXEC (N'SELECT status FROM shop.orders;');\nSELECT @s = t.status FROM #t AS t;\nSELECT @s AS status;";
        const string Now = "CREATE PROCEDURE shop.get_order @order_id int AS\nDECLARE @s varchar(10);\nSELECT @s = o.status FROM shop.orders AS o WHERE o.order_id = @order_id;\nSELECT @s AS status;";
        using var folder = Project(Released, Now);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Contains("warning HAR6048: shop.get_order results[0][].status: the combined value may be null, since the baseline's rests on an unknown (dynamic-sql: Its type is known, and it may be null because of an unknown here: #t may be changed by the call", error, StringComparison.Ordinal);
        Assert.Contains("override its path under \"paths\" with \"nullable\": false", error, StringComparison.Ordinal);
        Assert.DoesNotContain("\"import\"", error, StringComparison.Ordinal);
        Assert.Equal(["results[0][].status"], IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Unknowns.Select(u => u.Path));
        EachCountedUnknownIsNamedOnce(folder, output, error);
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void A_value_inside_one_of_several_types_the_baseline_leaves_unknown_is_said_to_be_beyond_any_path(string baseline)
    {
        // An override of a path into one of several types is refused (HAR4105), so the warning doesn't ask for one. The value is new text,
        // so that no JSON is written raw, which would make the whole document unknown.
        static string Filled(string by) =>
            $"CREATE PROCEDURE shop.get_order @order_id int AS\nCREATE TABLE #t (order_id int NOT NULL, status varchar(10) NOT NULL);\nINSERT INTO #t (order_id, status) {by};\n"
            + "SELECT JSON_QUERY(CASE WHEN @order_id > 0 THEN (SELECT t.status + '' AS status FROM #t AS t FOR JSON PATH) ELSE (SELECT 1 AS n FOR JSON PATH) END) AS j;";
        using var folder = Project(Filled("EXEC (N'SELECT order_id, status FROM shop.orders;')"), Filled("SELECT order_id, status FROM shop.orders"));
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Contains("the combined value is unknown, since the baseline's is (dynamic-sql: ", error, StringComparison.Ordinal);
        Assert.Contains(" No path in the config file reaches it. Otherwise it is known once the baseline moves on", error, StringComparison.Ordinal);
        Assert.DoesNotContain("\"paths\"", error, StringComparison.Ordinal);
    }
}

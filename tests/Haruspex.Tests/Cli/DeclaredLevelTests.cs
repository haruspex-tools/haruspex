using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// The config file's <c>compatibilityLevel</c>, end to end: what each construct that rests on the level gives in a folder declared at
/// it is what a project at that level gives; a source that gives its own level keeps it, and one that disagrees is said (HAR6050);
/// the IR records the level only where the declared one was used (<c>source.compatibilityLevel</c>), each module's header says it, and
/// <c>check</c> reports it changing.
/// Why: docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md.
/// </summary>
public class DeclaredLevelTests
{
    private const string Collation = "Latin1_General_100_CI_AS";

    private const string Tables = "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, s nvarchar(100) NOT NULL, n int NULL, d decimal(38,38) NOT NULL);";

    /// <summary>A procedure for each place inference reads the level, so that one that missed the declared level would differ.</summary>
    private static readonly (string Name, string Body)[] Readers =
    [
        ("split", "SELECT v.value AS a FROM dbo.t AS t CROSS APPLY STRING_SPLIT(t.s, ',') AS v;"),
        ("matched", "SELECT m.match_id AS a FROM dbo.t AS t CROSS APPLY REGEXP_MATCHES(t.s, 'a') AS m;"),
        ("split_by_pattern", "SELECT m.value AS a FROM dbo.t AS t CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.s, ',') AS m;"),
        ("chunked", "SELECT c.chunk AS a FROM dbo.t AS t CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = t.s, CHUNK_TYPE = FIXED, CHUNK_SIZE = 10) AS c;"),
        ("styled", "SELECT t.id, CONVERT(nvarchar(max), (SELECT u.id FROM dbo.t AS u WHERE u.id = t.id FOR JSON PATH), 0) AS a FROM dbo.t AS t FOR JSON PATH;"),
        ("sign", "SELECT SIGN(t.d) AS a FROM dbo.t AS t;"),
        ("folded", "SELECT JSON_OBJECT('a': CASE WHEN t.n IS NOT NULL THEN JSON_OBJECT('id': t.n) END) AS a FROM dbo.t AS t FOR JSON PATH;"),
        ("attempted", "SELECT TRY_CONVERT(int, t.s) AS a FROM dbo.t AS t;"),
        ("percentile", "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY t.id) OVER () AS a FROM dbo.t AS t;"),
        ("ordered", "SELECT STRING_AGG(t.s, ',') WITHIN GROUP (ORDER BY t.id) AS a FROM dbo.t AS t;"),
        ("opened", "SELECT j.[key] AS a FROM dbo.t AS t CROSS APPLY OPENJSON(t.s) AS j;"),
        ("opened_with", "SELECT j.n AS a FROM dbo.t AS t CROSS APPLY OPENJSON(t.s) WITH (n int) AS j;"),
        ("series", "SELECT g.value AS a FROM GENERATE_SERIES(1, 3) AS g;"),
        ("windowed", "SELECT SUM(t.id) OVER w AS a FROM dbo.t AS t WINDOW w AS (ORDER BY t.id);"),
        ("trimmed", "SELECT TRIM(LEADING 'x' FROM t.s) AS a FROM dbo.t AS t;"),
    ];

    /// <summary>The levels from which each reader above gives another answer, so that the procedures are known to rest on the level.</summary>
    private static readonly Dictionary<string, int> From = new(StringComparer.Ordinal)
    {
        ["split"] = 130,
        ["matched"] = 170,
        ["split_by_pattern"] = 170,
        ["chunked"] = 170,
        ["styled"] = 130,
        ["sign"] = 130,
        ["folded"] = 160,
        ["attempted"] = 110,
        ["percentile"] = 110,
        ["ordered"] = 110,
        ["opened"] = 130,
        ["opened_with"] = 130,
        ["series"] = 160,
        ["windowed"] = 160,
        ["trimmed"] = 160,
    };

    public static TheoryData<int> Levels { get; } = [.. HaruspexConfig.CompatibilityLevels];

    private static string Config(string source, int? level, string more = "") =>
        $$"""{ "source": "{{source}}", "collation": "{{Collation}}",{{(level is { } l ? string.Create(CultureInfo.InvariantCulture, $" \"compatibilityLevel\": {l},") : "")}}{{more}} "out": "out", "schemas": { "dbo": { "include": ["*"] } } }""";

    /// <summary>A folder of the scripts with a config file that reads them, beside a project file of <paramref name="properties"/> when given.</summary>
    private static TempDirectory Folder(int? level, string? properties = null)
    {
        var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        foreach (var (name, body) in Readers)
            folder.File($"db/{name}.sql", $"CREATE PROCEDURE dbo.{name} AS\n{body}");
        if (properties is not null)
        {
            folder.File("db/db.sqlproj", $"""
                <Project Sdk="Microsoft.Build.Sql/2.3.0">
                  <PropertyGroup><Name>db</Name><DefaultCollation>{Collation}</DefaultCollation>{properties}</PropertyGroup>
                </Project>
                """);
        }

        folder.File("haruspex.json", Config(properties is null ? "db" : "db/db.sqlproj", level));
        return folder;
    }

    private static string Dsp(int level) => string.Create(CultureInfo.InvariantCulture, $"<DSP>Microsoft.Data.Tools.Schema.Sql.Sql{level}DatabaseSchemaProvider</DSP>");

    private static string Mode(string level) => $"<CompatibilityMode>{level}</CompatibilityMode>";

    private static (int ExitCode, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path);
        return (exitCode, CliOutput.Shown(error.ToString(), folder.Path));
    }

    /// <summary>The document <c>generate</c> writes, with the run's warnings.</summary>
    private static (JsonObject Ir, string Error) Generated(TempDirectory folder)
    {
        var (exitCode, error) = Run(folder, "generate");
        Assert.True(exitCode == 0, error);
        return (JsonNode.Parse(File.ReadAllText(Path.Combine(folder.Path, "out", HaruspexCli.IrFileName)))!.AsObject(), error); // Never null: the writer writes an object.
    }

    /// <summary>JSON whose apostrophes stay as they are, so that a reason reads in it as it is written.</summary>
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What a document claims: all it holds but its source and the label that follows from it.</summary>
    private static string Claims(JsonObject ir)
    {
        var claims = ir.DeepClone().AsObject();
        claims.Remove("source");
        claims.Remove("irVersion");
        return claims.ToJsonString(Plain);
    }

    /// <summary>
    /// Whether the procedure <paramref name="id"/> returns nothing, as one does whose every call fails at a statement that reads a
    /// rowset function the level doesn't find (decision 0232).
    /// </summary>
    private static bool EveryCallFails(JsonObject ir, string id) =>
        ir["objects"]!.AsArray().Single(o => o!["id"]!.GetValue<string>() == id)!["results"] is JsonArray { Count: 0 };

    private static int? Recorded(JsonObject ir) => ir["source"]!["compatibilityLevel"]?.GetValue<int>();

    [Theory]
    [MemberData(nameof(Levels))]
    public void A_folder_declared_at_a_level_claims_what_a_project_at_that_level_claims(int level)
    {
        using var declared = Folder(level);
        using var project = Folder(null, Dsp(170) + Mode(level.ToString(CultureInfo.InvariantCulture)));

        var folder = Generated(declared).Ir;
        var recorded = Generated(project).Ir;

        // Where a reason names the level it names what gave it, which is all that differs.
        var named = Claims(folder)
            .Replace("at the config file's compatibilityLevel, ", "at the project's, ", StringComparison.Ordinal)
            .Replace("the config file's compatibilityLevel is ", "the project's level is ", StringComparison.Ordinal);
        Assert.Equal(Claims(recorded), named);
        Assert.Equal(level, Recorded(folder));
        Assert.Equal("0.49", folder["irVersion"]!.GetValue<string>());
        Assert.Null(Recorded(recorded));

        // The project's level isn't recorded, but a refusal is of the same version.
        var refused = recorded["unknowns"]!.AsArray().Any(u => u!["reason"]!.GetValue<string>() == "refused");
        Assert.Equal(refused, recorded["irVersion"]!.GetValue<string>() == "0.49");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_reason_that_names_the_level_names_the_setting_only_where_the_setting_gave_it(bool declared)
    {
        // At 120 each rowset function is missing and IS NOT NULL may be folded, so every message that names the level is here. The
        // project's is beside a setting that disagrees, which gives nothing. A procedure that reads a missing rowset function
        // returns nothing, as every call fails, so a view over each is read, which the server refuses (decision 0232).
        using var folder = declared ? Folder(120) : Folder(170, Dsp(170) + Mode("120"));
        foreach (var name in new[] { "split", "matched", "opened", "series" })
        {
            folder.File($"db/{name}_view.sql", $"CREATE VIEW dbo.{name}_view AS\n{Readers.Single(r => r.Name == name).Body.TrimEnd(';')};");
            folder.File($"db/{name}_reader.sql", $"CREATE PROCEDURE dbo.{name}_reader AS\nSELECT a FROM dbo.{name}_view;");
        }
        var (at, given) = declared
            ? ("at the config file's compatibilityLevel, 120, SQL Server", "and the config file's compatibilityLevel is 120")
            : ("at the project's, 120, SQL Server", "and the project's level is 120");

        var details = Generated(folder).Ir["unknowns"]!.AsArray().Select(u => u!["detail"]!.GetValue<string>()).ToList();

        static string Runs(int from, string name) => $"so the view cannot be created; raise the database's compatibility level to {from}, or write it without {name}.";
        // What the level refuses as the procedure is created refuses the procedure, which then returns nothing (decision 0232).
        const string Created = "so the procedure cannot be created; raise the database's compatibility level to";
        Assert.Contains(details, d => d.Contains($"dbo.split_view: STRING_SPLIT needs compatibility level 130; {at} doesn't find it (error 208), {Runs(130, "STRING_SPLIT")}", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains($"dbo.matched_view: REGEXP_MATCHES needs compatibility level 170; {at} doesn't find it (error 208), {Runs(170, "REGEXP_MATCHES")}", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains($"AI_GENERATE_CHUNKS needs compatibility level 170; {at} refuses it (error 102), {Created} 170", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains($"dbo.opened_view: OPENJSON needs compatibility level 130; {at} doesn't find it (error 208), {Runs(130, "OPENJSON")}", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains($"OPENJSON WITH needs compatibility level 130; {at} refuses it (error 319 or 102), {Created} 130", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains($"dbo.series_view: GENERATE_SERIES needs compatibility level 160; {at} doesn't find it (error 208), {Runs(160, "GENERATE_SERIES")}", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains($"needs compatibility level 160; {at} refuses it (error 102), {Created} 160", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains($"LEADING, TRAILING or BOTH needs compatibility level 160; {at} refuses it (error 102), {Created} 160", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains(given, StringComparison.Ordinal));
        Assert.DoesNotContain(details, d => d.Contains(declared ? "the project's" : "compatibilityLevel", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_reader_of_the_level_gives_another_answer_below_the_level_it_rests_on()
    {
        // Without this, the test above would pass of a procedure no level changes.
        static string At(string name, int level)
        {
            using var folder = Folder(level);
            folder.File("haruspex.json", Config("db", level).Replace("\"*\"", $"\"{name}\"", StringComparison.Ordinal));
            return Claims(Generated(folder).Ir);
        }

        Assert.Equal(Readers.Select(r => r.Name).Order(StringComparer.Ordinal), From.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, from) in From)
        {
            var latest = At(name, 170);
            Assert.Equal((name, string.Join(' ', HaruspexConfig.CompatibilityLevels.Where(level => level >= from))), (name, string.Join(' ', HaruspexConfig.CompatibilityLevels.Where(level => At(name, level) == latest))));
        }
    }

    [Theory]
    [InlineData(170, true)]
    [InlineData(120, false)]
    public void A_project_s_own_level_wins_and_a_declared_one_that_disagrees_is_said(int declared, bool disagrees)
    {
        using var both = Folder(declared, Dsp(170) + Mode("120"));
        using var alone = Folder(null, Dsp(170) + Mode("120"));

        var (ir, error) = Generated(both);

        Assert.Equal(Claims(Generated(alone).Ir), Claims(ir));
        Assert.Null(Recorded(ir));
        Assert.Equal(disagrees, error.Contains("haruspex.json: warning HAR6050: \"compatibilityLevel\" is 170, but db.sqlproj records 120, the database's own, which is the one used.", StringComparison.Ordinal));
        Assert.Equal(disagrees, error.Contains("HAR6050", StringComparison.Ordinal));
    }

    [Fact]
    public void A_level_the_project_is_sure_of_wins_where_another_setting_isn_t_read()
    {
        const string Doubted = "<ArithAbort>$(FromTheBuildServer)</ArithAbort>";
        using var both = Folder(170, Dsp(170) + Mode("120") + Doubted);
        using var alone = Folder(null, Dsp(170) + Mode("120") + Doubted);

        var (ir, error) = Generated(both);

        Assert.Equal(Claims(Generated(alone).Ir), Claims(ir));
        Assert.Null(Recorded(ir));
        Assert.Contains("warning HAR6050", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<CompatibilityMode>$(FromTheBuildServer)</CompatibilityMode>")]
    [InlineData("")]
    public void A_declared_level_is_used_where_the_project_s_own_isn_t_known(string mode)
    {
        // A level whose CompatibilityMode isn't evaluated isn't known, which reading the project says (HAR1008); a project with no DSP
        // gives none. Either way what the config file declares is the only level there is.
        using var project = Folder(120, (mode.Length > 0 ? Dsp(170) : "") + mode);
        using var folder = Folder(120);

        var (ir, error) = Generated(project);

        Assert.Equal(Claims(Generated(folder).Ir), Claims(ir));
        Assert.Equal(120, Recorded(ir));
        Assert.DoesNotContain("HAR6050", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(170, false)]
    [InlineData(120, true)]
    public void A_package_s_own_level_wins_and_a_declared_one_that_disagrees_is_said(int declared, bool disagrees)
    {
        const string Package = "atelier.dacpac";
        using var folder = new TempDirectory();
        File.Copy(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "atelier", Package), Path.Combine(folder.Path, Package));
        folder.File("haruspex.json", $$"""{ "source": "{{Package}}", "out": "out", "schemas": { "studio": { "include": ["list_pots"] } } }""");
        var (alone, _) = Generated(folder);
        folder.File("haruspex.json", $$"""{ "source": "{{Package}}", "compatibilityLevel": {{declared}}, "out": "out", "schemas": { "studio": { "include": ["list_pots"] } } }""");

        var (ir, error) = Generated(folder);

        Assert.Equal(alone.ToJsonString(), ir.ToJsonString());
        Assert.Equal(disagrees, error.Contains("warning HAR6050: \"compatibilityLevel\" is 120, but atelier.dacpac records 170", StringComparison.Ordinal));
    }

    [Fact]
    public void Several_folders_read_as_one_database_take_the_declared_level()
    {
        using var folder = Folder(120);
        folder.File("more/tables.sql", "CREATE TABLE dbo.u (id int NOT NULL);");
        folder.File("haruspex.json", Config("db", 120).Replace("\"db\"", "[\"db\", \"more\"]", StringComparison.Ordinal));

        var (ir, _) = Generated(folder);

        Assert.Equal(120, Recorded(ir));
        Assert.True(EveryCallFails(ir, "dbo.split"), Claims(ir));
    }

    [Theory]
    [InlineData(null, 120, "none declared to 120")]
    [InlineData(120, 100, "120 to 100")]
    [InlineData(120, null, "120 to none declared")]
    public void Check_fails_when_the_declared_level_changes_though_no_claim_does(int? first, int? second, string change)
    {
        // Nothing the one procedure reads rests on the level, and it is still what every claim assumes.
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/p.sql", "CREATE PROCEDURE dbo.p AS SELECT id FROM dbo.t;");
        folder.File("haruspex.json", Config("db", first));
        Generated(folder);
        folder.File("haruspex.json", Config("db", second));

        var (exitCode, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains($"source.compatibilityLevel: changed from {change}", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zod", HaruspexCli.ZodFileName, false)]
    [InlineData("zod", HaruspexCli.ZodFileName, true)]
    [InlineData("valibot", HaruspexCli.ValibotFileName, false)]
    [InlineData("valibot", HaruspexCli.ValibotFileName, true)]
    public void Each_file_s_header_says_the_declared_level_only_when_there_is_one(string library, string module, bool declared)
    {
        const string Sentence = "Its types assume that the database's compatibility level is 120, as the config file declares.";
        using var folder = Folder(null);
        folder.File("haruspex.json", Config("db", declared ? 120 : null, " \"emit\": [\"LIB\", \"json-schema\", \"mssql\"],").Replace("LIB", library, StringComparison.Ordinal));

        Generated(folder);

        foreach (var file in new[] { module, HaruspexCli.MssqlFileName, HaruspexCli.JsonSchemaFileName })
        {
            // A module's comment wraps a long line, which joined again reads as written.
            var text = File.ReadAllText(Path.Combine(folder.Path, "out", file)).ReplaceLineEndings("\n").Replace("\n// ", " ", StringComparison.Ordinal);
            Assert.True(declared == text.Contains(Sentence, StringComparison.Ordinal), $"{file}: {text[..Math.Min(text.Length, 1500)]}");
        }
    }

    [Fact]
    public void A_folder_given_as_the_baseline_takes_the_declared_level_and_records_it()
    {
        using var folder = Folder(120);
        folder.File("release/tables.sql", Tables);
        folder.File("release/split.sql", "CREATE PROCEDURE dbo.split AS\nSELECT v.value AS a FROM dbo.t AS t CROSS APPLY STRING_SPLIT(t.s, ',') AS v;");
        folder.File("haruspex.json", Config("db", 120, " \"baseline\": \"release\","));

        var (ir, _) = Generated(folder);

        Assert.Equal(120, Recorded(ir));
        Assert.Equal(120, ir["source"]!["baseline"]!["compatibilityLevel"]!.GetValue<int>());
    }

    [Fact]
    public void A_baseline_that_gives_its_own_level_keeps_it_unsaid_beside_a_release_declared_at_another()
    {
        // How docs/configuration.md says to give a release that raises the level: the setting is the release's, not a stale one.
        using var folder = Folder(160);
        folder.File("release/tables.sql", Tables);
        folder.File("release/split.sql", "CREATE PROCEDURE dbo.split AS\nSELECT v.value AS a FROM dbo.t AS t CROSS APPLY STRING_SPLIT(t.s, ',') AS v;");
        folder.File("release/release.sqlproj", $"""
            <Project Sdk="Microsoft.Build.Sql/2.3.0">
              <PropertyGroup><Name>release</Name><DefaultCollation>{Collation}</DefaultCollation>{Dsp(170)}{Mode("120")}</PropertyGroup>
            </Project>
            """);
        folder.File("haruspex.json", Config("db", 160, " \"baseline\": \"release/release.sqlproj\","));

        var (ir, error) = Generated(folder);

        Assert.Equal(160, Recorded(ir));
        Assert.Null(ir["source"]!["baseline"]!["compatibilityLevel"]);

        // The release, at its own 120, doesn't find STRING_SPLIT, so its every call fails and returns nothing (decision 0232); at
        // 160 the result set is returned, so it is in one of the two only.
        Assert.Contains("\"missingBecause\":[{\"rule\":\"not-in-both\"", Claims(ir), StringComparison.Ordinal);
        Assert.DoesNotContain("HAR6050", error, StringComparison.Ordinal);
    }
}

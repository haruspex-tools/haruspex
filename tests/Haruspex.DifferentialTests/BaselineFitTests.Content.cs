using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Mssql;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A JSON parameter's content judged by <c>check --baseline</c> (<see cref="IrFitOptions.Content"/>), held to the server. Each
/// finding quotes a witness: a value the application built against the baseline may send, which the candidate's content refuses.
/// The witness is sent through the baseline's own generated function, whose schema checks it first, to the baseline's procedure,
/// which takes it in each pair here and gives back what it read (a baseline's procedure may fail on a value its content admits: the
/// decision's limitations); then to the candidate's, which must fail on it, or give back something else, as
/// the finding says (docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md). A key the candidate no longer
/// reads is set aside: its witness returns from both, without the key's value. Each error is observed again with <c>ANSI_WARNINGS</c> and
/// <c>ARITHABORT</c> off, a caller's settings the generated function doesn't make.
/// </summary>
public partial class BaselineFitTests
{
    /// <summary>How the candidate ends on a finding's witness: an error, a value read otherwise than the baseline reads it, or the same.</summary>
    private sealed record Witnessed(string Finding, int? Error = null, bool Lost = false, bool LostWithOptionsOff = false);

    /// <summary>A procedure as the application knew it and as the database now defines it, each returning first what it read.</summary>
    private sealed record ContentPair(string Name, string Baseline, string Candidate, Witnessed[] Findings)
    {
        public string Id => Baseline.Split(' ', 4)[2];

        public string Parameter => Regex.Match(Baseline, "@(\\w+)").Groups[1].Value;
    }

    private static readonly ContentPair[] ContentPairs =
    [
        new("a key read strict",
            "CREATE PROCEDURE drift.cj_lines @lines nvarchar(max) AS SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku', qty smallint '$.qty');",
            "CREATE PROCEDURE drift.cj_lines @lines nvarchar(max) AS SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty smallint '$.qty');",
            [
                new("refused: drift.cj_lines parameters[\"@lines\"]<json>.sku: presence changed from optional to always", Error: 13608),
                new("refused: drift.cj_lines parameters[\"@lines\"]<json>[]: became non-null", Error: 13608),
                new("refused: drift.cj_lines parameters[\"@lines\"]<json>[].sku: presence changed from optional to always", Error: 13608),
            ]),
        new("a shorter column",
            "CREATE PROCEDURE drift.cj_cut @lines nvarchar(max) AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku');",
            "CREATE PROCEDURE drift.cj_cut @lines nvarchar(max) AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(10) '$.sku');",
            [
                new("refused: drift.cj_cut parameters[\"@lines\"]<json>.sku: length changed from at most 20 to at most 10", Lost: true),
                new("refused: drift.cj_cut parameters[\"@lines\"]<json>[].sku: length changed from at most 20 to at most 10", Lost: true),
            ]),
        new("a narrower integer",
            "CREATE PROCEDURE drift.cj_range @lines nvarchar(max) AS SELECT qty FROM OPENJSON(@lines) WITH (qty smallint '$.qty');",
            "CREATE PROCEDURE drift.cj_range @lines nvarchar(max) AS SELECT qty FROM OPENJSON(@lines) WITH (qty tinyint '$.qty');",
            [
                new("refused: drift.cj_range parameters[\"@lines\"]<json>.qty: lower bound changed from at least -32768 to at least 0", Error: 244, LostWithOptionsOff: true),
                new("refused: drift.cj_range parameters[\"@lines\"]<json>.qty: upper bound changed from at most 32767 to at most 255", Error: 244, LostWithOptionsOff: true),
                new("refused: drift.cj_range parameters[\"@lines\"]<json>[].qty: lower bound changed from at least -32768 to at least 0", Error: 244, LostWithOptionsOff: true),
                new("refused: drift.cj_range parameters[\"@lines\"]<json>[].qty: upper bound changed from at most 32767 to at most 255", Error: 244, LostWithOptionsOff: true),
            ]),
        new("fewer digits",
            "CREATE PROCEDURE drift.cj_digits @load nvarchar(max) AS SELECT weight FROM OPENJSON(@load) WITH (weight decimal(9, 2) '$.weight');",
            "CREATE PROCEDURE drift.cj_digits @load nvarchar(max) AS SELECT weight FROM OPENJSON(@load) WITH (weight decimal(9, 1) '$.weight');",
            [
                new("refused: drift.cj_digits parameters[\"@load\"]<json>.weight: digits changed from precision 9, scale 2 to precision 9, scale 1", Lost: true),
                new("refused: drift.cj_digits parameters[\"@load\"]<json>[].weight: digits changed from precision 9, scale 2 to precision 9, scale 1", Lost: true),
            ]),
        new("a kind no read keeps at an optional key",
            "CREATE PROCEDURE drift.cj_limits @options nvarchar(max) AS DECLARE @limits nvarchar(max) = JSON_QUERY(@options, '$.limits'); SELECT @limits AS limits;",
            "CREATE PROCEDURE drift.cj_limits @options nvarchar(max) AS DECLARE @limits nvarchar(max) = JSON_VALUE(@options, '$.limits'); SELECT @limits AS limits;",
            [
                new("refused: drift.cj_limits parameters[\"@options\"]<json>.limits: type changed from any JSON object to one of string, number, boolean", Lost: true),
                new("refused: drift.cj_limits parameters[\"@options\"]<json>.limits: type changed from any JSON array to one of string, number, boolean", Lost: true),
            ]),
        new("a kind a strict read fails on at a required key",
            "CREATE PROCEDURE drift.cj_mode @options nvarchar(max) AS DECLARE @mode nvarchar(max) = JSON_QUERY(@options, '$.mode'); SELECT @mode AS mode;",
            "CREATE PROCEDURE drift.cj_mode @options nvarchar(max) AS DECLARE @mode nvarchar(max) = JSON_VALUE(@options, 'strict $.mode'); SELECT @mode AS mode;",
            [
                new("refused: drift.cj_mode parameters[\"@options\"]<json>.mode: presence changed from optional to always", Error: 13608),
                new("refused: drift.cj_mode parameters[\"@options\"]<json>.mode: type changed from any JSON object to one of string, number, boolean", Error: 13623),
                new("refused: drift.cj_mode parameters[\"@options\"]<json>.mode: type changed from any JSON array to one of string, number, boolean", Error: 13623),
            ]),
        new("a parameter first read as JSON",
            "CREATE PROCEDURE drift.cj_plain @options nvarchar(max) AS SELECT @options AS options;",
            "CREATE PROCEDURE drift.cj_plain @options nvarchar(max) AS DECLARE @mode nvarchar(10) = JSON_VALUE(@options, 'strict $.mode'); SELECT @mode AS mode;",
            [
                new("refused: drift.cj_plain parameters[\"@options\"]<json>.mode: added (one of string, number, boolean, nullable)", Error: 13608),
                new("refused: drift.cj_plain parameters[\"@options\"]<json>.mode: type changed from any JSON object to one of string, number, boolean", Error: 13623),
                new("refused: drift.cj_plain parameters[\"@options\"]<json>.mode: type changed from any JSON array to one of string, number, boolean", Error: 13623),
                new("refused: drift.cj_plain parameters[\"@options\"]<json>.mode: length changed from none to at most 4000", Error: 13625),
                new("refused: drift.cj_plain parameters[\"@options\"]<json>: type changed from any JSON array to the object CjPlainOptions", Error: 13608),
                new("refused: drift.cj_plain parameters[\"@options\"]<json>: type changed from string to the object CjPlainOptions", Error: 13609),
            ]),
        new("a number column become a shorter string",
            "CREATE PROCEDURE drift.cj_count @lines nvarchar(max) AS SELECT qty FROM OPENJSON(@lines) WITH (qty int '$.qty');",
            "CREATE PROCEDURE drift.cj_count @lines nvarchar(max) AS SELECT TRY_CAST(qty AS int) AS qty FROM OPENJSON(@lines) WITH (qty varchar(12) '$.qty');",
            [
                new("refused: drift.cj_count parameters[\"@lines\"]<json>.qty: length changed from none to at most 12", Lost: true),
                new("refused: drift.cj_count parameters[\"@lines\"]<json>[].qty: length changed from none to at most 12", Lost: true),
            ]),
        new("a GUID column become a string",
            "CREATE PROCEDURE drift.cj_ref @lines nvarchar(max) AS SELECT ref FROM OPENJSON(@lines) WITH (ref uniqueidentifier '$.ref');",
            "CREATE PROCEDURE drift.cj_ref @lines nvarchar(max) AS SELECT TRY_CAST(ref AS uniqueidentifier) AS ref FROM OPENJSON(@lines) WITH (ref nvarchar(36) '$.ref');",
            [
                new("refused: drift.cj_ref parameters[\"@lines\"]<json>.ref: length changed from none to at most 36", Lost: true),
                new("refused: drift.cj_ref parameters[\"@lines\"]<json>[].ref: length changed from none to at most 36", Lost: true),
            ]),
        new("a coarser date and time",
            "CREATE PROCEDURE drift.cj_coarser @lines nvarchar(max) AS SELECT CONVERT(varchar(30), v, 126) AS v FROM OPENJSON(@lines) WITH (v datetime2(7) '$.v');",
            "CREATE PROCEDURE drift.cj_coarser @lines nvarchar(max) AS SELECT CONVERT(varchar(30), v, 126) AS v FROM OPENJSON(@lines) WITH (v datetime2(0) '$.v');",
            [
                new("refused: drift.cj_coarser parameters[\"@lines\"]<json>.v: is read as datetime2(0) by a WITH column (certain to run), and was read as datetime2(7) by a WITH column (certain to run)", Lost: true),
                new("refused: drift.cj_coarser parameters[\"@lines\"]<json>[].v: is read as datetime2(0) by a WITH column (certain to run), and was read as datetime2(7) by a WITH column (certain to run)", Lost: true),
            ]),
        new("a date become a datetime",
            "CREATE PROCEDURE drift.cj_day @lines nvarchar(max) AS SELECT CONVERT(varchar(30), v, 126) AS v FROM OPENJSON(@lines) WITH (v date '$.v');",
            "CREATE PROCEDURE drift.cj_day @lines nvarchar(max) AS SELECT CONVERT(varchar(30), v, 126) AS v FROM OPENJSON(@lines) WITH (v datetime '$.v');",
            [
                new("refused: drift.cj_day parameters[\"@lines\"]<json>.v: is read as datetime by a WITH column (certain to run), and was read as date by a WITH column (certain to run)", Error: 242, LostWithOptionsOff: true),
                new("refused: drift.cj_day parameters[\"@lines\"]<json>[].v: is read as datetime by a WITH column (certain to run), and was read as date by a WITH column (certain to run)", Error: 242, LostWithOptionsOff: true),
            ]),
        new("a shorter binary",
            "CREATE PROCEDURE drift.cj_bytes @lines nvarchar(max) AS SELECT CONVERT(varchar(110), v, 1) AS v FROM OPENJSON(@lines) WITH (v varbinary(50) '$.v');",
            "CREATE PROCEDURE drift.cj_bytes @lines nvarchar(max) AS SELECT CONVERT(varchar(110), v, 1) AS v FROM OPENJSON(@lines) WITH (v varbinary(4) '$.v');",
            [
                new("refused: drift.cj_bytes parameters[\"@lines\"]<json>.v: is read as varbinary(4) by a WITH column (certain to run), and was read as varbinary(50) by a WITH column (certain to run)", Error: 13613),
                new("refused: drift.cj_bytes parameters[\"@lines\"]<json>[].v: is read as varbinary(4) by a WITH column (certain to run), and was read as varbinary(50) by a WITH column (certain to run)", Error: 13613),
            ]),
        new("a large whole number become a float",
            "CREATE PROCEDURE drift.cj_large @lines nvarchar(max) AS SELECT CAST(CAST(v AS decimal(20, 0)) AS varchar(30)) AS v FROM OPENJSON(@lines) WITH (v bigint '$.v');",
            "CREATE PROCEDURE drift.cj_large @lines nvarchar(max) AS SELECT CAST(CAST(v AS decimal(20, 0)) AS varchar(30)) AS v FROM OPENJSON(@lines) WITH (v float '$.v');",
            [
                new("refused: drift.cj_large parameters[\"@lines\"]<json>.v: is read as float by a WITH column (certain to run), and was read as bigint by a WITH column (certain to run)", Lost: true),
                new("refused: drift.cj_large parameters[\"@lines\"]<json>[].v: is read as float by a WITH column (certain to run), and was read as bigint by a WITH column (certain to run)", Lost: true),
            ]),
        new("a read that becomes certain",
            "CREATE PROCEDURE drift.cj_always @lines nvarchar(max) AS SELECT v FROM OPENJSON(@lines) WITH (v varchar(50) '$.v'); IF @@NESTLEVEL > 9 SELECT v FROM OPENJSON(@lines) WITH (v bit '$.v');",
            "CREATE PROCEDURE drift.cj_always @lines nvarchar(max) AS SELECT v FROM OPENJSON(@lines) WITH (v varchar(50) '$.v'); SELECT v FROM OPENJSON(@lines) WITH (v bit '$.v');",
            [
                new("refused: drift.cj_always parameters[\"@lines\"]<json>.v: is read as bit by a WITH column (certain to run) or varchar(50) by a WITH column (certain to run), and was read as bit by a WITH column or varchar(50) by a WITH column (certain to run)", Error: 245),
                new("refused: drift.cj_always parameters[\"@lines\"]<json>[].v: is read as bit by a WITH column (certain to run) or varchar(50) by a WITH column (certain to run), and was read as bit by a WITH column or varchar(50) by a WITH column (certain to run)", Error: 245),
            ]),
        new("a key no longer read",
            "CREATE PROCEDURE drift.cj_unread @lines nvarchar(max) AS SELECT note, sku FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku', note nvarchar(50) '$.note');",
            "CREATE PROCEDURE drift.cj_unread @lines nvarchar(max) AS SELECT CAST(NULL AS nvarchar(50)) AS note, sku FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku');",
            [
                new("ignored: drift.cj_unread parameters[\"@lines\"]<json>.note: removed (one of string, number, boolean, nullable)", Lost: true),
                new("ignored: drift.cj_unread parameters[\"@lines\"]<json>[].note: removed (one of string, number, boolean, nullable)", Lost: true),
            ]),
    ];

    private static IrDocument ContentModule(Func<ContentPair, string> procedure) =>
        InferProcedure.Infer("drift.*", [("schema.sql", "CREATE SCHEMA drift;"), .. ContentPairs.Select((p, i) => ($"c{i}.sql", procedure(p)))]);

    private static IReadOnlyList<IrFitFinding> ContentFindings(IrDocument baselines, IrDocument candidates) =>
        [.. IrFit.Of(baselines, candidates, new IrFitOptions { Content = true, BaselineInferred = true }).Where(f => f.Change.Path.Contains("<json>", StringComparison.Ordinal))];

    [GeneratedRegex("may send (?<witness>.+?)(, which|, and) ")]
    private static partial Regex Witness();

    private static string WitnessOf(IrFitFinding finding) => Witness().Match(finding.Why).Groups["witness"].Value;

    [Fact]
    public void Each_content_pair_has_the_findings_it_is_written_with()
    {
        var findings = ContentFindings(ContentModule(p => p.Baseline), ContentModule(p => p.Candidate));

        Assert.All(ContentPairs, p => Assert.Equal(
            string.Join('\n', p.Findings.Select(w => w.Finding)), string.Join('\n', findings.Where(f => f.Change.Object == p.Id).Select(f => f.ToString()))));
    }

    /// <summary>
    /// Each witness, sent through the baseline's function: the baseline's procedure takes it, and the candidate's fails on it with
    /// the error the row names, gives back another value than the baseline's (lost), which for a key no longer read is all: nothing fails.
    /// </summary>
    [Fact]
    public async Task Each_witness_is_taken_by_the_baseline_and_failed_on_or_lost_by_the_candidate()
    {
        var token = TestContext.Current.CancellationToken;
        var baselines = ContentModule(p => p.Baseline);
        var findings = ContentFindings(baselines, ContentModule(p => p.Candidate));
        var cases = ContentPairs.SelectMany(p => findings.Where(f => f.Change.Object == p.Id).Zip(p.Findings, (f, w) => (Pair: p, Finding: f, Expected: w))).ToList();
        var calls = cases.Select(c => new GeneratedFunctions.Call(
            c.Finding.ToString(),
            MssqlEmitter.FunctionName(baselines.Objects.Single(o => o.Id == c.Pair.Id).Name),
            new Dictionary<string, object?> { [c.Pair.Parameter] = Argument(baselines, c.Pair, WitnessOf(c.Finding)) })).ToList();

        var before = await GeneratedFunctions.RunAsync(server, baselines, [Schema, .. ContentPairs.Select(p => p.Baseline)], calls, token);
        // One call at a time: a conversion error dooms the transaction the calls share, and every later call fails on it.
        var after = new List<GeneratedFunctions.Response>();
        foreach (var call in calls)
            after.AddRange(await GeneratedFunctions.RunAsync(server, baselines, [Schema, .. ContentPairs.Select(p => p.Candidate)], [call], token));

        Assert.All(cases.Zip(before, after), x =>
        {
            var ((_, finding, expected), was, now) = x;
            Assert.True(was.Error is null, $"{finding}: the baseline failed on {WitnessOf(finding)}: {was.Error}");
            var ends = now.Error is { IsRequestError: true } error ? $"! {error.Number}" : now.Error is { } other ? $"! {other.Name}" : First(now) == First(was) ? "kept" : "lost";
            var meant = expected.Error is { } number ? $"! {number}" : expected.Lost ? "lost" : "kept";
            Assert.True(meant == ends, $"{finding}: {WitnessOf(finding)} gave {ends} ({First(was)} then {First(now)}), not {meant}");
        });
    }

    /// <summary>
    /// Each error a witness gives, given again with the caller's <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off: an error still, or
    /// where the row says so, a value read otherwise than the baseline reads it, which is lost and refused as well.
    /// </summary>
    [Fact]
    public async Task Each_witness_error_is_an_error_or_a_loss_whatever_the_session_s_options()
    {
        const string Off = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";
        var findings = ContentFindings(ContentModule(p => p.Baseline), ContentModule(p => p.Candidate));
        var wrong = new List<string>();
        foreach (var pair in ContentPairs)
        {
            foreach (var (finding, expected) in findings.Where(f => f.Change.Object == pair.Id).Zip(pair.Findings).Where(x => x.Second.Error is not null))
            {
                var call = $"{Off}EXEC {pair.Id} @{pair.Parameter} = N'{WitnessOf(finding).Replace("'", "''", StringComparison.Ordinal)}';";
                var was = await ObservedCall.Run(server, [Schema, pair.Baseline], call);
                var now = await ObservedCall.Run(server, [Schema, pair.Candidate], call);
                var ends = now.Error is { } number ? $"! {number}" : now.Sets.SequenceEqual(was.Sets) ? "kept" : "lost";
                var meant = expected.LostWithOptionsOff ? "lost" : $"! {expected.Error}";
                if (was.Error is not null || ends != meant)
                    wrong.Add($"{finding}: {WitnessOf(finding)} gave {was.Error?.ToString(CultureInfo.InvariantCulture) ?? string.Join(" ", was.Sets)} then {ends} ({string.Join(" ", now.Sets)}), not {meant}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    /// <summary>
    /// A declared baseline against an inferred candidate: the IR keeps no inferred content beside the declaration, so a value the
    /// candidate fails on isn't shown to run on the baseline, and it is said as undecided, not refused. Here it does run there: the
    /// application sends what the declaration allows, which the baseline's lax read takes, and the candidate's strict read now fails
    /// on (13608), under either session's options; so the warning is worth giving.
    /// </summary>
    [Fact]
    public async Task A_declared_baseline_s_value_the_candidate_fails_on_is_undecided_and_may_still_fail()
    {
        const string Lax = "CREATE PROCEDURE drift.cj_quote @options nvarchar(max) AS SELECT JSON_VALUE(@options, '$.speed') AS speed;";
        const string Strict = "CREATE PROCEDURE drift.cj_quote @options nvarchar(max) AS SELECT JSON_VALUE(@options, 'strict $.speed') AS speed;";
        var token = TestContext.Current.CancellationToken;
        var baseline = Declared(Lax, """{ "type": "object", "properties": { "speed": { "type": "string", "maxLength": 20 } } }""");
        var candidate = InferProcedure.Infer("drift.*", ("schema.sql", "CREATE SCHEMA drift;"), ("p.sql", Strict));

        var finding = Assert.Single(ContentFindings(baseline, candidate));
        Assert.Equal("ignored: drift.cj_quote parameters[\"@options\"]<json>.speed: can't be shown either way to take what was sent", finding.ToString());
        var witness = WitnessOf(finding);
        Assert.Equal("{}", witness);

        GeneratedFunctions.Call[] call = [new("declared", MssqlEmitter.FunctionName(baseline.Objects.Single().Name), new Dictionary<string, object?> { ["options"] = JsonDocument.Parse(witness).RootElement.Clone() })];
        var was = Assert.Single(await GeneratedFunctions.RunAsync(server, baseline, [Schema, Lax], call, token));
        var now = Assert.Single(await GeneratedFunctions.RunAsync(server, baseline, [Schema, Strict], call, token));
        Assert.Null(was.Error);
        Assert.Equal(13608, now.Error?.Number);
        foreach (var (procedure, error) in new[] { (Lax, (int?)null), (Strict, 13608) })
            Assert.Equal(error, (await ObservedCall.Run(server, [Schema, procedure], $"SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; EXEC drift.cj_quote @options = N'{witness}';")).Error);
    }

    /// <summary><paramref name="procedure"/>, its <c>@options</c> declared to hold JSON of <paramref name="schema"/> (decision 0143).</summary>
    private static IrDocument Declared(string procedure, string schema)
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA drift;");
        dir.File("db/p.sql", procedure);
        dir.File("schemas/options.schema.json", schema);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        const string Config = """{ "parameters": { "drift.cj_quote.@options": { "jsonSchema": "schemas/options.schema.json" } } }""";
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes(Config), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        return project.Infer(project.Procedures, read.Expected()).Expected();
    }

    /// <summary>The value the function takes: the witness parsed, or its text where the baseline's parameter is a string.</summary>
    private static object Argument(IrDocument baselines, ContentPair pair, string witness) =>
        baselines.Objects.Single(o => o.Id == pair.Id).Parameters.Single().JsonContent is null
            ? witness
            : JsonDocument.Parse(witness).RootElement.Clone();
}

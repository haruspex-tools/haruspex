using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Each number a HAR2108 warning of <c>tests/fixtures/scales</c> or <c>tests/fixtures/waybills</c> names, sent as the warning writes it
/// to its procedure under each of the eight combinations of <c>ANSI_WARNINGS</c>, <c>ARITHABORT</c> and <c>NUMERIC_ROUNDABORT</c>: the
/// column never gives the number sent. Under the default options it gives the number the message says, with no error; with
/// <c>NUMERIC_ROUNDABORT</c> on, a decimal fails or gives NULL instead, and <c>money</c> and <c>real</c> round as before. A number the
/// remedy allows is held under all eight (docs/decisions/0192-a-declared-number-a-read-changes-is-warned-of.md). Observed on SQL Server
/// 2025 RTM-CU10, at compatibility levels 160 and 170 alike.
/// </summary>
public partial class DeclaredRoundingObservationTests(SqlServerFixture server)
{
    /// <summary>
    /// Each warning: its fixture and schema, the procedure and parameter, the value named, the column's type, the number at the column,
    /// what the column gives under the default options (null where the message doesn't say), and a number the remedy allows there.
    /// </summary>
    private static readonly (string Fixture, string Schema, string Procedure, string Parameter, string Witness, string Type, string Sent, string? Held, string Allowed)[] Warnings =
    [
        ("scales", "yard", "charge_fee", "@charge", """{"fee":1.00005}""", "smallmoney", "1.00005", "1.0001", "1.0001"),
        ("scales", "yard", "count_axles", "@load", """{"axles":1.5}""", "decimal(5,0)", "1.5", "2", "2"),
        ("scales", "yard", "read_gauge", "@gauge", """{"reading":0.1}""", "real", "0.1", null, "16777216"),
        ("scales", "yard", "weigh_load", "@load", """{"tonnes":1.005}""", "decimal(5,2)", "1.005", "1.01", "1.01"),
        ("waybills", "ship", "price_parcel", "@quote", """{"price":1.00005}""", "money", "1.00005", "1.0001", "1.0001"),
        ("waybills", "ship", "register_parcel", "@parcel", """{"sender":"aa","recipient":"aa","service":"express","reference":"aaaaaaaaaaaaaaaa","insured":false,"weight":1.0005}""", "decimal(9,3)", "1.0005", "1.001", "1.001"),
        ("waybills", "ship", "weigh", "@parcel", """{"weight":1.0005}""", "decimal(9,3)", "1.0005", "1.001", "1.001"),
    ];

    /// <summary>The eight combinations of the three options, the default first.</summary>
    private static readonly string[] Sessions =
    [
        .. from roundAbort in new[] { "OFF", "ON" }
           from ansiWarnings in new[] { "ON", "OFF" }
           from arithAbort in new[] { "ON", "OFF" }
           select $"SET ANSI_WARNINGS {ansiWarnings}; SET ARITHABORT {arithAbort}; SET NUMERIC_ROUNDABORT {roundAbort}; ",
    ];

    public static TheoryData<string, string, string, string, string, string, string, string?> Changed()
    {
        var data = new TheoryData<string, string, string, string, string, string, string, string?>();
        foreach (var w in Warnings)
            data.Add(w.Fixture, w.Schema, w.Procedure, w.Parameter, w.Witness, w.Type, w.Sent, w.Held);
        return data;
    }

    public static TheoryData<string, string, string, string, string, string, string> Kept()
    {
        var data = new TheoryData<string, string, string, string, string, string, string>();
        foreach (var w in Warnings)
            data.Add(w.Fixture, w.Schema, w.Procedure, w.Parameter, w.Witness.Replace(w.Sent, w.Allowed, StringComparison.Ordinal), w.Type, w.Allowed);
        return data;
    }

    [GeneratedRegex("^\\w+\\.(?<procedure>\\w+)'s (?<parameter>@\\w+) is declared to allow (?<witness>.*?), which the procedure changes: ")]
    private static partial Regex Warning();

    [Theory]
    [InlineData("scales")]
    [InlineData("waybills")]
    public void Each_warning_a_fixture_gives_has_a_row_here_with_the_value_it_names(string fixture)
    {
        var folder = Path.Combine(RepositoryPaths.Fixtures, fixture);
        var project = SqlProject.Load(Path.Combine(folder, "database"));
        var read = ConfigReader.Read(File.ReadAllBytes(Path.Combine(folder, "haruspex.json")), Path.Combine(folder, "haruspex.json"), folder);
        var run = project.Infer(project.Procedures, read.Expected());

        var found = run.Diagnostics
            .Where(d => d.Code.ToString() == "HAR2108")
            .Select(d => (Match: Warning().Match(d.Message), d.Message))
            .Select(m => $"{m.Match.Groups["procedure"].Value} {m.Match.Groups["parameter"].Value} {m.Match.Groups["witness"].Value}"
                + (Warnings.FirstOrDefault(w => w.Procedure == m.Match.Groups["procedure"].Value).Held is { } held && !m.Message.Contains($" to {held} ", StringComparison.Ordinal) ? " (another number)" : ""))
            .Order(StringComparer.Ordinal);
        Assert.Equal(Warnings.Where(w => w.Fixture == fixture).Select(w => $"{w.Procedure} {w.Parameter} {w.Witness}").Order(StringComparer.Ordinal), found);
    }

    [Theory]
    [MemberData(nameof(Changed))]
    public async Task Each_number_a_warning_names_is_never_what_the_column_gives_and_is_rounded_without_an_error_by_default(
        string fixture, string schema, string procedure, string parameter, string witness, string type, string sent, string? held)
    {
        await server.RequireAsync();
        var outcomes = new List<string>();
        foreach (var session in Sessions)
            outcomes.Add((await ObservedCall.Run(server, Setup(fixture, schema), session + Read(schema, procedure, parameter, witness, type, sent))).ToString());

        Assert.DoesNotContain("v: held", outcomes);
        Assert.StartsWith("v: ", outcomes[0], StringComparison.Ordinal);
        Assert.NotEqual("v: null", outcomes[0]);
        if (held is not null)
            Assert.Equal($"v: {held}", outcomes[0]);
    }

    [Theory]
    [MemberData(nameof(Kept))]
    public async Task A_number_the_remedy_allows_is_held_whatever_the_sessions_options(
        string fixture, string schema, string procedure, string parameter, string value, string type, string allowed)
    {
        await server.RequireAsync();
        foreach (var session in Sessions)
            Assert.Equal("v: held", (await ObservedCall.Run(server, Setup(fixture, schema), session + Read(schema, procedure, parameter, value, type, allowed))).ToString());
    }

    /// <summary>
    /// The remedy at <c>real</c>, reading as <c>float</c>: the fixture's <c>float</c> column holds the number a <c>real</c> one rounds,
    /// whatever the options, as it holds every double's shortest text (observed on 8,998 doubles while this was designed).
    /// </summary>
    [Fact]
    public async Task A_float_column_holds_the_number_a_real_one_rounds()
    {
        await server.RequireAsync();
        foreach (var session in Sessions)
            Assert.Equal("v: held", (await ObservedCall.Run(server, Setup("scales", "yard"), session + Read("yard", "log_drift", "@gauge", """{"drift":0.1}""", "float", "0.1"))).ToString());
    }

    /// <summary>
    /// The level doesn't matter: at compatibility levels 160 and 170, under each of the eight sessions, a <c>WITH</c> column of each
    /// type gives the same for each number, and never the number sent.
    /// </summary>
    [Fact]
    public async Task Each_type_changes_a_number_alike_at_levels_160_and_170()
    {
        (string Type, string Sent)[] reads =
        [
            ("decimal(9,2)", "1.005"), ("numeric(9,2)", "-0.125"), ("decimal(5,0)", "2.5"), ("decimal(38,0)", "1.5"), ("decimal(38,10)", "0.12345678901"),
            ("money", "1.00005"), ("smallmoney", "-1.00015"), ("real", "0.1"), ("real", "16777217"),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var seen = new Dictionary<int, List<string>>();
        foreach (var level in server.Levels(160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            await using var connection = await scratch.OpenAsync(token);
            seen[level] = [];
            foreach (var (type, sent) in reads)
            {
                foreach (var session in Sessions)
                {
                    await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The test's own batch.
                    command.CommandText = session + Select($"OPENJSON(N'{{\"v\":{sent}}}') WITH (v {type} '$.v')", type, sent);
#pragma warning restore CA2100
                    seen[level].Add($"{type} {sent} {session}: {await ObservedCall.Read(command, false, token)}");
                }
            }
        }

        Assert.All(seen.Values, s => Assert.Equal(seen[160], s));
        Assert.DoesNotContain(seen[160], s => s.EndsWith(": v: held", StringComparison.Ordinal));
    }

    /// <summary>
    /// The call, its result kept in a table of the column's type, and whether the value there is the number sent, compared on the
    /// server: exactly for a decimal or money, as a double for <c>real</c> and <c>float</c> (a client would print a single 0.1 as
    /// <c>0.1</c>). Else the value, written out.
    /// </summary>
    private static string Read(string schema, string procedure, string parameter, string witness, string type, string sent)
    {
        return $"CREATE TABLE #r (v {type}); INSERT INTO #r EXEC {schema}.{procedure} {parameter} = N'{witness.Replace("'", "''", StringComparison.Ordinal)}'; "
            + Select("#r", type, sent);
    }

    /// <summary>Whether <c>v</c> of <paramref name="from"/> is <paramref name="sent"/>, as <see cref="Read"/> compares it; else its value, written out.</summary>
    private static string Select(string from, string type, string sent)
    {
        var approximate = type is "real" or "float";
        var same = approximate ? $"CAST(v AS float) = CAST(N'{sent}' AS float)" : $"v = CAST(N'{sent}' AS decimal(38,18))";
        var text = approximate ? "CONVERT(varchar(60), CAST(v AS float), 3)" : type.Contains("money", StringComparison.Ordinal) ? "CONVERT(varchar(60), v, 2)" : "CONVERT(varchar(60), v)";
        return $"SELECT CASE WHEN v IS NULL THEN 'null' WHEN {same} THEN 'held' ELSE {text} END AS v FROM {from};";
    }

    /// <summary>A fixture's schema and procedures, each batch alone, without its extended properties.</summary>
    private string[] Setup(string fixture, string schema)
    {
        var batches = new List<string> { $"CREATE SCHEMA {schema};" };
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryPaths.Fixtures, fixture, "database", "procedures"), "*.sql").Order(StringComparer.Ordinal))
            batches.AddRange(File.ReadAllText(file, Encoding.UTF8).Split("\nGO\n", StringSplitOptions.TrimEntries).Where(b => !b.Contains("sp_addextendedproperty", StringComparison.Ordinal)));

        // One procedure of each fixture takes json, which 2022 lacks. The tests here call the others.
        return [.. batches.Where(server.HasAllIn)];
    }
}

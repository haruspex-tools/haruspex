using System.Text;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Each value a HAR2107 warning of <c>tests/fixtures/scales</c> names, a number past a column's range, sent as the warning writes it
/// to its procedure: it fails the call under each session the fixture's declaration allows (<c>ANSI_WARNINGS</c> on, with
/// <c>ARITHABORT</c> on or off), and not with both off, which is why it is warned of only under a declared session; and the remedy in the
/// SQL lets it through under every session
/// (docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md, as amended on 9 Dec 2026). Observed on SQL Server
/// 2025 RTM-CU10.
/// </summary>
public partial class DeclaredRangeObservationTests(SqlServerFixture server)
{
    private static string Folder => Path.Combine(RepositoryPaths.Fixtures, "scales");

    /// <summary>
    /// Each warning the fixture gives: the procedure, its parameter, the value named, the error the call fails with, and the
    /// procedure's text with the warning's remedy in the SQL applied.
    /// </summary>
    private static readonly (string Procedure, string Parameter, string Witness, int Error, string Remedy)[] Warnings =
    [
        ("charge_fee", "@charge", """{"fee":214748.36475}""", 8115,
            "CREATE PROCEDURE yard.charge_fee @charge nvarchar(max) AS SELECT TRY_CONVERT(smallmoney, fee) AS fee FROM OPENJSON(@charge) WITH (fee nvarchar(4000) '$.fee');"),
        ("count_pallets", "@load", """{"pallets":256}""", 244,
            "CREATE PROCEDURE yard.count_pallets @load nvarchar(max) AS SELECT TRY_CONVERT(tinyint, pallets) AS pallets FROM OPENJSON(@load) WITH (pallets nvarchar(4000) '$.pallets');"),
        ("read_gauge", "@gauge", """{"reading":3.4028236e38}""", 8115,
            "CREATE PROCEDURE yard.read_gauge @gauge nvarchar(max) AS SELECT TRY_CONVERT(real, reading) AS reading FROM OPENJSON(@gauge) WITH (reading nvarchar(4000) '$.reading');"),
        ("weigh_load", "@load", """{"tonnes":999.995}""", 8115,
            "CREATE PROCEDURE yard.weigh_load @load nvarchar(max) AS SELECT TRY_CONVERT(decimal(5,2), tonnes) AS tonnes FROM OPENJSON(@load) WITH (tonnes nvarchar(4000) '$.tonnes');"),
    ];

    /// <summary>The sessions the fixture's declaration (<c>ansiWarnings</c> on) allows.</summary>
    private static readonly string[] Declared = ["SET ANSI_WARNINGS ON; SET ARITHABORT ON; ", "SET ANSI_WARNINGS ON; SET ARITHABORT OFF; "];

    private const string BothOff = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";

    public static TheoryData<string, string, string, int> Refused()
    {
        var data = new TheoryData<string, string, string, int>();
        foreach (var (procedure, parameter, witness, error, _) in Warnings)
            data.Add(procedure, parameter, witness, error);
        return data;
    }

    public static TheoryData<string, string, string, string> Remedied()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (procedure, parameter, witness, _, remedy) in Warnings)
            data.Add(procedure, parameter, witness, remedy);
        return data;
    }

    [GeneratedRegex("^yard\\.(?<procedure>\\w+)'s (?<parameter>@\\w+) is declared to allow (?<witness>.*?), which the procedure fails on: ")]
    private static partial Regex Warning();

    [Fact]
    public void Each_range_warning_the_scales_fixture_gives_has_a_row_here_with_the_value_it_names()
    {
        var project = SqlProject.Load(Path.Combine(Folder, "database"));
        var read = ConfigReader.Read(File.ReadAllBytes(Path.Combine(Folder, "haruspex.json")), Path.Combine(Folder, "haruspex.json"), Folder);
        var run = project.Infer(project.Procedures, read.Expected());

        var found = run.Diagnostics
            .Where(d => d.Code.ToString() == "HAR2107")
            .Select(d => Warning().Match(d.Message))
            .Select(m => $"{m.Groups["procedure"].Value} {m.Groups["parameter"].Value} {m.Groups["witness"].Value}");
        Assert.Equal(Warnings.Select(w => $"{w.Procedure} {w.Parameter} {w.Witness}"), found);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Each_value_a_warning_names_fails_the_call_under_the_declared_session_and_not_with_both_options_off(string procedure, string parameter, string witness, int error)
    {
        await server.RequireAsync();
        var call = Call(procedure, parameter, witness);
        foreach (var session in Declared)
            Assert.Equal($" ! {error}", (await ObservedCall.Run(server, Setup(), session + call)).ToString());
        Assert.DoesNotContain("!", (await ObservedCall.Run(server, Setup(), BothOff + call)).ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Remedied))]
    public async Task The_remedy_in_the_sql_lets_a_number_past_the_range_through_whatever_the_sessions_options(string procedure, string parameter, string witness, string remedy)
    {
        await server.RequireAsync();
        var call = Call(procedure, parameter, witness);
        foreach (var session in Declared.Append(BothOff))
            Assert.DoesNotContain("!", (await ObservedCall.Run(server, Setup(procedure, remedy), session + call)).ToString(), StringComparison.Ordinal);
    }

    private static string Call(string procedure, string parameter, string witness) =>
        $"EXEC yard.{procedure} {parameter} = N'{witness.Replace("'", "''", StringComparison.Ordinal)}';";

    /// <summary>The fixture's schema and procedures, each batch alone; with <paramref name="remedied"/>'s text replaced by <paramref name="remedy"/> when given.</summary>
    private string[] Setup(string? remedied = null, string? remedy = null)
    {
        var batches = new List<string> { "CREATE SCHEMA yard;" };
        foreach (var file in Directory.GetFiles(Path.Combine(Folder, "database", "procedures"), "*.sql").Order(StringComparer.Ordinal))
            batches.Add(Path.GetFileNameWithoutExtension(file) == remedied ? remedy ?? "" : File.ReadAllText(file, Encoding.UTF8).Trim());

        // One procedure of the fixture takes json, which 2022 lacks. The tests here call the others.
        return [.. batches.Where(server.HasAllIn)];
    }
}

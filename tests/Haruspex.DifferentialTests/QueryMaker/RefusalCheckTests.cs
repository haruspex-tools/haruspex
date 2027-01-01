using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The checks of what haruspex says of a module's creation, and of the types of every result set.</summary>
public class RefusalCheckTests(SqlServerFixture server)
{
    private const string Warned = "qm.p: its derived table 'd' has no name for column 1, which SQL Server refuses (error 8155), so the procedure cannot be created; name it with AS.";

    private static readonly string[] Checks = ["RefusalCheck.cs", "ReturnedTypes.cs", "ComputedCuts.cs", "Claims.cs", "KnownDifferences.cs", "CaseShape.cs", "CaseReplay.cs", "Batch.cs"];

    [Theory]
    [InlineData(Warned, null, Creation.CreatedThoughWarned)]
    [InlineData(Warned, 8155, Creation.RefusedAsWarned)]
    [InlineData(Warned, 8156, Creation.RefusedForAnotherError)]
    [InlineData("SQL Server refuses to create the procedure qm.p: t has no column x (error 207).", null, Creation.CreatedThoughWarned)]
    [InlineData("qm.p: a and b, which SQL Server refuses (error 402 or 8117), so the procedure cannot be created; convert one.", 8117, Creation.RefusedAsWarned)]
    [InlineData("qm.p: a and b, which SQL Server refuses (error 402, or 8117 at compatibility level 100), so the procedure cannot be created; convert one.", 402, Creation.RefusedAsWarned)]
    [InlineData("qm.p: a and b, which SQL Server refuses (error 402, or 8117 at compatibility level 100), so the procedure cannot be created; convert one.", 8117, Creation.RefusedForAnotherError)]
    [InlineData("qm.p: its FOR BROWSE closes a cursor's query, which SQL Server refuses (error 198 on SQL Server 2022, 16907 on 2025), so the procedure cannot be created; remove FOR BROWSE.", 16907, Creation.RefusedAsWarned)]
    [InlineData("qm.p: its FOR BROWSE closes a cursor's query, which SQL Server refuses (error 198 on SQL Server 2022, 16907 on 2025), so the procedure cannot be created; remove FOR BROWSE.", 198, Creation.RefusedForAnotherError)]
    [InlineData("qm.p: EXCEPT compares values of xml in column 1, which SQL Server refuses (error 5335, or another for the same values), so the procedure cannot be created; convert them.", 206, Creation.RefusedAsWarned)]
    [InlineData("qm.p: EXCEPT compares values of xml in column 1, which SQL Server refuses (error 5335, or another for the same values), so the procedure cannot be created; convert them.", null, Creation.CreatedThoughWarned)]
    [InlineData(null, 8155, Creation.RefusedThoughTyped)]
    [InlineData(null, null, Creation.Created)]
    public void What_the_server_does_with_a_module_is_held_to_what_haruspex_warned(string? warning, int? error, Creation creation) =>
        Assert.Equal(creation, RefusalCheck.Of(warning is null ? [] : [warning], typed: true, error));

    /// <summary>Each smaller form as the error haruspex names and the one the server gives, 0 for none. The module is warned of for 8155 and refused for 130.</summary>
    [Theory]
    // The two faults, each alone.
    [InlineData(true, 8155, 8155, 0, 130)]
    [InlineData(true, 0, 0, 8155, 130, 0, 130, 8155, 8155)]
    [InlineData(true, 8155, 8155, 102, 130)]
    // A wrong number for the fault itself: whatever takes the fault out takes both errors.
    [InlineData(false, 0, 0)]
    [InlineData(false)]
    [InlineData(false, 8155, 130, 0, 0)]
    // One of the two alone, which doesn't show that the other is right.
    [InlineData(false, 8155, 8155, 0, 0)]
    [InlineData(false, 0, 130, 8155, 130)]
    // The server gives a third error, or none though it is warned of.
    [InlineData(false, 8155, 8155, 0, 207)]
    [InlineData(false, 8155, 0, 0, 130)]
    public async Task A_module_refused_for_another_error_has_two_faults_where_two_smaller_ones_show_each(bool two, params int[] smaller)
    {
        Assert.Equal(two, await RefusalCheck.HasTwoFaultsAsync([Warned], 130, Smaller()));

        async IAsyncEnumerable<(IReadOnlyList<string>, int?)> Smaller()
        {
            foreach (var pair in smaller.Chunk(2))
            {
                await Task.Yield();
                yield return (pair[0] == 0 ? [] : [Warned.Replace("8155", pair[0].ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)], pair[1] == 0 ? null : pair[1]);
            }
        }
    }

    [Theory]
    [InlineData("creation: warned of 206, and refused for 130", "creation: warned of 206, and refused for 207", true)]
    [InlineData("creation: warned of 206, and refused for 130", "creation: warned of 402, and refused for 130", false)]
    [InlineData("creation: warned of 206, and refused for 130", "creation: warned of 206, and created", false)]
    [InlineData("creation: warned of 206, and created", "creation: warned of 206, and refused for 130", false)]
    public void A_case_is_shrunk_while_the_error_named_is_not_the_server_s(string signature, string other, bool same) =>
        Assert.Equal(same, RefusalCheck.IsSame(signature, other));

    [Fact]
    public void A_refused_module_haruspex_left_unknown_claimed_nothing() =>
        Assert.Equal(Creation.RefusedAndUnknown, RefusalCheck.Of([], typed: false, 529));

    [Fact]
    public void Haruspex_s_own_warning_is_read_as_one()
    {
        var inferred = Inference.Infer(
            "CREATE PROCEDURE qm.p AS SELECT d.a AS c1 FROM (SELECT 1 AS a, 2) AS d;",
            Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")));

        Assert.Equal(Creation.CreatedThoughWarned, RefusalCheck.Of(inferred.Refusals, typed: false, null));
        Assert.Equal(Creation.RefusedAsWarned, RefusalCheck.Of(inferred.Refusals, typed: false, 8155));
    }

    [Fact]
    public void A_share_of_procedures_holds_a_form_the_server_is_likely_to_refuse_or_its_neighbour()
    {
        // Two fifths of the share a form refused, a fifth its neighbour and two fifths a pair: about 68, 34 and 68, each give or take three deviations.
        var procedures = Enumerable.Range(1, 1000).Select(new Generator(41).Procedure).ToList();

        Assert.InRange(procedures.Count(p => p.Forms.Any(f => f.StartsWith("refused:", StringComparison.Ordinal))), 44, 92);
        Assert.InRange(procedures.Count(p => p.Forms.Any(f => f.StartsWith("neighbour:", StringComparison.Ordinal))), 17, 51);
        Assert.InRange(procedures.Count(p => p.Forms.Any(f => f.StartsWith("pair:", StringComparison.Ordinal))), 44, 92);
    }

    [Fact]
    public async Task A_wrong_type_in_any_result_set_is_found_from_what_the_driver_reports()
    {
        await server.NeedsAnyInAsync(Schema.Script);
        const string Text = "CREATE PROCEDURE qm.p AS SELECT s.code AS c1 FROM qm.station AS s; SELECT s.name AS c1, CAST(1 AS decimal(9, 4)) AS c2 FROM qm.station AS s;";
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        foreach (var batch in Deployer.Batches(Schema.Script).Append(Text))
            await scratch.ExecuteAsync(batch, TestContext.Current.CancellationToken);
        var results = await ProcedureRunner.RunBatchAsync(session, "EXEC qm.p;");
        var inferred = Inference.Infer(Text, Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")));

        Assert.Empty(ReturnedTypes.Differences(inferred.Ir!, inferred.Object!, results, declared: true, Schema.Script, Text));
        var wrong = Falsified.WithType(inferred.Ir!, "nvarchar(40)", "nvarchar(39)");
        var (_, message) = Assert.Single(ReturnedTypes.Differences(wrong, wrong.Objects.Single(), results, declared: true, Schema.Script, Text));
        Assert.Contains("results[1][].c1", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_longer_claim_is_excused_only_of_a_string_cut_out_of_a_computed_column()
    {
        await server.NeedsAnyInAsync(Schema.Script);
        // kind_name is computed: haruspex doesn't follow its collation, so a cut of it is claimed as long as any collation
        // makes it. A cut of serial is claimed exactly.
        const string Text = "CREATE PROCEDURE qm.p AS SELECT SUBSTRING(i.kind_name, 4, 5) AS c1, SUBSTRING(i.serial, 4, 5) AS c2, i.kind_name AS c3 FROM qm.instrument AS i;";
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        foreach (var batch in Deployer.Batches(Schema.Script).Append(Text))
            await scratch.ExecuteAsync(batch, TestContext.Current.CancellationToken);
        var results = await ProcedureRunner.RunBatchAsync(session, "EXEC qm.p;");
        var described = await Batch.DescribeAsync(session, "qm.p", TestContext.Current.CancellationToken);
        var inferred = Inference.Infer(Text, Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")), Schema.Script, declared: true);
        string[] Broken(Ir.IrDocument ir) =>
        [
            .. ReturnedTypes.Differences(ir, ir.Objects.Single(), results, declared: true, Schema.Script, Text).Select(d => d.Message),
            .. Batch.TypeDifferences(ir, ir.Objects.Single(), described, declared: true, Schema.Script, Text).Select(d => d.Message),
        ];

        Assert.Equal(["varchar(11)", "varchar(5)", "varchar(11)"], IrNavigation.Fields(inferred.Ir!).Select(f => Assert.IsType<Ir.IrScalar>(f.Type).Sql));
        Assert.Equal(["varchar(5)", "varchar(5)", "varchar(11)"], [described["c1"], described["c2"], described["c3"]]);
        Assert.Empty(Broken(inferred.Ir!));
        Assert.Equal(2, Broken(Falsified.WithType(inferred.Ir!, "varchar(5)", "varchar(6)")).Length);
        Assert.All(Broken(Falsified.WithType(inferred.Ir!, "varchar(11)", "varchar(12)")), m => Assert.Contains("c3", m, StringComparison.Ordinal));
        Assert.Equal(4, Broken(Falsified.WithType(inferred.Ir!, "varchar(11)", "varchar(4)")).Length);
    }

    [Theory]
    [InlineData("SELECT LEFT(i.kind_name, 3) AS c1", "c1")]
    [InlineData("SELECT UPPER(IIF(1 = 1, i.kind_name, NULL)) AS c1", "c1")]
    [InlineData("WITH q AS (SELECT i.kind_name AS w FROM qm.instrument AS i) SELECT RIGHT(q.w, 3) AS c1 FROM q; SELECT 1 AS c2", "c1")]
    [InlineData("SELECT i.kind_name AS c1", "")]
    [InlineData("SELECT LEFT(i.serial, 3) AS c1, i.kind_name AS c2", "")]
    [InlineData("SELECT LEN(i.kind_name) AS c1, REPLACE(i.kind_name, 'a', 'b') AS c2", "")]
    public void The_strings_cut_out_of_a_computed_column_are_found_in_the_text(string query, string columns) =>
        Assert.Equal(columns, string.Join(' ', ComputedCuts.Of(Schema.Script, $"CREATE PROCEDURE qm.p AS {query} FROM qm.instrument AS i;")));

    [Fact]
    public void The_checks_name_no_part_of_haruspex_but_its_ir()
    {
        // The oracle must not agree with inference by sharing its code. Haruspex.Collections holds only the IR's containers.
        var root = Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests");
        var checks = Directory.EnumerateFiles(Path.Combine(root, "Validation"), "*.cs")
            .Concat(Checks.Select(f => Path.Combine(root, "QueryMaker", f)))
            .Append(Path.Combine(root, "Server", "ProcedureRunner.cs"));
        var shared = checks
            .SelectMany(f => Regex.Matches(string.Join('\n', File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))), @"\bHaruspex\.(?!Ir\b|Collections\b|DifferentialTests\b)\w+").Select(m => $"{Path.GetFileName(f)}: {m.Value}"))
            .ToList();

        Assert.True(shared.Count == 0, string.Join("\n", shared));
    }
}

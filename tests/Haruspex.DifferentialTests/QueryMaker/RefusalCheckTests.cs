using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The checks of what haruspex says of a module's creation, and of the types of every result set.</summary>
public class RefusalCheckTests(SqlServerFixture server)
{
    private const string Warned = "qm.p: its derived table 'd' has no name for column 1, which SQL Server refuses (error 8155), so the procedure cannot be created; name it with AS.";

    private static readonly string[] Checks = ["RefusalCheck.cs", "ReturnedTypes.cs", "Claims.cs", "KnownDifferences.cs", "CaseShape.cs", "CaseReplay.cs", "Batch.cs"];

    [Theory]
    [InlineData(Warned, null, Creation.CreatedThoughWarned)]
    [InlineData(Warned, 8155, Creation.RefusedAsWarned)]
    [InlineData(Warned, 8156, Creation.RefusedForAnotherError)]
    [InlineData("SQL Server refuses to create the procedure qm.p: t has no column x (error 207).", null, Creation.CreatedThoughWarned)]
    [InlineData("qm.p: a and b, which SQL Server refuses (error 402 or 8117), so the procedure cannot be created; convert one.", 8117, Creation.RefusedAsWarned)]
    [InlineData("qm.p: a and b, which SQL Server refuses (error 402, or 8117 at compatibility level 100), so the procedure cannot be created; convert one.", 402, Creation.RefusedAsWarned)]
    [InlineData("qm.p: a and b, which SQL Server refuses (error 402, or 8117 at compatibility level 100), so the procedure cannot be created; convert one.", 8117, Creation.RefusedForAnotherError)]
    [InlineData(null, 8155, Creation.RefusedThoughTyped)]
    [InlineData(null, null, Creation.Created)]
    public void What_the_server_does_with_a_module_is_held_to_what_haruspex_warned(string? warning, int? error, Creation creation) =>
        Assert.Equal(creation, RefusalCheck.Of(warning is null ? [] : [warning], typed: true, error));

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
        var procedures = Enumerable.Range(1, 1000).Select(new Generator(41).Procedure).ToList();

        Assert.InRange(procedures.Count(p => p.Forms.Any(f => f.StartsWith("refused:", StringComparison.Ordinal))), 50, 110);
        Assert.InRange(procedures.Count(p => p.Forms.Any(f => f.StartsWith("neighbour:", StringComparison.Ordinal))), 25, 75);
        Assert.InRange(procedures.Count(p => p.Forms.Any(f => f.StartsWith("pair:", StringComparison.Ordinal))), 25, 75);
    }

    [Fact]
    public async Task A_wrong_type_in_any_result_set_is_found_from_what_the_driver_reports()
    {
        const string Text = "CREATE PROCEDURE qm.p AS SELECT s.code AS c1 FROM qm.station AS s; SELECT s.name AS c1, CAST(1 AS decimal(9, 4)) AS c2 FROM qm.station AS s;";
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        foreach (var batch in Deployer.Batches(Schema.Script).Append(Text))
            await scratch.ExecuteAsync(batch, TestContext.Current.CancellationToken);
        var results = await ProcedureRunner.RunBatchAsync(session, "EXEC qm.p;");
        var inferred = Inference.Infer(Text, Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")));

        Assert.Empty(ReturnedTypes.Differences(inferred.Ir!, inferred.Object!, results, declared: true));
        var wrong = Falsified.WithType(inferred.Ir!, "nvarchar(40)", "nvarchar(39)");
        var (_, message) = Assert.Single(ReturnedTypes.Differences(wrong, wrong.Objects.Single(), results, declared: true));
        Assert.Contains("results[1][].c1", message, StringComparison.Ordinal);
    }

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

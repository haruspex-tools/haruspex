using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The list of cases in <c>cases/</c>: how one is read, when a finding is one of them, and their replay on the server.</summary>
public class KnownCaseTests(SqlServerFixture server)
{
    private const string Open = """
        -- claim: claim results[0][].c*: a non-null value
        -- status: open
        -- reason: an outer join's column is taken as its table declares it
        -- server: one row, NULL
        SET QUOTED_IDENTIFIER ON;
        GO
        CREATE SCHEMA qm;
        GO
        CREATE TABLE qm.crate
        (
            crate_id int NOT NULL
        );
        GO
        INSERT INTO qm.crate (crate_id) VALUES (7);
        GO
        CREATE PROCEDURE qm.p0001
        AS
        SET NOCOUNT ON;
        SELECT t2.crate_id AS c1 FROM qm.crate AS t1 LEFT JOIN qm.crate AS t2 ON t2.crate_id > t1.crate_id;
        GO
        EXEC qm.p0001;
        """;

    [Fact]
    public void A_case_is_read_with_its_header_its_schema_and_its_call()
    {
        var known = KnownCase.Parse("left-join", Open);

        Assert.Equal("claim results[0][].c*: a non-null value", known.Claim);
        Assert.True(known.IsOpen);
        Assert.Equal("one row, NULL", known.Server);
        Assert.Contains("CREATE TABLE qm.crate", known.Schema, StringComparison.Ordinal);
        Assert.DoesNotContain("INSERT", known.Schema, StringComparison.Ordinal);
        Assert.Equal("qm.p0001", known.Procedure);
        Assert.StartsWith("EXEC qm.p0001", known.Call, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-- reason: an outer join's column is taken as its table declares it", "-- reason:")]
    [InlineData("-- server: one row, NULL", "-- server:")]
    [InlineData("-- status: open", "-- status: perhaps")]
    public void A_case_without_its_reason_its_answer_or_a_status_is_refused(string line, string instead) =>
        Assert.Throws<FormatException>(() => KnownCase.Parse("bad", Open.Replace(line, instead, StringComparison.Ordinal)));

    [Fact]
    public void A_shrunk_finding_is_a_case_once_its_reason_and_the_servers_answer_are_written()
    {
        var procedure = new Generator(21).Procedure(1);
        var finding = new Finding("claim results: 1 result set(s)", "qm.p0001 results: broke", procedure, procedure.Body, DataMaker.Sets(21)[1], Arguments.For(procedure, 21));
        var script = finding.Script(21);

        Assert.Throws<FormatException>(() => KnownCase.Parse("new", script));
        var known = KnownCase.Parse("new", script.Replace("-- reason:", "-- reason: because", StringComparison.Ordinal).Replace("-- server:", "-- server: 5", StringComparison.Ordinal));

        Assert.Equal(finding.Signature, known.Claim);
        Assert.Equal(procedure.Text.Trim(), known.Create.Trim());
    }

    [Fact]
    public void A_finding_the_time_cut_short_is_not_judged_only_when_an_open_case_breaks_its_claim_or_it_may_have_two_faults()
    {
        var procedure = new Generator(21).Procedure(1);
        Finding Broke(string claim) => new(claim, "broke", procedure, procedure.Body, DataMaker.Sets(21)[1], []);
        var open = KnownCase.Parse("left-join", Open);
        var report = new BatchReport(21);
        // The first was shrunk in time, to another shape than the case's; the second in part; the third and the last not at all.
        report.Findings.AddRange([
            Broke("claim results[0][].c*: a non-null value") with { Shrunk = true },
            Broke("claim results[1][].c*: a non-null value") with { Shrunk = true, CutShort = true },
            Broke("claim results[2][].c*: a non-null value"),
            Broke("claim results[0]: at most one row"),
            // Shrunk, it may turn out to be a procedure of two faults.
            Broke("creation: warned of 206, and refused for 130"),
            Broke("creation: warned of 207, and refused for 130") with { Shrunk = true },
            Broke("creation: warned of 206, and created"),
        ]);

        report.SetApartNotJudged([open, open with { IsOpen = false, Claim = "claim results[0]: at most one row" }]);

        Assert.Equal(["claim results[0][].c*: a non-null value", "claim results[0]: at most one row", "creation: warned of 207, and refused for 130", "creation: warned of 206, and created"], report.Findings.Select(f => f.Signature));
        Assert.Equal(["claim results[1][].c*: a non-null value", "claim results[2][].c*: a non-null value", "creation: warned of 206, and refused for 130"], report.NotJudged.Select(f => f.Signature));
        Assert.Contains("not judged, for lack of time (an open case breaks the same claim, or the module may have two faults) 3", report.Summary(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_shape_with_other_names_literals_and_tables_is_the_same_case()
    {
        var other = Open.Replace("crate", "barrel", StringComparison.Ordinal).Replace("t1", "t8", StringComparison.Ordinal).Replace("c1", "c4", StringComparison.Ordinal);

        Assert.Equal(CaseShape.Of(Open), CaseShape.Of(other));
    }

    [Fact]
    public void A_parameter_counts_in_a_shape_only_where_the_body_reads_it()
    {
        static string Case(string parameter, string item) =>
            $"CREATE PROCEDURE qm.p0002{parameter}\nAS\nSET NOCOUNT ON;\nSELECT {item} AS c1;\nGO\nEXEC qm.p0002;\n";

        Assert.Equal(CaseShape.Of(Case("", "0")), CaseShape.Of(Case("\n    @a1 int,\n    @a2 nvarchar(40)", "7")));
        Assert.Equal(CaseShape.Of(Case("\n    @a1 int", "@a1")), CaseShape.Of(Case("\n    @a1 date,\n    @a2 int", "@a2")));
        Assert.NotEqual(CaseShape.Of(Case("\n    @a1 int", "@a1")), CaseShape.Of(Case("\n    @a1 bigint", "@a1")));
    }

    [Theory]
    // Another join, another column type, another function: each may be another cause, so each is a new finding.
    [InlineData("LEFT JOIN", "FULL JOIN")]
    [InlineData("crate_id int NOT NULL", "crate_id bigint NOT NULL")]
    [InlineData("SELECT t2.crate_id AS", "SELECT ABS(t2.crate_id) AS")]
    [InlineData("SELECT t2.crate_id AS", "SELECT CAST(t2.crate_id AS bigint) AS")]
    public void Another_shape_is_never_taken_for_a_known_case(string from, string to) =>
        Assert.NotEqual(CaseShape.Of(Open), CaseShape.Of(Open.Replace(from, to, StringComparison.Ordinal)));

    [Fact]
    public async Task Every_open_case_still_fails_and_every_fixed_one_passes()
    {
        // Each case is replayed over the maker's own tables, one of which has a column of the type json.
        await server.NeedsAsync(ServerFeature.JsonType);
        await using var scratch = await server.ScratchAsync(Inference.Collation);
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        var wrong = new List<string>();
        foreach (var known in KnownCase.All)
        {
            if (await CaseReplay.WhatIsWrongAsync(session, known, Inference.Infer) is { } why)
                wrong.Add($"{known.Name}: {why}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public async Task An_open_case_that_starts_passing_and_a_fixed_one_that_fails_are_both_reported()
    {
        // The case is typed rightly, so as an open case it passes; with the NULL reasons taken out of the IR it fails.
        await using var scratch = await server.ScratchAsync(Inference.Collation);
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        var open = KnownCase.Parse("left-join", Open);
        var closed = KnownCase.Parse("left-join", Open.Replace("status: open", "status: fixed", StringComparison.Ordinal));
        static Inferred NeverNull(string text, string folder, string schema, bool declared) =>
            Inference.Infer(text, folder, schema, declared) is { Ir: { } ir } inferred ? inferred with { Ir = Falsified.NeverNull(ir) } : throw new InvalidOperationException();

        Assert.Null(await CaseReplay.WhatIsWrongAsync(session, open, NeverNull));
        Assert.Contains("passes now", await CaseReplay.WhatIsWrongAsync(session, open, Inference.Infer), StringComparison.Ordinal);
        Assert.Null(await CaseReplay.WhatIsWrongAsync(session, closed, Inference.Infer));
        Assert.Contains("fails again", await CaseReplay.WhatIsWrongAsync(session, closed, NeverNull), StringComparison.Ordinal);
    }
}

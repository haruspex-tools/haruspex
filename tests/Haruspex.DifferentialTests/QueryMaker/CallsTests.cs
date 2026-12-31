using System.Text.RegularExpressions;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The calls the generator writes (<c>Generator.Calls.cs</c>), and what the shrinker does with the strings and procedures they run.</summary>
public partial class CallsTests
{
    [Fact]
    public void A_string_doubles_each_quote_of_the_statement_it_holds_at_every_depth()
    {
        var inner = Node.Of(Role.Statement, null, "SELECT ", Node.Expr(Family.String, "N'a'"), " AS c1;");

        Assert.Equal("N'SELECT N''a'' AS c1;'", Node.Quoted(inner).ToString());
        Assert.Equal("N'EXEC (N''SELECT N''''a'''' AS c1;'');'", Node.Quoted(Node.Of(Role.Statement, null, "EXEC (", Node.Quoted(inner), ");")).ToString());
    }

    [Fact]
    public void The_shrinker_makes_a_statement_inside_a_string_smaller_and_puts_it_in_place_of_its_call()
    {
        var items = Node.List("", ", ", "", [Node.Text("N'a' AS c1"), Node.Text("2 AS c2")]);
        var call = Node.Of(Role.Statement, null, "EXEC (", Node.Quoted(Node.Of(Role.Statement, null, "SELECT ", items, ";")), ");");

        var smaller = Shrinker.Smaller(call).Select(n => n.ToString()).ToList();

        Assert.Contains("SELECT N'a' AS c1, 2 AS c2;", smaller);
        Assert.Contains("EXEC (N'SELECT N''a'' AS c1;');", smaller);
    }

    [Fact]
    public void Every_schema_has_procedures_to_call_the_same_for_the_same_seed()
    {
        for (var seed = 1; seed <= 20; seed++)
        {
            var schema = SchemaMaker.For(seed);

            Assert.InRange(schema.Callees.Count, 1, 2);
            Assert.Equal(schema.Script, SchemaMaker.For(seed).Script);
            Assert.All(schema.Callees, c => Assert.Contains($"CREATE PROCEDURE {c.Name}\n", schema.Script, StringComparison.Ordinal));
        }

        Assert.Contains(Enumerable.Range(1, 60).SelectMany(s => SchemaMaker.For(s).Callees), c => !c.ReturnsRows);
        Assert.Contains(Enumerable.Range(1, 60).SelectMany(s => SchemaMaker.For(s).Callees), c => c.Script.Contains("\nELSE\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_procedure_itself_is_asked_about()
    {
        const string Called = "CREATE SCHEMA qm;\nGO\nCREATE PROCEDURE qm.callee1\nAS\nSELECT 1 AS c1;\nGO\n";
        var inferred = Inference.Infer("CREATE PROCEDURE qm.p0001\nAS\nEXEC qm.callee1;\n", Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")), Called, declared: false);

        Assert.True(inferred.Typed);
        Assert.Equal("qm.p0001", inferred.Object!.Id);
    }

    [Fact]
    public void A_string_names_no_parameter_it_isn_t_given()
    {
        var alone = Enumerable.Range(1, 1000).Select(new Generator(31).Procedure).SelectMany(p => AloneString().Matches(p.Text)).ToList();

        Assert.NotEmpty(alone);
        Assert.All(alone, m => Assert.DoesNotContain("@a", m.Value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_finding_drops_the_procedures_it_does_not_call_and_shrinks_the_one_it_does()
    {
        var schema = Enumerable.Range(1, 200).Select(SchemaMaker.For).First(s => s.Callees.Count == 2 && s.Callees[1].Script.Contains("\nELSE\n", StringComparison.Ordinal));
        var data = DataMaker.Sets(5, schema)[0];

        // Fails for as long as what it calls still selects, whatever else is there.
        var (_, shrunk, _) = await Shrinker.ShrinkAsync(Node.Text("EXEC qm.callee2;"), data,
            (_, d) => Task.FromResult(d.Schema.Callees.Any(c => c.Name == "qm.callee2" && c.Script.Contains("SELECT", StringComparison.Ordinal))), budget: 5000);

        var left = Assert.Single(shrunk.Schema.Callees);
        Assert.Equal("qm.callee2", left.Name);
        Assert.DoesNotContain("IF ", left.Script, StringComparison.Ordinal);
        Assert.InRange(shrunk.Schema.Tables.Count, 0, 1);
    }

    [Fact]
    public void A_case_s_shape_holds_what_it_calls_and_what_its_strings_run()
    {
        static string Script(string callee, string body) =>
            $"CREATE SCHEMA qm;\nGO\nCREATE PROCEDURE qm.callee1\nAS\nSET NOCOUNT ON;\n{callee}\nGO\nINSERT INTO qm.t (a) VALUES (1);\nGO\nCREATE PROCEDURE qm.p0001\nAS\nSET NOCOUNT ON;\n{body}\nGO\nEXEC qm.p0001;\n";
        var one = CaseShape.Of(Script("SELECT 1 AS c1;", "EXEC (N'SELECT N''a'' AS c1;');"));

        Assert.Equal(one, CaseShape.Of(Script("SELECT 2 AS c1;", "EXEC (N'SELECT N''b'' AS c2;');")));
        Assert.NotEqual(one, CaseShape.Of(Script("SELECT NULL AS c1;", "EXEC (N'SELECT N''a'' AS c1;');")));
        Assert.NotEqual(one, CaseShape.Of(Script("SELECT 1 AS c1;", "EXEC (N'SELECT UPPER(N''a'') AS c1;');")));
        Assert.DoesNotContain("INSERT", one, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\bEXEC \(N'(?:[^']|'')*'\)")]
    private static partial Regex AloneString();
}

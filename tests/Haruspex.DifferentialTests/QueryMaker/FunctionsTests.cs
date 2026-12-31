using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The functions the generator calls: that they are all those haruspex says it models, and that the server takes each call.</summary>
public partial class FunctionsTests(SqlServerFixture server)
{
    private static readonly string[] GeneratorFiles = ["Generator.cs", "Generator.Calls.cs", "Generator.Forms.cs", "Generator.Writes.cs"];

    private static IEnumerable<(Family Family, string Template)> Templates => Families.All.SelectMany(f => Functions.For(f).Select(t => (f, t)));

    [Fact]
    public void Every_function_the_coverage_page_says_is_modelled_is_called_or_excused()
    {
        var folder = Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests", "QueryMaker");
        var written = string.Join("\n", Templates.Select(t => t.Template)
            .Concat(GeneratorFiles.SelectMany(f => File.ReadLines(Path.Combine(folder, f))).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))));
        bool Called(string name) => Regex.IsMatch(written, $@"(?<![\w@.]){Regex.Escape(name)}(?!\w)", RegexOptions.CultureInvariant);

        var page = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "coverage.md"));
        var functions = page[page.IndexOf("\n## Built-in functions", StringComparison.Ordinal)..page.IndexOf("\n## Statements, queries", StringComparison.Ordinal)];
        var modelled = FunctionRow().Matches(functions).Where(m => !m.Groups[2].Value.Contains("not modelled", StringComparison.Ordinal)).Select(m => m.Groups[1].Value).Distinct().ToList();

        Assert.True(modelled.Count > 250, $"The page's rows weren't read: {modelled.Count} functions.");
        var missing = modelled.Where(n => !Called(n) && !Functions.Excused.ContainsKey(n)).ToList();
        Assert.True(missing.Count == 0, "Neither called nor excused: " + string.Join(", ", missing));
        var stale = Functions.Excused.Where(e => e.Value != "not modelled" && Templates.Any(t => Regex.IsMatch(t.Template, $@"(?<![\w@.]){Regex.Escape(e.Key)}\("))).Select(e => e.Key).ToList();
        Assert.True(stale.Count == 0, "Excused, though called: " + string.Join(", ", stale));
    }

    [GeneratedRegex(@"^\| `([^`]+)` \| (.+)$", RegexOptions.Multiline)]
    private static partial Regex FunctionRow();

    [Fact]
    public async Task The_server_takes_every_call()
    {
        // Each hole filled with a NULL of its family, with its first literal, and JSON with the json type, which some functions refuse
        // though they take JSON as text (8116).
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        await using (var set = session.Command(CallerSession.Set))
            await set.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var refused = new List<string>();
        foreach (var (family, template) in Templates)
        {
            foreach (var fill in Enum.GetValues<Fill>())
            {
                var call = Hole().Replace(template, m => (fill, Functions.Holes(m.Groups[1].Value[0], family)[0]) switch
                {
                    (Fill.JsonType, Family.Json) when m.Groups[1].Value == "J" => "CAST(N'[1]' AS json)",
                    (Fill.Null, var f) => $"CAST(NULL AS {f.NullType()})",
                    var (_, f) => Literals.For(f)[0],
                });
                try
                {
                    await ProcedureRunner.RunBatchAsync(session, $"SELECT {call} AS c1;");
                    if (!server.HasAllIn(call))
                        refused.Add($"{call}: taken, by a server said to lack what it uses");
                }
                catch (SqlException e) when (server.HasAllIn(call))
                {
                    refused.Add($"{call}: {e.Number} {e.Message}");
                }
                catch (SqlException)
                {
                    // Refused, as what uses something the server lacks must be.
                }
            }
        }

        Assert.True(refused.Count == 0, string.Join("\n", refused));
    }

    private enum Fill
    {
        Null,
        Literal,
        JsonType,
    }

    [GeneratedRegex(@"\{(.)\}")]
    private static partial Regex Hole();
}

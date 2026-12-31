using System.Globalization;
using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Mssql;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The database module end to end: every run of every fixture calls its procedure through the function haruspex generates for
/// it, through the mssql driver, as an application does, and the function must return without a failure. So the parameters'
/// schema accepts what the run sends, the driver's types bind it, and every result set and <c>OUTPUT</c> parameter passes its
/// schema (a <c>ResultError</c> otherwise). The one exception is a run that gives an <c>OUTPUT</c> parameter the function leaves
/// out, which the function must refuse
/// (docs/decisions/0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md).
/// </summary>
/// <remarks>
/// A run's arguments are written for SqlClient (<c>runs.json</c>, read by <c>RunFile</c>); here each is turned into the form the
/// parameters' schema takes: a date or time as the ISO 8601 string of its type's form, a <c>bigint</c> past 2^53 as a
/// JavaScript bigint, a parameter declared to hold JSON as the value its text holds. Runs without a setup only read, so a fixture's are made in one transaction; a run with a setup writes,
/// so it has its own. What the driver gives the functions is also what the conformance kit says it gives (<see cref="KitViewAsync"/>).
/// </remarks>
public class GeneratedFunctionTests(SqlServerFixture server)
{
    public static TheoryData<string> Fixtures { get; } = [.. Runs.Fixtures];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public Task Every_run_returns_through_its_generated_function(string fixture) => EveryRun(fixture, valibot: false);

    /// <summary>The same, with the Valibot module beside the functions, as <c>"emit": ["valibot", "mssql"]</c> writes it.</summary>
    [Theory]
    [MemberData(nameof(Fixtures))]
    public Task Every_run_returns_through_its_generated_function_over_the_valibot_module(string fixture) => EveryRun(fixture, valibot: true);

    private async Task EveryRun(string fixture, bool valibot)
    {
        var document = Fixture.Named(fixture).Ir;
        var runs = (await server.RunsAsync(fixture)).ToList();
        var batches = new List<(IReadOnlyList<string> Setup, List<ProcedureRun> Runs)> { ([], [.. runs.Where(r => r.Setup is null)]) };
        batches.AddRange(runs.Where(r => r.Setup is not null).Select(r => ((IReadOnlyList<string>)[r.Setup!], new List<ProcedureRun> { r })));

        // A run the function refuses gets nothing from the driver to compare.
        var recorded = valibot
            ? []
            : RecordedRowsTests.Recorded(fixture)
                .SelectMany(r => r)
                .Where(r => runs.Contains(r) && !NotAsRecorded.ContainsKey(r.Name) && LeftOutButGiven(document.Objects.Single(o => o.Id == r.Procedure), r).Count == 0)
                .ToDictionary(r => r.Name, StringComparer.Ordinal);
        var returned = new List<(ProcedureRun Run, JsonElement Sets)>();
        var failed = new List<string>();
        foreach (var (setup, batch) in batches.Where(b => b.Runs.Count > 0))
        {
            var calls = batch.Select(r => Call(document.Objects.Single(o => o.Id == r.Procedure), r) with { Sets = recorded.ContainsKey(r.Name) }).ToList();
            var responses = await GeneratedFunctions.RunAsync(server, document, setup, calls, TestContext.Current.CancellationToken, valibot: valibot);
            foreach (var (run, response) in batch.Zip(responses))
            {
                var refused = LeftOutButGiven(document.Objects.Single(o => o.Id == run.Procedure), run);
                if (refused.Count == 0)
                {
                    if (response.Error is { } error)
                    {
                        failed.Add($"{run.Name}: {error.Name}: {error.Message}");
                    }
                }
                else if (response.Error is not { Name: "HaruspexParameterError" } refusal || !refused.All(p => refusal.Message.Contains($"{p}: Must be left out", StringComparison.Ordinal)))
                {
                    failed.Add($"{run.Name}: gives {string.Join(", ", refused)}, which the function leaves out, and wasn't refused for it: {response.Error?.Message ?? "it returned"}");
                }
            }

            returned.AddRange(responses.Where(r => r.Sets is not null).Select(r => (recorded[r.Name], r.Sets!.Value)));
        }

        Assert.True(failed.Count == 0, string.Join("\n", failed));
        Assert.Equal(recorded.Count, returned.Count);
        if (returned.Count > 0)
            await KitViewAsync(fixture, returned);
    }

    /// <summary>The recorded runs that return something else here than where they were recorded, each with the reason.</summary>
    private static readonly Dictionary<string, string> NotAsRecorded = new(StringComparer.Ordinal)
    {
        ["fittings: contacts"] = "Its masks show to the login the rows are recorded with, and not to the one that calls the functions.",
        ["funcs: transaction_state, outside a transaction"] = "The functions are called in a transaction.",
    };

    /// <summary>
    /// The conformance kit gives a backend what the mssql driver would, worked out from the recorded rows alone (the IR package's
    /// <c>lib/views.mjs</c>): for every recorded run, the very values the driver gave the function.
    /// </summary>
    private static async Task KitViewAsync(string fixture, List<(ProcedureRun Run, JsonElement Sets)> returned)
    {
        using var folder = new TempDirectory();
        var expected = Fixture.Named(fixture).Expected;
        var runs = returned.Select(r => new
        {
            rows = Path.Combine(expected, r.Run.Procedure + RecordedRowsTests.Suffix),
            document = Path.Combine(expected, r.Run.Procedure + ".ir.verified.json"),
            run = RecordedRowsTests.NameInFile(r.Run),
            sets = r.Sets,
        });
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "cases.json"), JsonSerializer.Serialize(new { runs }), TestContext.Current.CancellationToken);
        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "conformance-view.mjs"), folder.Path], RepositoryPaths.EmitCheck, out var output, out var why),
            $"The kit hands over other values than the driver does ({why}):\n{output}");
        Assert.Contains($"{returned.Count} runs", output, StringComparison.Ordinal);
    }

    /// <summary>The deployed fixtures that hold query files.</summary>
    public static TheoryData<string> QueryFixtures { get; } = [.. Runs.Fixtures.Where(f => Fixture.Named(f).QueryIr is not null)];

    /// <summary>
    /// Every run of a fixture's query file calls its function, which sends the file's text through <c>sp_executesql</c> and
    /// checks what comes back with the query's schema: a <c>ResultError</c> is a claim the server broke. The runs only read, so
    /// a fixture's are made in one transaction.
    /// </summary>
    [Theory]
    [MemberData(nameof(QueryFixtures))]
    public async Task Every_run_of_a_query_file_returns_through_its_generated_function(string fixture)
    {
        var document = Fixture.Named(fixture).QueryIr!;
        var calls = Runs.Queries
            .Where(r => r.Fixture == fixture)
            .Select(r => new GeneratedFunctions.Call(
                r.Name,
                MssqlEmitter.FunctionName(document.Objects.Single(o => o.Id == r.Query).Name),
                r.Parameters.ToDictionary(p => p.Key.TrimStart('@'), p => (object?)p.Value)))
            .ToList();

        var responses = await GeneratedFunctions.RunAsync(server, document, [], calls, TestContext.Current.CancellationToken);

        var failed = responses.Where(r => r.Error is not null).Select(r => $"{r.Name}: {r.Error!.Name}: {r.Error.Message}").ToList();
        Assert.True(failed.Count == 0, string.Join("\n", failed));
    }

    [Theory]
    [MemberData(nameof(QueryFixtures))]
    public void Every_query_file_of_a_fixture_is_run(string fixture)
    {
        var run = Runs.Queries.Where(r => r.Fixture == fixture).Select(r => r.Query).ToHashSet(StringComparer.Ordinal);

        var notRun = Fixture.Named(fixture).QueryIr!.Objects.Select(o => o.Id).Where(q => !run.Contains(q)).ToList();

        Assert.True(notRun.Count == 0, "No run in runs.json calls these query files: " + string.Join(", ", notRun));
    }

    /// <summary>
    /// The <c>OUTPUT</c> parameters <paramref name="run"/> gives that no type of the mssql driver is known to receive: <c>xml</c>,
    /// <c>json</c> and a type haruspex doesn't know.
    /// </summary>
    private static List<string> LeftOutButGiven(IrObject procedure, ProcedureRun run) =>
        [.. procedure.Parameters
            .Where(p => p.IsOutput && (p.IsJsonType || p.Type is IrUnknownType or IrScalar { Kind: IrScalarKind.Xml }))
            .Select(p => p.Name)
            .Where(name => run.Parameters.Keys.Contains(name, StringComparer.OrdinalIgnoreCase))];

    private static GeneratedFunctions.Call Call(IrObject procedure, ProcedureRun run) =>
        new(
            run.Name,
            MssqlEmitter.FunctionName(procedure.Name),
            procedure.Parameters.Count == 0 ? null : run.Parameters.ToDictionary(p => p.Key.TrimStart('@'), p => Argument(procedure.Parameters.Single(d => d.Name.Equals(p.Key, StringComparison.OrdinalIgnoreCase)), p.Value.Value)));

    /// <summary>
    /// A run's argument in the form the parameters' schema takes for <paramref name="parameter"/>: for one declared to hold JSON, or
    /// whose JSON is inferred from the procedure's reads, the value its text holds, which the function serialises again
    /// (docs/decisions/0143-a-parameter-s-json-may-be-declared.md, docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md).
    /// </summary>
    private static object? Argument(IrParameter parameter, object? value) =>
        parameter.JsonContent is not null && value is string text ? JsonDocument.Parse(text).RootElement.Clone() : Argument(parameter.Type, value);

    /// <summary>A run's argument in the form the parameters' schema takes for <paramref name="type"/>.</summary>
    private static object? Argument(IrType type, object? value) => value switch
    {
        null => null,
        DateTime at when type is IrScalar { Kind: IrScalarKind.Date } => at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime at => at.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.'),
        TimeSpan time => time.ToString(@"hh\:mm\:ss\.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.'),
        DateTimeOffset at => at.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.') + at.ToString("zzz", CultureInfo.InvariantCulture),
        long big when Math.Abs((decimal)big) > 9007199254740991m => new MssqlDriver.BigIntValue(big.ToString(CultureInfo.InvariantCulture)),
        decimal exact => (double)exact,
        Guid id => id.ToString(),
        byte[] bytes => new MssqlDriver.BytesValue(Convert.ToBase64String(bytes)),
        _ => value,
    };
}

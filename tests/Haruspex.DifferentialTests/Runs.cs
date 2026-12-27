namespace Haruspex.DifferentialTests;

/// <summary>
/// Every procedure run of the differential tests, read from the deployed fixtures' <c>runs.json</c>. Each fixture procedure
/// is run or listed in its file's <c>notRun</c> with the reason; <c>Every_procedure_is_run_or_excluded_with_a_reason</c>
/// holds the two to that.
/// </summary>
public static class Runs
{
    private static readonly IReadOnlyList<(Fixture Fixture, RunFile File)> Files =
        [.. Fixture.All.Where(f => f.IsDeployed).Select(f => (f, RunFile.Read(f)))];

    /// <summary>The fixtures deployed into the test database: those with a seed. Their schemas must not overlap.</summary>
    public static IReadOnlyList<string> Fixtures { get; } = [.. Files.Select(f => f.Fixture.Name)];

    /// <summary>
    /// The fixtures whose seed must reach every edge the IR claims (<c>Coverage.MissingEdges</c>): each bound, each value
    /// of a set, each full length. Each fixture's file says why it is held to that or not; every other fixture is held to the
    /// edges of facts its types alone don't give (<c>EdgeScope.NotFromTheType</c>).
    /// </summary>
    public static IReadOnlyList<string> EdgeFixtures { get; } = [.. Files.Where(f => f.File.SeedReachesEveryEdge).Select(f => f.Fixture.Name)];

    /// <summary>
    /// The edges each fixture's seed is excused from reaching, each with the reason (<c>edgesNotReached</c>), by fixture: keys are
    /// a procedure, a path in one, or one edge, as <c>Coverage.MissingEdges</c> writes them.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> EdgesNotReached { get; } =
        Files.ToDictionary(f => f.Fixture.Name, f => f.File.EdgesNotReached, StringComparer.Ordinal);

    /// <summary>
    /// The cases the IR allows that no run of a fixture can show, each with the reason (<c>casesNotReached</c>), by fixture. A key
    /// is one case, as <c>Coverage.Missing</c> writes it, and excuses no other.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> CasesNotReached { get; } =
        Files.ToDictionary(f => f.Fixture.Name, f => f.File.CasesNotReached, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="edge"/>, as <c>Coverage.MissingEdges</c> writes it, is one <paramref name="excuse"/> names.</summary>
    public static bool Excuses(string excuse, string edge)
    {
        ArgumentNullException.ThrowIfNull(excuse);
        ArgumentNullException.ThrowIfNull(edge);
        return edge == excuse || edge.StartsWith(excuse + " ", StringComparison.Ordinal) || edge.StartsWith(excuse + ":", StringComparison.Ordinal)
            || edge.StartsWith(excuse + ".", StringComparison.Ordinal) || edge.StartsWith(excuse + "[", StringComparison.Ordinal);
    }

    /// <summary>Every run, fixture by fixture, in the order of each file.</summary>
    public static IReadOnlyList<ProcedureRun> All { get; } = [.. Files.SelectMany(f => f.File.Runs)];

    /// <summary>Every run of a fixture's query file, fixture by fixture, in the order of each file.</summary>
    public static IReadOnlyList<QueryRun> Queries { get; } = [.. Files.SelectMany(f => f.File.QueryRuns)];

    /// <summary>Fixture procedures deliberately not run, each with the reason.</summary>
    public static IReadOnlyDictionary<string, string> NotRun { get; } =
        Files.SelectMany(f => f.File.NotRun).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>Runs whose output isn't kept, by name, each with the reason it isn't the same each time (<see cref="RecordedRowsTests"/>).</summary>
    public static IReadOnlyDictionary<string, string> NotRecorded { get; } =
        Files.SelectMany(f => f.File.NotRecorded).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>The run with this name, such as <c>trees: list_parts</c>.</summary>
    public static ProcedureRun Named(string name) => All.Single(r => r.Name == name);
}

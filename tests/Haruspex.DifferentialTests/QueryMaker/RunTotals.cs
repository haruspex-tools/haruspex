using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// What a run's batches come to, and what they fell short of. A run that finds nothing says something only when it tried: when the
/// server created what the generator wrote, haruspex claimed something of it, and every kind of claim was held to a value. The
/// floors come of measured runs, given in docs/decisions/0237-a-query-maker-run-that-tries-too-little-fails.md: one is lowered
/// only with a reason written there.
/// </summary>
internal sealed class RunTotals
{
    /// <summary>The fewest procedures the shares are held for; fewer is a run to try a change to the generator.</summary>
    public const int ProceduresForShares = 200;

    /// <summary>
    /// The fewest the kinds of claim are held for, the rarest of which is checked about once in forty procedures, and the share the server
    /// refuses, which one batch of 200 may miss by chance.
    /// </summary>
    public const int ProceduresForKinds = 1000;

    public const double LeastCreated = 0.95;
    public const double LeastTyped = 0.55;
    public const double LeastRefused = 0.04;
    public const double MostRefused = 0.2;
    public const double LeastValidated = 0.9;

    /// <summary>The kinds of claim every long run checks, as the report names them.</summary>
    public static readonly IReadOnlyList<string> Kinds =
    [
        "at most one row", "bounds", "digits", "exactly one row", "json array", "json document", "json key always there",
        "json key there or not", "json record", "json scalar", "json text", "json tuple", "json value never null", "length", "never null",
        "result-set count", "type", "type of a returned column", "value set",
    ];

    private readonly HashSet<string> kinds = new(StringComparer.Ordinal);
    private int generated;
    private int meant;
    private int faults;
    private int typed;
    private int refused;
    private int calls;
    private int validated;

    public void Add(BatchReport report)
    {
        generated += report.Generated;
        meant += report.MeantValid;
        faults += report.CreateErrors.Values.Sum();
        typed += report.Typed;
        refused += report.Generated - report.Created;
        calls += report.Calls;
        validated += report.Validated;
        kinds.UnionWith(report.ClaimsChecked.Keys);
    }

    /// <summary>What the run did too little of to say anything by finding nothing, each in a sentence.</summary>
    public IReadOnlyList<string> Shortfalls()
    {
        var found = new List<string>();
        if (generated >= ProceduresForShares)
        {
            Hold("The server created", meant - faults, meant, "procedures meant to be created", LeastCreated, 1);
            Hold("Haruspex listed the results and typed every column of", typed, generated, "procedures", LeastTyped, 1);
            Hold("The run validated", validated, calls, "calls", LeastValidated, 1);
        }

        if (generated >= ProceduresForKinds)
        {
            Hold("The server refused", refused, generated, "procedures", LeastRefused, MostRefused);
            found.AddRange(Kinds.Where(k => !kinds.Contains(k)).Select(k => $"No claim of this kind was checked: {k}."));
        }

        return found;

        void Hold(string what, int part, int of, string whole, double least, double most)
        {
            var share = of == 0 ? 0 : (double)part / of;
            if (share < least || share > most)
                found.Add(string.Create(CultureInfo.InvariantCulture, $"{what} {part} of {of} {whole} ({100 * share:0.0}%), and the range is {100 * least:0}% to {100 * most:0}%."));
        }
    }
}

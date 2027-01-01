using System.Globalization;
using System.Text;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>What a batch did, counted.</summary>
internal sealed class BatchReport(int seed)
{
    public int Seed { get; } = seed;

    /// <summary>Whether it ran over the schema written by hand, not one made from its seed.</summary>
    public bool Written { get; set; }

    /// <summary>Whether haruspex was told the options of the callers' sessions (<see cref="CallerSession"/>).</summary>
    public bool Declared { get; set; }

    /// <summary>Columns the IR says may be NULL, over every procedure called.</summary>
    public int Nullable { get; set; }

    /// <summary>Of those, the ones returned with a value and never NULL, by reason (<see cref="NullsSeen"/>).</summary>
    public SortedDictionary<string, int> NeverNull { get; } = new(StringComparer.Ordinal);

    public int Generated { get; set; }

    public int Unmodelled { get; set; }

    /// <summary>The SHA-256 of every procedure's text and every data set's script, so two runs of a seed can be compared at a glance.</summary>
    public string Digest { get; set; } = "";

    public int Created { get; set; }

    /// <summary>Procedures holding no form whose creation is in question (<see cref="GeneratedProcedure.InDoubt"/>).</summary>
    public int MeantValid { get; set; }

    /// <summary>What the server did with each procedure's <c>CREATE</c>, beside what haruspex said of it (<see cref="Creation"/>).</summary>
    public SortedDictionary<string, int> Creations { get; } = new(StringComparer.Ordinal);

    /// <summary>Procedures haruspex types though the server refuses them, by error: counted, not failed (README.md says until when).</summary>
    public SortedDictionary<string, int> TypedThoughRefused { get; } = new(StringComparer.Ordinal);

    public int Inferred { get; set; }

    /// <summary>Procedures whose result sets haruspex lists, with every column typed.</summary>
    public int Typed { get; set; }

    /// <summary>Procedures whose result sets haruspex lists, with some column unknown.</summary>
    public int PartlyUnknown { get; set; }

    public int Calls { get; set; }

    public int Validated { get; set; }

    public bool StoppedAtBudget { get; set; }

    public TimeSpan Elapsed { get; set; }

    public SortedDictionary<string, int> Refused { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> CreateErrors { get; } = new(StringComparer.Ordinal);

    /// <summary>The first procedure each error of <see cref="CreateErrors"/> and <see cref="TypedThoughRefused"/> came of.</summary>
    public SortedDictionary<string, string> Faults { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> RunErrors { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> RowsRefused { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> RowsInserted { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> ClaimsChecked { get; } = new(StringComparer.Ordinal);

    /// <summary>Procedures haruspex leaves partly or wholly unknown whose first result set the server describes, by reason.</summary>
    public SortedDictionary<string, int> UnknownsDescribed { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> Forms { get; } = new(StringComparer.Ordinal);

    /// <summary>Differences and broken claims of a known cause (<see cref="KnownDifferences"/>), counted by cause and signature instead of reported.</summary>
    public SortedDictionary<string, int> SetAside { get; } = new(StringComparer.Ordinal);

    public List<Finding> Findings { get; } = [];

    /// <summary>
    /// Findings that may be an open case, or a module of two faults, or may be new, since the time was over before they were shrunk (<see cref="Finding.IsNotJudged"/>).
    /// They are printed and kept like any other, and don't fail the run.
    /// </summary>
    public List<Finding> NotJudged { get; } = [];

    /// <summary>Moves what can't be judged out of the findings, once the time is over: those never shrunk were cut short too.</summary>
    public void SetApartNotJudged(IReadOnlyList<KnownCase> cases)
    {
        var all = Findings.Select(f => f.Shrunk ? f : f with { CutShort = true }).ToList();
        Findings.Clear();
        foreach (var finding in all)
            (finding.IsNotJudged(cases) ? NotJudged : Findings).Add(finding);
    }

    /// <summary>Calls of procedures with each write form, and those that raised a run error, so a form that keeps failing shows.</summary>
    public SortedDictionary<string, int> WriteCalls { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> WriteErrors { get; } = new(StringComparer.Ordinal);

    /// <summary>Calls whose rollback found more than one level of transaction open.</summary>
    public int NestedTransactions { get; set; }

    /// <summary>Data sets after whose calls the identity was checked against a fresh load's, and those where it differed.</summary>
    public int IdentityChecks { get; set; }

    public List<string> IdentityFailures { get; } = [];

    public string Summary()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"== query maker batch, seed {Seed}: {Elapsed.TotalSeconds:F0} s{(StoppedAtBudget ? ", stopped at its time budget" : "")}\n");
        text.Append(CultureInfo.InvariantCulture, $"digest {Digest}, over {(Written ? "the schema written by hand" : "a schema made from the seed")}, the callers' options {(Declared ? "declared" : "not declared")}\n");
        text.Append(CultureInfo.InvariantCulture, $"generated {Generated} ({Unmodelled} with a form haruspex doesn't model); meant to be created {MeantValid}, created on the server {Created}; inferred by haruspex {Inferred} (results listed and every column typed {Typed}, partly unknown {PartlyUnknown})\n");
        text.Append(CultureInfo.InvariantCulture, $"calls {Calls}, validated {Validated}\n");
        Section(text, "haruspex refused", Refused);
        Section(text, "CREATE on the server, beside what haruspex says of it", Creations);
        Section(text, "typed though the server refuses it, by error", TypedThoughRefused);
        Section(text, "server refused a CREATE meant to work, by error (generator faults)", CreateErrors);
        Section(text, "run errors, by error (generator faults or data, never validated)", RunErrors);
        Section(text, "rows inserted, by table and data set", RowsInserted);
        Section(text, "rows the server refused, by table and data set", RowsRefused);
        Section(text, "claims checked, by kind (once for each call validated)", ClaimsChecked);
        text.Append(CultureInfo.InvariantCulture, $"columns said to be nullable {Nullable}, never returned NULL {NeverNull.Values.Sum()}\n");
        Section(text, "never returned NULL, by reason (nothing judges these)", NeverNull);
        Section(text, "unknowns the server describes, by reason", UnknownsDescribed);
        Section(text, "known causes, set aside (each column or claim, by cause and signature)", SetAside);
        Section(text, "forms generated (procedures using each)", Forms);
        text.Append("write forms, calls and run errors:");
        if (WriteCalls.Count == 0)
            text.Append(" none");
        foreach (var (form, calls) in WriteCalls)
            text.Append(CultureInfo.InvariantCulture, $"\n  {form}: {calls} calls, {WriteErrors.GetValueOrDefault(form)} errors");
        text.Append('\n');
        text.Append(CultureInfo.InvariantCulture, $"writes whose rollback found nested transactions: {NestedTransactions}\n");
        text.Append(CultureInfo.InvariantCulture, $"identity after each data set's calls, as a fresh load gives it: {IdentityChecks - IdentityFailures.Count} of {IdentityChecks}\n");
        foreach (var failure in IdentityFailures)
            text.Append("  differs: ").Append(failure).Append('\n');
        text.Append(CultureInfo.InvariantCulture, $"findings {Findings.Count}\n");
        foreach (var finding in Findings)
            text.Append("  ").Append(finding.Signature).Append('\n');
        text.Append(CultureInfo.InvariantCulture, $"not judged, for lack of time (an open case breaks the same claim, or the module may have two faults) {NotJudged.Count}\n");
        foreach (var finding in NotJudged)
            text.Append("  ").Append(finding.Signature).Append('\n');
        text.Append("the first procedure of each error of a CREATE meant to work, or typed though refused:");
        text.Append(Faults.Count == 0 ? " none\n" : "\n");
        foreach (var (error, procedure) in Faults)
            text.Append(CultureInfo.InvariantCulture, $"-- {error}\n{procedure}\n");
        return text.ToString();
    }

    private static void Section(StringBuilder text, string title, SortedDictionary<string, int> counts)
    {
        text.Append(title).Append(':');
        if (counts.Count == 0)
            text.Append(" none");
        foreach (var (key, count) in counts)
            text.Append(CultureInfo.InvariantCulture, $"\n  {key}: {count}");
        text.Append('\n');
    }

    public static void Count(SortedDictionary<string, int> counts, string key, int by = 1) => counts[key] = counts.GetValueOrDefault(key) + by;
}

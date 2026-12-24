using Haruspex.Collections;
using Haruspex.Config;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Cli;

/// <summary>
/// What a run found, as its text says it: the objects whose results rest on one statement are said once, with that statement, and
/// what to do is said of the procedure it is in. One procedure that runs dynamic SQL leaves the results of each that calls it unknown,
/// and a warning for each buried the one to act on. Every diagnostic stays in the report, which <c>--verbose</c>, the JSON and the
/// SARIF give in full.
/// Why: docs/decisions/0064-the-command-line-s-output-is-designed.md.
/// </summary>
internal static class OneStatement
{
    /// <summary>How many objects a message names before it counts the rest.</summary>
    private const int Named = 5;

    /// <summary>What <c>generate</c> found, as its text says it.</summary>
    /// <param name="found">What the run found.</param>
    /// <param name="module">The module it made.</param>
    /// <param name="unchanged">
    /// Whether the run changed nothing: the results still unknown are then counted in its summary, which says how to see them.
    /// </param>
    public static EquatableArray<Diagnostic> Generated(IReadOnlyList<Diagnostic> found, EmittedModule module, bool unchanged) =>
        Together(unchanged ? [.. found.Where(d => !(Declarable(d) && Counted(module, d)))] : found, module);

    /// <summary>
    /// Whether the summary of a run that changed nothing counts the object a diagnostic is about: one whose results the module lists as
    /// unknown. One the module leaves out, since the baseline lacks it, is in no count, so its warning is said each time.
    /// </summary>
    private static bool Counted(EmittedModule module, Diagnostic diagnostic) =>
        module.Document.Objects.Any(o => o.Id == diagnostic.Subject && o.Results is null);

    /// <summary>
    /// What a run that made no module found, as its text says it: the errors that stopped it, without the warnings that results can only be
    /// declared, one for each object, which would bury them. The report counts those left out and says how to see them.
    /// </summary>
    public static EquatableArray<Diagnostic> Failed(IReadOnlyList<Diagnostic> found) => [.. found.Where(d => !Declarable(d))];

    /// <summary>
    /// What <c>check</c> found, as its text says it: an object whose results fail the check is said by that error alone, which gives
    /// the statement and what to do, and not by the warning that they can only be declared too.
    /// </summary>
    public static EquatableArray<Diagnostic> Checked(IReadOnlyList<Diagnostic> found, EmittedModule module)
    {
        var failed = found.Where(d => d.Code == CliCodes.ResultsUnknown && Statement(module, d) is not null).Select(d => d.Subject).ToHashSet(StringComparer.Ordinal);
        return Together([.. found.Where(d => !(Declarable(d) && failed.Contains(d.Subject)))], module);
    }

    /// <summary>
    /// The unknown that leaves the results of <paramref name="id"/> unknown in the module's own database; null where they are known
    /// there, and only a baseline's aren't.
    /// </summary>
    public static IrUnknown? Of(EmittedModule module, string id) =>
        module.Database.Objects.FirstOrDefault(o => o.Id == id) is { Results: null }
            ? module.Database.Unknowns.FirstOrDefault(u => u.Object == id && u.Path == "results")
            : null;

    /// <summary>Whether a diagnostic is the warning that an object's results can only be declared.</summary>
    private static bool Declarable(Diagnostic diagnostic) => diagnostic.Code == ConfigCodes.ResultsToDeclare && diagnostic.Subject is not null;

    /// <summary>The unknown a diagnostic about an object's results rests on; null for any other, and where its message says more than the statement.</summary>
    private static IrUnknown? Statement(EmittedModule module, Diagnostic diagnostic) =>
        diagnostic is { Subject: { } id } && (Declarable(diagnostic) || diagnostic.Code == CliCodes.ResultsUnknown) ? Of(module, id) : null;

    /// <summary>
    /// The diagnostics with those of one code that rest on one statement as one, where the first of them stood. The rest are as they
    /// were: one alone, one whose statement is in no procedure (a trigger's or a query file's), whose way out is each object's own, and an
    /// error against an IR baseline, which says what that baseline needs too.
    /// </summary>
    private static EquatableArray<Diagnostic> Together(IReadOnlyList<Diagnostic> found, EmittedModule module)
    {
        IEqualityComparer<Diagnostic> each = ReferenceEqualityComparer.Instance;
        var said = new Dictionary<Diagnostic, Diagnostic>(each);
        var joined = new HashSet<Diagnostic>(each);
        // One statement and one reason: a caller's detail begins with the calls it goes through, so the details differ.
        var statements = found
            .Where(d => !(d.Code == CliCodes.ResultsUnknown && module.Baseline is { IsIr: true }))
            .GroupBy(d => (d.Code, Unknown: Statement(module, d) is { } unknown ? (unknown.Reason, unknown.At) : ((IrUnknownReason Reason, string At)?)null));
        foreach (var group in statements)
        {
            var members = group.ToList();
            if (members.Count == 1 || group.Key.Unknown is not { } unknown || Holder(module, unknown.At) is not { } holder)
                continue;
            said[members[0]] = Said(module, members, unknown.Reason, $"{Shared([.. members.Select(d => Statement(module, d)?.Detail).OfType<string>()])} ({unknown.At})", holder);
            joined.UnionWith(members);
        }

        return [.. found.Where(d => !joined.Contains(d) || said.ContainsKey(d)).Select(d => said.GetValueOrDefault(d, d))];
    }

    /// <summary>
    /// What details of one statement share: the statement and why, without the calls (<c>dbo.p is called at a.sql:3:1: </c>) only some
    /// of them go through.
    /// </summary>
    private static string Shared(IReadOnlyList<string> details)
    {
        const string Before = ": ";
        var shortest = details.MinBy(d => d.Length) ?? "";
        var length = 0;
        while (length < shortest.Length && details.All(d => d[^(length + 1)] == shortest[^(length + 1)]))
            length++;
        var shared = shortest[^length..];
        // A call that differs ends partway through its place, so what is shared begins after it.
        return length == shortest.Length || !shared.Contains(Before, StringComparison.Ordinal)
            ? shortest
            : shared[(shared.IndexOf(Before, StringComparison.Ordinal) + Before.Length)..];
    }

    /// <summary>The id of the procedure whose text holds the statement at <paramref name="at"/>, found by its place; null where no procedure's does.</summary>
    private static string? Holder(EmittedModule module, string at) =>
        SourceLocation.TryParse(at, out var place) ? module.Project.ProcedureAt(place)?.ToString() : null;

    private static Diagnostic Said(EmittedModule module, List<Diagnostic> members, IrUnknownReason reason, string statement, string holder)
    {
        var fails = members[0].Code == CliCodes.ResultsUnknown;
        var ids = members.Select(d => d.Subject).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var objects = module.Database.Objects.Where(o => ids.Contains(o.Id)).ToList();
        var others = ids.Where(id => id != holder).Order(StringComparer.Ordinal).ToList();
        List<string> named = [.. others.Take(Named)];
        if (others.Count > Named)
            named.Add($"{others.Count - Named} more (--verbose lists them)");
        var file = module.Config.File.Length == 0 ? HaruspexConfig.FileName : Path.GetFileName(module.Config.File);

        var declares = !IrWaysOut.NotDeclared(reason);
        // The message gives the refusal's detail itself, which the advice for other texts points to.
        var change = reason == IrUnknownReason.Refused ? "change the SQL, or the declared compatibility level, as said here" : IrWaysOut.SqlChange(reason);
        var declare = declares ? $"declare {new IrConfigEntry(holder, null, IrOverrideSetting.Results).Place} in {file}, as \"none\" or a JSON Schema" : null;
        string[] ways = [.. new[] { change, declare, fails ? "leave them out of the selection" : null }.OfType<string>()];
        var passes = !fails ? "" : declares
            ? " The check passes a selected procedure only when they are known or declared."
            : " The check passes a selected procedure only when they are known.";
        var remedy = string.Join(", or ", ways);

        // The error is at the procedure to change, where it is one of them.
        var at = members.FirstOrDefault(d => d.Subject == holder)?.At ?? members[0].At;
        return members[0] with
        {
            At = at,
            Message = $"the result sets of {ObjectCount.Of(objects)} are unknown: {statement} It is in {holder}, which {EnglishList.Of(named)} {(others.Count == 1 ? "reaches" : "reach")} through a call.{passes} {char.ToUpperInvariant(remedy[0])}{remedy[1..]}.",
            Subject = holder,
        };
    }
}

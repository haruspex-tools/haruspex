using Haruspex.Collections;
using Haruspex.Config;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Cli;

/// <summary>
/// The module's document combined with its baseline's (<see cref="IrCombination"/>), so that every emitter writes types that work
/// against both databases: the one before the change is deployed and the one after. What can't be bridged is an error at its
/// procedure, which the module leaves out while it is still written for the rest, so one stuck procedure doesn't hold up the
/// others; and the run fails. Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
internal static class CombinedTypes
{
    /// <summary>
    /// The document combined with the baseline's, and what combining them found, each at its procedure; refused when the
    /// baseline is itself a combined document, which describes an application, not a database.
    /// </summary>
    public static Outcome<(IrDocument Document, EquatableArray<Diagnostic> Found)> Of(IrDocument own, Baseline baseline, HaruspexConfig config, SqlProject project, string shown)
    {
        if (baseline.Document.Source.Baseline is not null)
        {
            return ModuleRun.Refused<(IrDocument, EquatableArray<Diagnostic>)>(CliCodes.BaselineCombined,
                $"the baseline {shown} is a combined IR, written with a baseline of its own: it says what an application built against two databases accepts, not what one database is. Give the database the application meets before the change, as its source (a .dacpac, a .sqlproj or a folder) or an IR written without a baseline. A combined IR is a baseline for check --fit-only only, which asks whether a database fits an application.");
        }

        var combined = IrCombination.Of(baseline.Document, own, new IrFitOptions { StrictObjects = config.Objects == ObjectsPolicy.Strict });
        return new Succeeded<(IrDocument, EquatableArray<Diagnostic>)>((combined.Document,
            [.. combined.Findings.Select(f => Said(f, own, project, baseline.IsIr, shown)), .. ValuesUnknown(own, combined.Document, project, baseline.IsIr, shown)]));
    }

    /// <summary>
    /// The baseline's values in listed results that only a path override could type, which the candidate has no unknown for: one
    /// warning for each object and reason, naming their paths. The release's own are named by HAR4205, as in a plain run, and a value
    /// the config file overrides by the claims' HAR6048, so neither is said twice.
    /// </summary>
    /// <remarks>
    /// An override types the value in both databases: in the release in place of what it infers, which it takes without a word, and
    /// in a baseline given as its source, which is read with the config file. An IR baseline isn't, so there the remedy is its
    /// source; and a query file's paths can't be overridden yet. Otherwise the values are known once the baseline moves on.
    /// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
    /// </remarks>
    private static IEnumerable<Diagnostic> ValuesUnknown(IrDocument own, IrDocument combined, SqlProject project, bool fromIr, string shown)
    {
        var owned = own.Unknowns.Select(u => (u.Object, u.Path)).ToHashSet();
        var overridden = own.Overrides.Where(o => o.Via is null).Select(o => (o.Object, o.Path)).ToHashSet();
        var theirs = combined.Unknowns
            .Where(u => u.Path != "results" && u.Path.StartsWith("results", StringComparison.Ordinal) && ConfigApplication.Declarable.Contains(u.Reason)
                && !owned.Contains((u.Object, u.Path)) && !overridden.Contains((u.Object, u.Path)))
            .GroupBy(u => (u.Object, u.Reason, u.Detail));
        foreach (var values in theirs)
        {
            var paths = values.Select(u => u.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var one = paths.Count == 1;
            var (them, their) = one ? ("it", "its path") : ("them", "their paths");
            var obj = combined.Objects.FirstOrDefault(o => o.Id == values.Key.Object);
            var remedy = obj?.Kind == IrObjectKind.Query
                ? "A query file's paths can't be overridden yet."
                : fromIr
                    ? $"The baseline {shown} is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file, where overriding {their} under \"paths\" with \"type\" and \"import\" types {them}, in the release too, in place of what it infers."
                    : $"To type {them}, override {their} under \"paths\" with \"type\" and \"import\": the {(one ? "override types" : "overrides type")} {them} in both databases, in the release in place of what it infers, and in the baseline {shown}, which is read with the config file.";
            var message = $"{values.Key.Object} {string.Join(", ", paths)}: the combined {(one ? "value is unknown, since the baseline's is" : "values are unknown, since the baseline's are")} ({IrWireNames.Of(values.Key.Reason)}: {values.Key.Detail.TrimEnd('.')}). {remedy} Otherwise {(one ? "it is" : "they are")} known once the baseline moves on to a release that types {them}.";
            yield return ModuleRun.Rooted(CliCodes.ClaimsOutOfEffect.At(obj is not null && SourceLocation.TryParse(obj.At, out var place) ? place : null, message), project);
        }
    }

    /// <summary>
    /// A finding as a diagnostic at its procedure: an error for a change that can't be bridged, a warning otherwise. One that names
    /// the baseline names it as <paramref name="shown"/>, as the command line or the config file gave it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Claims a wider baseline value takes out of effect have a remedy only where the baseline is an IR file: given as its source, it
    /// is read with the config file and takes each claim its procedure can, where a source baseline took every one it could
    /// (<c>HaruspexConfig.AppliedToBaseline</c>).
    /// </para>
    /// <para>
    /// Claims out of effect where the baseline's results can't be listed have a remedy only where the claims include declared
    /// results and the baseline is an IR file, to which the config file isn't applied: given as its source, it is read with the
    /// config file's declaration, which lists them. A source baseline was already read with it, so its procedure can't list them
    /// whatever the config file says (the declaration may be the release's SQL, decision 0152); and a path override lists nothing,
    /// so a baseline read with one still can't (and leaves it out, HAR4104 on a plain run). There the claims wait for the baseline
    /// to list the results.
    /// </para>
    /// <para>
    /// Results only the baseline can't list, with no declared claim to say so, are known once the baseline lists them: it moves on
    /// to a release whose results can be listed, or, given as its source, it is read with a declaration of them in the config file
    /// (which HAR4202 asks to remove from the release, whose inference agrees with it). No one remedy is named, since neither holds
    /// for every baseline: an IR baseline isn't read with the config file.
    /// </para>
    /// </remarks>
    private static Diagnostic Said(IrCombinationFinding finding, IrDocument own, SqlProject project, bool fromIr, string shown)
    {
        var at = $"{finding.Object}{(finding.Path.Length == 0 ? "" : " " + finding.Path)}";
        var (code, message) = finding.Kind switch
        {
            IrCombinationKind.Unbridgeable => (CliCodes.Unbridgeable, $"{at}: {finding.What}. Until then the module leaves out its function and types, since none works against both databases."),
            IrCombinationKind.PossibleRename => (CliCodes.PossibleRename, $"{at}: {finding.What}. The combined type has both keys, each optional."),
            IrCombinationKind.OnlyInCandidate or IrCombinationKind.OnlyInBaseline => (CliCodes.InOneDatabase, $"{at}: {finding.What}; the module leaves it out until the baseline moves on."),
            IrCombinationKind.ClaimsOutOfEffect when fromIr && own.Overrides.Any(o => o.Object == finding.Object && o.Path == "results" && o.Setting == IrOverrideSetting.Results && o.Via is null)
                => (CliCodes.ClaimsOutOfEffect, $"{at}: {finding.What}. The baseline {shown} is an IR file, to which the config file isn't applied: where the config file declares the results, give the baseline as its source (a .dacpac, a .sqlproj or a folder), which is read with it; otherwise the claims take effect once the baseline lists the results."),
            IrCombinationKind.ClaimsOutOfEffect => (CliCodes.ClaimsOutOfEffect, $"{at}: {finding.What}. They take effect once the baseline lists the results."),
            IrCombinationKind.ClaimsWidened when fromIr
                => (CliCodes.ClaimsOutOfEffect, $"{at}: {finding.What}. The baseline {shown} is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file and takes each claim its procedure can; the others take effect once the baseline moves on to a release that makes them hold."),
            IrCombinationKind.ClaimsWidened => (CliCodes.ClaimsOutOfEffect, $"{at}: {finding.What}. Its procedure can't take them, so they take effect once the baseline moves on to a release that makes them hold."),
            IrCombinationKind.ResultsUnlisted => (CliCodes.ClaimsOutOfEffect, $"{at}: {finding.What}. They are known once the baseline lists them."),
        };

        // A procedure only the baseline has is placed nowhere: its place is in the baseline's source, not the module's.
        var obj = own.Objects.FirstOrDefault(o => o.Id == finding.Object);
        return ModuleRun.Rooted(code.At(obj is not null && SourceLocation.TryParse(obj.At, out var place) ? place : null, message), project);
    }
}

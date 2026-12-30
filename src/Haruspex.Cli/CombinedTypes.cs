using Haruspex.Collections;
using Haruspex.Config;
using Haruspex.Diagnostics;
using Haruspex.Emit.TypeScript;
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
            [
                .. combined.Findings.Select(f => Said(f, own, project, baseline.IsIr, shown)),
                .. ValuesUnknown(own, combined.Document, project, baseline.IsIr, shown),
                .. LeftOut(own, combined.Document, baseline, config, project, shown),
            ]));
    }

    /// <summary>
    /// The release's claims that rest on a declaration the baseline, read from its source, left out (<see cref="Baseline.LeftOut"/>),
    /// where the baseline has what the declaration names: a column of a type that can't hold JSON text, a T-SQL function, or one its
    /// SQL declares otherwise. The baseline's own inference stood there, so the combined values take what it returns as well as what
    /// the declaration types; one warning for each object whose results are listed, naming each declaration. Where the baseline lacks
    /// what the declaration names (a column the release adds), nothing in it reads what the declaration types, so leaving it out
    /// changes nothing and nothing is said. A left-out callee's declaration is said by the claims' own warning, at each caller whose
    /// claim through it goes (<c>IrCombination</c>). Nothing is asked of the user: the entry is right for the release, and the
    /// baseline takes it once it moves on to a release that holds it.
    /// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
    /// </summary>
    private static IEnumerable<Diagnostic> LeftOut(IrDocument own, IrDocument combined, Baseline baseline, HaruspexConfig config, SqlProject project, string shown)
    {
        if (baseline.LeftOut.Count == 0)
            yield break;
        var file = config.File.Length == 0 ? HaruspexConfig.FileName : Path.GetFileName(config.File);
        foreach (var obj in combined.Objects.Where(o => o.Results is not null).OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            var entries = baseline.LeftOut
                .Where(left => left.Present && own.Overrides.Any(o => o.Object == obj.Id && o.Setting == left.Setting && (left.Setting == IrOverrideSetting.Results
                    ? o.Via is null && o.Path == "results" && string.Equals(obj.Id, left.Via, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(o.Via, left.Via, StringComparison.OrdinalIgnoreCase))))
                .Select(left => $"at {left.Entry} ({left.Why.TrimEnd('.')})")
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (entries.Count == 0)
                continue;
            var one = entries.Count == 1;
            var message = $"{obj.Id} results: the {(one ? "declaration" : "declarations")} in {file} {string.Join(" and ", entries)} {(one ? "isn't" : "aren't")} applied to the baseline {shown}, which is read with the config file, so the combined values take what the baseline returns there as well, until it moves on to a release that holds {(one ? "it" : "them")}.";
            yield return ModuleRun.Rooted(CliCodes.ClaimsOutOfEffect.At(SourceLocation.TryParse(obj.At, out var place) ? place : null, message), project);
        }
    }

    /// <summary>
    /// What HAR4202 says instead of <see cref="ConfigApplication.RemoveDeclaration"/>, at each declaration of results in the config file that the baseline needs
    /// to list them: a baseline given as its source is read with the declaration, which lists them; an IR baseline that can't list
    /// them would be, given as its source. Removing it would leave the combined results unlisted, so it is kept until the baseline
    /// moves on. A declaration in the SQL is the release's own (decision 0152), which the deployed database's SQL doesn't take from
    /// it, so it can go; and so can one an IR baseline was written with, which lists its results already. The SQL's declarations
    /// never reach <paramref name="config"/>: they are merged into a copy of it inside inference (<c>SqlProject.Infer</c>), so
    /// every declaration here is the config file's.
    /// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
    /// </summary>
    public static IReadOnlyDictionary<DiagnosticLocation, string> Kept(Baseline baseline, HaruspexConfig config, string shown)
    {
        const string Later = "Remove it once the baseline moves on to a release whose results can be listed.";
        var kept = new Dictionary<DiagnosticLocation, string>();
        foreach (var entry in config.Procedures.OfType<DeclaredResultsOverride>())
        {
            var id = entry.Procedure.ToString();
            var needed = baseline.IsIr
                ? baseline.Document.Objects.Any(o => o.Id == id && o.Results is null)
                : baseline.Document.Overrides.Any(o => o.Object == id && o.Path == "results" && o.Setting == IrOverrideSetting.Results && o.Via is null);
            if (!needed)
                continue;
            kept[entry.DeclaredAt ?? entry.At] = baseline.IsIr
                ? $"Keep the declaration while the baseline's result sets can't be listed: the baseline {shown} is an IR file, to which the config file isn't applied, but given as its source (a .dacpac, a .sqlproj or a folder), it is read with the declaration, which lists them. {Later}"
                : $"Keep the declaration while the baseline {shown} needs it: its result sets can't be listed, and it is read with the config file, whose declaration lists them. {Later}";
        }

        return kept;
    }

    /// <summary>
    /// What an emitter refused, a key that only the baseline has said to be the baseline's: the types cover both databases, and the refusal is placed at
    /// the release's procedure, whose SQL doesn't hold it, so asking for another name there would ask for what can't be done.
    /// </summary>
    /// <param name="refused">What the emitters refused, each named by the type and the key in its message.</param>
    /// <param name="own">The release's document.</param>
    /// <param name="combined">The document that was emitted.</param>
    /// <param name="shown">The baseline, as the command line or the config file gave it.</param>
    public static Diagnostic NamedByBaseline(Diagnostic refused, IrDocument own, IrDocument combined, string shown)
    {
        if ((refused.Code != TypeScriptCodes.KeyUnusable && refused.Code != TypeScriptCodes.ColumnUnusable) || !refused.Message.EndsWith(TypeScriptCodes.NameOtherwise, StringComparison.Ordinal))
            return refused;
        var only = combined.Types.Any(type => refused.Message.StartsWith($"The type {type.Key}, ", StringComparison.Ordinal)
            && type.Value.Fields.Any(f => refused.Message.Contains($" named {f.Name}, which ", StringComparison.Ordinal) && !Holds(type.Key, f.Name)));
        return only
            ? refused with { Message = $"{refused.Message[..^TypeScriptCodes.NameOtherwise.Length]}the name comes from the baseline {shown} alone, and this release's SQL has no such name to change. Rename it in the database first, then generate against a baseline that has the new name." }
            : refused;

        // A type the release has under the name says which keys are its own. One it hasn't is compared with every type it has.
        bool Holds(string type, string? key) => own.Types.TryGetValue(type, out var row)
            ? row.Fields.Any(f => f.Name == key)
            : own.Types.Values.Any(t => t.Fields.Any(f => f.Name == key));
    }

    /// <summary>
    /// Whether <paramref name="own"/>, the release's document, has an unknown of the combined one's, which is the baseline's alone
    /// where it hasn't. A recursive function's type is every object's that reaches it, so one the release has there is the release's
    /// whichever object it lists it for.
    /// </summary>
    internal static Func<IrUnknown, bool> SaidBy(IrDocument own)
    {
        var places = own.Unknowns.Select(Place).ToHashSet();
        return unknown => places.Contains(Place(unknown));

        static (string? Object, string Path) Place(IrUnknown unknown) => (IrUnknownPlaces.IsShared(unknown) ? null : unknown.Object, unknown.Path);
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
        var said = SaidBy(own);
        var overridden = own.Overrides.Where(o => o.Via is null).Select(o => (o.Object, o.Path)).ToHashSet();
        var theirs = combined.Unknowns
            .Where(u => u.Path != "results" && IrUnknownPlaces.InResults(u) && ConfigApplication.Declarable.Contains(u.Reason)
                && !said(u) && !overridden.Contains((u.Object, u.Path)))
            .GroupBy(u => (u.Object, u.Reason, u.Detail, Known: IrUnknownPlaces.TypeIsKnown(combined, u)));
        foreach (var values in theirs)
        {
            var paths = values.Select(u => u.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var one = paths.Count == 1;
            var (them, their) = one ? ("it", "its path") : ("them", "their paths");
            var obj = combined.Objects.FirstOrDefault(o => o.Id == values.Key.Object);
            var at = obj is not null && SourceLocation.TryParse(obj.At, out var place) ? place : null;

            // A path can't name a value inside one of several types, or in a type several procedures share.
            var reached = values.All(u => IrWaysOut.Reaches(combined, u));
            var beyond = $"No path in the config file reaches {them}.";

            // A value of known type that may be null for the baseline's unknown (decision 0223): declared never null, it is claimed so in both.
            if (values.Key.Known)
            {
                var never = obj?.Kind == IrObjectKind.Query
                    ? "A query file's paths can't be overridden yet."
                    : !reached ? beyond : fromIr
                        ? $"The baseline {shown} is an IR file, to which the config file isn't applied: given as its source, it is read with the config file, where overriding {their} under \"paths\" with \"nullable\": false, if the data rules out null, claims {them} never null in both databases."
                        : $"If the data rules out null, override {their} under \"paths\" with \"nullable\": false: the {(one ? "override claims" : "overrides claim")} {them} never null in both databases, the baseline {shown} being read with the config file.";
                var nullable = $"{values.Key.Object} {string.Join(", ", paths)}: the combined {(one ? "value" : "values")} may be null, since the baseline's {(one ? "rests" : "rest")} on an unknown ({IrWireNames.Of(values.Key.Reason)}: {values.Key.Detail.TrimEnd('.')}). {never} Otherwise {(one ? "it is" : "they are")} settled once the baseline moves on to a release that types {them}.";
                yield return ModuleRun.Rooted(CliCodes.ClaimsOutOfEffect.At(at, nullable), project);
                continue;
            }

            var remedy = obj?.Kind == IrObjectKind.Query
                ? "A query file's paths can't be overridden yet."
                : !reached ? beyond : fromIr
                    ? $"The baseline {shown} is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file, where overriding {their} under \"paths\" with \"type\" and \"import\" types {them}, in the release too, in place of what it infers."
                    : $"To type {them}, override {their} under \"paths\" with \"type\" and \"import\": the {(one ? "override types" : "overrides type")} {them} in both databases, in the release in place of what it infers, and in the baseline {shown}, which is read with the config file.";
            var message = $"{values.Key.Object} {string.Join(", ", paths)}: the combined {(one ? "value is unknown, since the baseline's is" : "values are unknown, since the baseline's are")} ({IrWireNames.Of(values.Key.Reason)}: {values.Key.Detail.TrimEnd('.')}). {remedy} Otherwise {(one ? "it is" : "they are")} known once the baseline moves on to a release that types {them}.";
            yield return ModuleRun.Rooted(CliCodes.ClaimsOutOfEffect.At(at, message), project);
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
            IrCombinationKind.ParametersChangedInBaseline => (CliCodes.ClaimsOutOfEffect, $"{at}: {finding.What}. The combined function takes any value there. The release has no such change, so there is nothing to write: this ends once this release is the baseline."),
            IrCombinationKind.ParametersChangedInCandidate => (CliCodes.ClaimsOutOfEffect, $"{at}: {finding.What}. The combined function takes any value there. Write the change into the procedure's CREATE."),
        };

        // A procedure only the baseline has is placed nowhere: its place is in the baseline's source, not the module's.
        var obj = own.Objects.FirstOrDefault(o => o.Id == finding.Object);
        return ModuleRun.Rooted(code.At(obj is not null && SourceLocation.TryParse(obj.At, out var place) ? place : null, message), project);
    }
}

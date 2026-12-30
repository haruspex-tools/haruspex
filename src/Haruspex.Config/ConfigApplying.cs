using System.Globalization;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// One application of a config file to one document (<see cref="ConfigApplication.Apply"/>), as named steps over the state
/// they share: each procedure's overrides, then the warnings for what only a declaration or a path override could type, then
/// the names. The state is this run's own, made from the document at the start and never seen outside it.
/// </summary>
internal sealed class ConfigApplying
{
    private readonly IrDocument document;
    private readonly HaruspexConfig config;
    private readonly IReadOnlyList<ObjectName> procedures;
    private readonly IReadOnlyCollection<ObjectName>? selectedByFile;
    private readonly IrDocument? declaredDocument;
    private readonly IReadOnlyList<QueryFile> queries;
    private readonly Func<string, ObjectName?> holder;
    private readonly IReadOnlyCollection<ObjectName> calledDirectly;
    private readonly IReadOnlyCollection<ObjectName> calledOtherwise;
    private readonly Func<ObjectName, bool> isServers;

    private readonly List<Diagnostic> problems = [];
    private readonly Dictionary<string, IrObjectType> types;
    private readonly List<IrUnknown> unknowns;
    private readonly List<IrOverride> claims = [];
    private readonly OverrideApplier applier;
    private readonly EquatableArray<IrResult>?[] results;
    private readonly Dictionary<string, (string, JsonLocation?)> procedureNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonLocation> seen = new(StringComparer.Ordinal);
    private readonly HashSet<string> declaredHere = new(StringComparer.Ordinal);

    /// <summary>The state of one application; see <see cref="ConfigApplication.Apply"/> for each argument.</summary>
    public ConfigApplying(
        IrDocument document,
        HaruspexConfig config,
        IReadOnlyList<ObjectName> procedures,
        IReadOnlyCollection<ObjectName>? selectedByFile,
        Func<string, string> importFrom,
        IrDocument? declaredDocument,
        IReadOnlyList<QueryFile> queries,
        Func<string, ObjectName?> holder,
        IReadOnlyCollection<ObjectName> calledDirectly,
        IReadOnlyCollection<ObjectName> calledOtherwise,
        Func<ObjectName, bool> isServers)
    {
        this.isServers = isServers;
        this.queries = queries;
        this.holder = holder;
        this.calledDirectly = calledDirectly;
        this.calledOtherwise = calledOtherwise;
        this.document = document;
        this.config = config;
        this.procedures = procedures;
        this.selectedByFile = selectedByFile;
        this.declaredDocument = declaredDocument;
        types = document.Types.ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);
        unknowns = [.. document.Unknowns];
        applier = new OverrideApplier(types, unknowns, claims, problems, importFrom);
        results = [.. document.Objects.Select(o => o.Results)];
    }

    /// <summary>Applies the config: the overrides, the warnings, then the names.</summary>
    public Outcome<IrDocument> Apply()
    {
        foreach (var entry in config.Procedures)
            Override(entry);
        LeaveOutWhatIsNotReached();
        NameQuerySets();
        WarnOfResultsToDeclare();
        WarnOfValuesUnknownAfterCalls();
        return Named();
    }

    /// <summary>
    /// Takes away the unknowns inside a recursive function's type that an override has replaced: they are listed by the function's
    /// name (<c>&lt;kit.tree&gt;.label</c>), not under the path overridden, so they are looked for by what each procedure's results
    /// still reach. The output no longer holds the type, and an unknown it doesn't show isn't counted
    /// (docs/decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md).
    /// </summary>
    private void LeaveOutWhatIsNotReached()
    {
        var typed = claims.Where(c => c.Setting == IrOverrideSetting.Type).Select(c => c.Object).ToHashSet(StringComparer.Ordinal);
        if (!unknowns.Any(u => typed.Contains(u.Object) && u.Path.StartsWith('<')))
            return;
        var graph = IrTypeGraph.Of(document with { Types = types });
        for (var i = 0; i < document.Objects.Count; i++)
        {
            var id = document.Objects[i].Id;
            if (!typed.Contains(id) || results[i] is not { } kept)
                continue;
            var reached = graph.ReachableFrom(kept.Select(r => r.Type)).Select(name => types[name].Identity).OfType<IrTypeIdentity>()
                .Where(t => t.Owner == IrTypeOwner.Function).Select(t => $"<{t.Object}>").ToHashSet(StringComparer.Ordinal);
            unknowns.RemoveAll(u => u.Object == id && u.Path.StartsWith('<') && !reached.Contains(u.Path[..(u.Path.IndexOf('>', StringComparison.Ordinal) + 1)]));
        }
    }

    /// <summary>One procedure's overrides: found, selected and given once, then applied.</summary>
    private void Override(ProcedureOverride entry)
    {
        // Results alone may be declared for any procedure: one a selected procedure calls need not be selected, nor in
        // the project (a system procedure, another database's).
        var onlyDeclared = entry is DeclaredResultsOverride { Name: null, Sets: null };
        var target = procedures.Where(p => p.Equals(entry.Procedure)).ToList();
        if (target.Count == 0)
        {
            // A query file is typed from its own text alone, so an entry for one is refused as such, not as a procedure mistyped.
            if (document.Objects.FirstOrDefault(o => o.Kind == IrObjectKind.Query && string.Equals(o.Id, entry.Key, StringComparison.OrdinalIgnoreCase)) is { } query)
            {
                problems.Add(onlyDeclared
                    ? ConfigCodes.DeclarationUnused.At(entry.At, $"the declared results are not used: {query.Id} is a query file, which takes no entry under \"procedures\". Write it so that its results can be inferred, and remove the entry.")
                    : ConfigCodes.NoSuchProcedure.At(entry.At, $"{query.Id} is a query file, which takes no entry under \"procedures\". Remove the entry; what changes the file's types is its SQL and its comments."));
                return;
            }

            // A baseline may lack a procedure the release adds, which the combination says is in the release only (HAR6035).
            if (onlyDeclared)
                Unused(entry, entry.Procedure.ToString());
            else if (!config.AppliedToBaseline)
                problems.Add(ConfigCodes.NoSuchProcedure.At(entry.At, $"there is no procedure {entry.Key} in the project."));
            return;
        }

        var index = document.Objects.ToList().FindIndex(o => target.Any(t => t.ToString() == o.Id));
        if (index < 0 && onlyDeclared)
        {
            // Not selected: checked against what is inferred of it, and otherwise there for its callers. A baseline never has one
            // that disagrees here: it was left out before inference (BaselineDeclarations.TakenOfCallees).
            if (entry is DeclaredResultsOverride { Results: var declared } && declaredDocument?.Objects.FirstOrDefault(o => target.Any(t => t.ToString() == o.Id)) is { Results: { } inferred } checkedObject)
                Check(entry, declared, checkedObject.Id, inferred, declaredDocument.Types);
            else
                Unused(entry, target[0].ToString(), isServers(target[0]) ? target[0] : null);
            return;
        }

        if (index < 0)
        {
            // One left out for its name is no mistake of the config file's: HAR1029 says what became of it.
            if (!isServers(target[0]) && (selectedByFile is null || !selectedByFile.Contains(target[0])))
            {
                problems.Add(ConfigCodes.NotSelected.At(entry.At,
                    $"the procedure {target[0]} is not selected, so it can't be overridden. Overrides apply only to the procedures its schema's \"include\" selects and \"exclude\" leaves in."));
            }

            return;
        }

        var obj = document.Objects[index];
        if (seen.TryGetValue(obj.Id, out var earlier))
        {
            problems.Add(ConfigCodes.OverriddenTwice.At(entry.At,
                $"{obj.Id} already has overrides, at line {earlier.Line}; names are compared ignoring case, as SQL Server compares them. Merge the two."));
            return;
        }

        seen[obj.Id] = entry.At;
        if (entry.Name is { } name)
            procedureNames[obj.Id] = (name, entry.NameAt);
        Applied(entry, obj, index);
        if (entry.Sets is { } sets)
            NameSets((DiagnosticLocation?)entry.SetsAt ?? entry.At, obj, index, sets);
    }

    /// <summary>
    /// The sets a query file's <c>-- @sets</c> comment names, checked as a procedure's <c>sets</c> are (<see cref="SetNameRules"/>),
    /// each problem at the comment.
    /// </summary>
    private void NameQuerySets()
    {
        foreach (var query in queries.Where(q => q.Sets is not null))
        {
            var index = document.Objects.ToList().FindIndex(o => o.Kind == IrObjectKind.Query && o.Id == query.Path);
            if (index < 0 || query.Sets is not { } sets)
                continue;
            var names = new List<string>();
            var usable = true;
            foreach (var name in sets)
            {
                if (SetNameRules.Problem(name, names, config.Reserved) is { } problem)
                {
                    problems.Add(ConfigCodes.BadSetNames.At(query.SetsAt, $"-- @sets: '{name}' {problem}"));
                    usable = false;
                }

                names.Add(name);
            }

            if (usable)
                NameSets(query.SetsAt, document.Objects[index], index, sets);
        }
    }

    /// <summary>
    /// The sets' names, given to the results they name, one each and in order: all or none, so a list that names more or fewer
    /// sets than the procedure is known to return is refused, naming both counts. A set a newer database returns after these is
    /// still ignored by the function (decision 0063), so naming them is how a set added later stays additive
    /// (<c>docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md</c>).
    /// </summary>
    private void NameSets(DiagnosticLocation? at, IrObject obj, int index, EquatableArray<string> sets)
    {
        if (results[index] is not { } known)
        {
            // The release may list the results a baseline can't, and the combination says their names aren't in effect (HAR6048).
            if (config.AppliedToBaseline)
                return;
            var remedy = obj.Kind == IrObjectKind.Query
                ? "Remove -- @sets, or write the file so that its results can be inferred."
                : "Declare its results under \"results\", or remove \"sets\".";
            problems.Add(ConfigCodes.SetsMiscounted.At(at,
                $"names {Sets(sets.Count)}, but the result sets of {obj.Id} can't be listed, so there are none to name. {remedy}"));
            return;
        }

        if (known.Count != sets.Count && config.AppliedToBaseline)
        {
            if (known.Count < sets.Count)
                results[index] = [.. known.Select((result, i) => result with { Name = sets[i] })];
            return;
        }

        if (known.Count != sets.Count)
        {
            problems.Add(ConfigCodes.SetsMiscounted.At(at,
                $"names {Sets(sets.Count)}, but {obj.Id} returns {(known.Count == 0 ? "none" : Sets(known.Count))}. Name every set it returns, in order, or none."));
            return;
        }

        results[index] = [.. known.Select((result, i) => result with { Name = sets[i] })];
    }

    /// <summary>A number of result sets in words: "one result set", "3 result sets".</summary>
    private static string Sets(int count) => count == 1 ? "one result set" : count.ToString(CultureInfo.InvariantCulture) + " result sets";

    /// <summary>
    /// A selected procedure's overrides: declared results checked or put in place of unknown ones, or path overrides. Applied to a
    /// baseline, the file describes the release, so an entry the baseline's procedure can't take is left out there, place by place,
    /// and its inference stands: results it infers aren't checked against a declaration of the release's, and a path override its
    /// results can't take isn't applied. The combination says what of the release's claims that leaves out of effect (HAR6048).
    /// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
    /// </summary>
    private void Applied(ProcedureOverride entry, IrObject obj, int index)
    {
        switch (entry)
        {
            case DeclaredResultsOverride when results[index] is not null && config.AppliedToBaseline:
                break;
            case DeclaredResultsOverride { Results: var declaration } when results[index] is { } inferred:
                Check(entry, declaration, obj.Id, inferred, types);
                break;
            case DeclaredResultsOverride { Results: var declaration }:
                // The results the project can't show are the declared ones: a claim, listed as one, and still checked at
                // runtime by the generated validator.
                results[index] = ConfigApplication.Declared(declaration, obj.Id, types);
                unknowns.RemoveAll(u => u.Object == obj.Id && u.Path == "results");
                claims.Add(new IrOverride(obj.Id, "results", IrOverrideSetting.Results, declaration.Why));
                declaredHere.Add(obj.Id);
                break;
            case InferredResultsOverride { Paths: var paths }:
                foreach (var path in paths)
                    results[index] = applier.Apply(obj, results[index], path, leaveOutRefused: config.AppliedToBaseline);
                break;
        }
    }

    /// <summary>
    /// A selected procedure whose results are unknowable and not declared: generation goes ahead (<c>haruspex check</c> fails it,
    /// HAR6016), but the statement is named, with what to declare.
    /// </summary>
    private void WarnOfResultsToDeclare()
    {
        for (var i = 0; i < document.Objects.Count; i++)
        {
            var obj = document.Objects[i];
            if (results[i] is not null || declaredHere.Contains(obj.Id)
                || unknowns.FirstOrDefault(u => u.Object == obj.Id && u.Path == "results" && ConfigApplication.Unknowable.Contains(u.Reason)) is not { } why)
            {
                continue;
            }

            var file = config.File.Length == 0 ? HaruspexConfig.FileName : Path.GetFileName(config.File);

            // A query file's results aren't declared in the config file yet; what it runs can be declared where it is a procedure.
            var reached = Reached(obj, why) is { } name ? $", or declare the results of {name}" : "";
            var declare = obj.Kind == IrObjectKind.Query
                ? $"A query file's results can't be declared: write it so that they can be inferred{reached}."
                : $"Declare them in {file} under {new IrConfigEntry(obj.Id, null, IrOverrideSetting.Results).Place}, as \"none\" or a JSON Schema{reached}.";
            problems.Add(ConfigCodes.ResultsToDeclare.At(config.Location, $"{obj.Id}: its result sets are unknown: {why.Detail} ({why.At}) {declare}", obj.Id));
        }
    }

    /// <summary>
    /// The other procedure whose results may be declared where <paramref name="why"/> leaves an object's unknown: the one whose text
    /// holds the statement, where a call reaches it; null where the statement is in the object's own text. A procedure called that the
    /// project doesn't have isn't offered, since an unknown doesn't say whether it is of this database, and no entry names another's.
    /// </summary>
    private string? Reached(IrObject obj, IrUnknown why) =>
        holder(why.At)?.ToString() is { } other && other != obj.Id ? $"{other}, which holds the statement" : null;

    /// <summary>
    /// Values a call that isn't followed leaves unknown, under <c>INSERT … EXEC</c>: its results went into a temporary table,
    /// which is unknown after it. A declaration can't help there (what a call does to temporary tables is never known from
    /// it), but a path override can, so the warning says so. One warning per call, naming it.
    /// </summary>
    private void WarnOfValuesUnknownAfterCalls()
    {
        for (var i = 0; i < document.Objects.Count; i++)
        {
            var obj = document.Objects[i];
            if (results[i] is null)
                continue;
            // A value of known type that may be null only for such an unknown (decision 0223) is said apart: its remedy is to declare
            // it never null, not to type it.
            foreach (var call in unknowns.Where(u => u.Object == obj.Id && u.Path != "results" && ConfigApplication.Unknowable.Contains(u.Reason))
                .GroupBy(u => (u.Detail, Known: IrUnknownPlaces.TypeIsKnown(types, results[i], u))))
            {
                var paths = call.Select(u => u.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                var one = paths.Count == 1;
                if (call.Key.Known)
                {
                    var never = obj.Kind == IrObjectKind.Query
                        ? "A query file's paths can't be overridden yet."
                        : call.All(u => IrWaysOut.Reaches(document, u))
                            ? $"If the data rules out null, override {(one ? "its path" : "their paths")} under \"paths\" with \"nullable\": false and why."
                            : $"{(one ? "It is" : "One of them is")} inside a value of several types, or of a type several procedures share, which no path reaches, so only a change to the SQL settles it.";
                    problems.Add(ConfigCodes.UnknownAfterCall.At(config.Location,
                        $"{obj.Id}: {string.Join(", ", paths)}: {call.Key.Detail} A declaration can't settle {(one ? "it" : "them")}: after a call that is not followed, temporary tables are unknown even when its results are declared. {never}"));
                    continue;
                }

                var type = obj.Kind == IrObjectKind.Query
                    ? "A query file's paths can't be overridden yet."
                    : ToType(call);
                problems.Add(ConfigCodes.UnknownAfterCall.At(config.Location,
                    $"{obj.Id}: {string.Join(", ", paths)} {(one ? "is" : "are")} unknown: {call.Key.Detail} A declaration can't type {(one ? "it" : "them")}: after a call that is not followed, temporary tables are unknown even when its results are declared. {type}"));
            }
        }
    }

    /// <summary>
    /// How to type values a call leaves unknown: each by its own path, or, inside a value of several types, by the path of the whole
    /// value, which the message names since it isn't the one it lists.
    /// </summary>
    private string ToType(IEnumerable<IrUnknown> values)
    {
        const string Setting = "with \"type\" and \"import\".";
        var entries = values.Select(u => IrWaysOut.Of(document, u).Select(w => w.Entry).OfType<IrConfigEntry>().FirstOrDefault() is { Path: { } path }
            ? (Path: path, Whole: !IrWaysOut.Reaches(document, u))
            : ((string Path, bool Whole)?)null).ToList();
        if (entries.All(e => e is { Whole: false }))
            return $"To type the value, override its path under \"paths\" {Setting}";
        var wholes = entries.OfType<(string Path, bool Whole)>().Where(e => e.Whole).Select(e => $"\"{e.Path.Replace("\"", "\\\"", StringComparison.Ordinal)}\"").Distinct(StringComparer.Ordinal).ToList();
        return wholes.Count == 0
            ? "No path reaches the value, so only a change to the SQL settles it."
            : $"No path reaches inside a value of several types: to type it, override the whole value, {string.Join(", ", wholes)}, under \"paths\" {Setting}";
    }

    /// <summary>The document with every name settled, its claims listed; or, after an error anywhere, every problem.</summary>
    private Outcome<IrDocument> Named()
    {
        var settler = new NameSettler(config, types, procedureNames, applier.Names, problems);
        if (problems.Any(p => p.IsError) || settler.Settle(document with { Unknowns = [.. unknowns] }, results) is not { } named)
            return new Failed<IrDocument>([.. problems]);
        return new Succeeded<IrDocument>(named with { Overrides = [.. document.Overrides, .. claims] }, [.. problems]);
    }

    /// <summary>A declaration of results haruspex infers: an error if they differ, a warning if not (it can go).</summary>
    private void Check(ProcedureOverride entry, ResultsDeclaration declared, string id, IReadOnlyList<IrResult> inferred, IReadOnlyDictionary<string, IrObjectType> inferredTypes) =>
        problems.Add(ResultsComparison.Difference(inferred, inferredTypes, declared) is { } difference
            ? ConfigCodes.DeclarationDisagrees.At(DeclaredAt(entry),
                $"haruspex infers the results of {id}, and {Declaration(entry)} disagrees at {difference} A declaration is for results that can't be inferred; to correct inferred results, override a path under \"paths\".")
            : ConfigCodes.DeclarationAgrees.At(DeclaredAt(entry),
                $"{DeclaredResults(entry)} agree with the inference, which already infers the results of {id}. {ConfigApplication.RemoveDeclaration}"));

    /// <summary>
    /// Where an entry's results are declared: in the entry, or by the property in the SQL that names their file
    /// (<see cref="DeclaredResultsOverride.DeclaredAt"/>), which a message names as the place to change.
    /// </summary>
    private static DiagnosticLocation DeclaredAt(ProcedureOverride entry) => (entry as DeclaredResultsOverride)?.DeclaredAt ?? entry.At;

    /// <summary>The declaration as a message names it: the config file's, or the SQL's, by its property and file.</summary>
    private static string Declaration(ProcedureOverride entry) =>
        entry is DeclaredResultsOverride { DeclaredBy: { } by } ? $"the declaration in the SQL ({by})" : "the declaration";

    /// <summary>The declared results as a message names them: the config file's, or the SQL's, by its property and file.</summary>
    private static string DeclaredResults(ProcedureOverride entry) =>
        entry is DeclaredResultsOverride { DeclaredBy: { } by } ? $"the results declared in the SQL ({by})" : "the declared results";

    /// <summary>A declaration of a procedure that is not selected is there for its callers; with none, it does nothing.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="name">The procedure's name.</param>
    /// <param name="servers">Its name where that means SQL Server's own, so that no call runs the project's; else null.</param>
    private void Unused(ProcedureOverride entry, string name, ObjectName? servers = null)
    {
        // The SQL's declaration is the database's, for every application that reads it: one that calls none of its procedures has
        // nothing to remove (docs/decisions/0152-a-procedure-s-results-may-be-declared-in-the-sql.md).
        if (entry is DeclaredResultsOverride { DeclaredBy: not null })
            return;
        if (servers is { } kept)
        {
            // A call of one is of the server's, whose results are declared by its own name (Binder.BindProcedure).
            var callers = kept.Name.StartsWith("sp_", StringComparison.OrdinalIgnoreCase) ? $" What SQL Server's own returns is declared under procedures[\"sys.{kept.Name}\"]." : "";
            problems.Add(ConfigCodes.DeclarationUnused.At(entry.At,
                $"the declared results are not used: {name} is a name SQL Server keeps for an object of its own, so no call runs the project's procedure, which is left out.{callers}"));
            return;
        }

        if (!document.Overrides.Any(o => string.Equals(o.Via, name, StringComparison.OrdinalIgnoreCase)))
        {
            var called = calledDirectly.Contains(entry.Procedure) ? "the results of what calls it can't be listed"
                : calledOtherwise.Contains(entry.Procedure) ? "every call of it that haruspex reads is under WITH RESULT SETS or INSERT … EXEC, there or in a caller, where declared results have no effect"
                : "haruspex reads no call of it in what is selected";
            problems.Add(ConfigCodes.DeclarationUnused.At(entry.At, $"the declared results are not used: {name} is not selected, and {called}."));
        }
    }
}

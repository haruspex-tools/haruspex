using Haruspex.Cli.Output;
using Haruspex.Config;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Cli;

/// <summary>
/// <c>haruspex check</c>: the module the shared steps give (<see cref="ModuleRun"/>), each unknown in it noted, then compared
/// with the files in the output folder (in CI, the ones committed), claim by claim (<see cref="IrComparison"/>) and as text, without writing
/// anything. It fails when a claim would change, when there is nothing to compare with, and when the module leaves what the
/// config file selected unknown: results that can't be listed, or, if the file says so, any value. Why it compares claims and
/// not files, and why it fails when nothing is committed: docs/decisions/0050-check-compares-claims-not-files.md. With a
/// baseline, it also fails on what the application already running would fail on (<see cref="BaselineCheck"/>).
/// </summary>
internal static class Check
{
    /// <summary>Runs the command over one module, saying each step to <paramref name="progress"/>.</summary>
    public static ModuleReport Run(RunRequest request, Progress progress)
    {
        var emitted = ModuleRun.Emitted(request, progress);
        if (emitted is not Succeeded<EmittedModule> { Value: var module })
            return new ModuleReport(CommandName.Check, request, emitted.Diagnostics, ModuleRun.ExitCode(emitted.Diagnostics)) { Said = OneStatement.Failed(emitted.Diagnostics) };

        // Each unknown is noted before the comparison, so a failed check says them too.
        var unknowns = ModuleRun.Notes(module);

        // --fit-only asks for the fit alone, as a database's pipeline does against an application's committed IR, where the
        // exact comparison would refuse every change the fit allows; otherwise the two are made side by side.
        if (request.FitOnly && module.Baseline is null)
        {
            return new ModuleReport(CommandName.Check, request, [CliCodes.FitWithoutBaseline.At(null,
                "--fit-only judges the module against a baseline alone, and none is given. Give --baseline, or \"baseline\" in the config file; or leave out --fit-only to compare with the output folder.")], HaruspexCli.ExitCodes.Usage);
        }

        var withOut = !request.FitOnly;
        if (withOut)
            progress.Step($"comparing with {DisplayPath.From(request.WorkingDirectory, module.Out)}");
        var compared = Compared(request, module, withOut, module.Baseline is { } given ? DisplayPath.From(request.WorkingDirectory, given.Path) : null);
        IReadOnlyList<Diagnostic> fit = [];
        if (module.Baseline is { } baseline)
        {
            progress.Step($"comparing with the baseline {DisplayPath.From(request.WorkingDirectory, baseline.Path)}");
            fit = BaselineCheck.Run(module, baseline);
        }

        var (kept, acknowledged) = Acknowledgements.Apply([.. emitted.Diagnostics, .. module.Combination], module.Config, sayUnused: request.Include.Count == 0);
        Diagnostic[] found = [.. kept, .. unknowns.Select(u => u.Note).OfType<Diagnostic>(), .. compared, .. fit];
        var failures = compared.Concat(fit).Concat(module.Combination).Where(d => d.IsError).ToList();
        return new ModuleReport(CommandName.Check, request, [.. found], failures.Count == 0 ? HaruspexCli.ExitCodes.Success : ModuleRun.ExitCode(failures))
        {
            Said = OneStatement.Checked(found, module),
            Out = withOut ? module.Out : null,
            Baseline = module.Baseline?.Path,
            JsonNotCompared = module.Baseline is { } known ? [.. BaselineCheck.JsonNotCompared(known.Document, module.Database, judged: true)] : [],
            CollationNotCompared = module.Baseline is { } before && IrFit.IsCollationUnknown(before.Document, module.Database),
            Document = module.Document,
            FailsOnUnknowns = module.Config.CheckUnknowns == CheckUnknowns.Fail,
            Unknowns = unknowns,
            Acknowledged = acknowledged,
        };
    }

    /// <summary>
    /// What would fail the check: the module incomplete, and, when <paramref name="withOut"/>, its differences from the files in the
    /// output folder. The two don't depend on each other, so each is said whatever the other finds.
    /// </summary>
    private static List<Diagnostic> Compared(RunRequest request, EmittedModule module, bool withOut, string? baseline) => withOut ? [.. Incomplete(module, baseline), .. Differences(request, module)] : [.. Incomplete(module, baseline)];

    /// <summary>
    /// A selected procedure whose result sets can't be listed and aren't declared: being selected is a claim that it is an
    /// interface, which the module can't check. And, when <c>check.unknowns</c> is <c>fail</c>, any unknown. With a baseline,
    /// shown as <paramref name="baseline"/>, the remedy is one that works for it (<see cref="Remedy"/>).
    /// </summary>
    private static IEnumerable<Diagnostic> Incomplete(EmittedModule module, string? baseline)
    {
        var file = module.Config.File.Length == 0 ? HaruspexConfig.FileName : Path.GetFileName(module.Config.File);
        foreach (var obj in module.Document.Objects.Where(o => o.Results is null).OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            var said = obj.Kind == IrObjectKind.Query
                ? RefusedQuery(module, obj.Id) ?? $"{obj.Id}: its result sets are unknown{Statement(module, obj.Id)} The check passes a query file only when they are known. {Changed(module.Database, obj.Id) ?? "Write it so that they can be inferred"}, or leave it out of \"queries\"."
                : Refused(module, obj.Id) ?? RefusedByBaseline(module, obj.Id, baseline) ?? Remedy(module, obj.Id, file, baseline);
            yield return At(module, obj, CliCodes.ResultsUnknown, said) with { Subject = obj.Id };
        }

        var unknowns = module.Document.Unknowns.Count;
        if (module.Config.CheckUnknowns == CheckUnknowns.Fail && unknowns > 0)
        {
            yield return CliCodes.UnknownsFail.At(module.Config.Location,
                $"{unknowns} unknown{(unknowns == 1 ? "" : "s")} in the module, each said above, and \"check\": {{ \"unknowns\": \"fail\" }} fails the check on any. Type each (an override, declared results, or for one that is refused a change to the SQL), or set it to \"report\".");
        }
    }

    /// <summary>
    /// What HAR6016 says of a procedure whose SQL the release's database refuses, or may: no declaration makes a call of it return,
    /// so none is asked for, with a baseline or without. Null where something else makes its results unknown.
    /// Why: docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md.
    /// </summary>
    private static string? Refused(EmittedModule module, string id) =>
        RefusalOf(module.Database, id) is { } refused
            ? $"{id}: its result sets are unknown, since the database refuses the SQL they come from, or may, when that is created or when it runs. To pass the check, change the SQL, or the declared compatibility level, as said here, or leave the procedure out of the selection. {refused.Detail}"
            : null;

    /// <summary>What it says of a query file whose SQL the database refuses, or may; null where something else makes its results unknown.</summary>
    private static string? RefusedQuery(EmittedModule module, string id) =>
        RefusalOf(module.Database, id) is { } refused
            ? $"{id}: its result sets are unknown, since the database refuses its SQL, or may. To pass the check, change the SQL, or the declared compatibility level, as said here, or leave it out of \"queries\". {refused.Detail}"
            : null;

    /// <summary>
    /// What it says of a procedure the release lists, whose SQL the baseline's database refuses, or may. The declaration
    /// <see cref="Remedy"/> would ask for is of a procedure whose calls fail there, so none is asked for; null for any other.
    /// </summary>
    private static string? RefusedByBaseline(EmittedModule module, string id, string? shown) =>
        module.Baseline is { } baseline && shown is not null && RefusalOf(baseline.Document, id) is { } refused && module.Database.Objects.Any(o => o.Id == id && o.Results is not null)
            ? $"{id}: its result sets are unknown, since the baseline's can't be listed: its database refuses the SQL they come from, or may, when that is created or when it runs. To pass the check, leave the procedure out of the selection; otherwise they are known once the baseline moves on to a release whose results can be listed. In the baseline {shown}: {refused.Detail}"
            : null;

    private static IrUnknown? RefusalOf(IrDocument document, string id) =>
        document.Unknowns.FirstOrDefault(u => u.Object == id && u.Path == "results" && u.Reason == IrUnknownReason.Refused);

    /// <summary>
    /// What HAR6016 says of a procedure whose combined results can't be listed: a remedy that works for the baseline given. Where
    /// the release lists them, only the baseline can't: a source baseline is read with the config file, so a declaration there
    /// lists its results; an IR baseline isn't, so a declaration lists them only once it is given as its source, and one already
    /// there, the procedure's or the callee's its results rest on, isn't asked for again. Where the release can't list them either, the declaration is the release's remedy as in a
    /// plain run, and an IR baseline still can't take it. Leaving the procedure out of the selection always works, and the baseline
    /// moving on does too, so no remedy is the only one where it does nothing.
    /// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
    /// </summary>
    private static string Remedy(EmittedModule module, string id, string file, string? shown)
    {
        const string Head = "its result sets are unknown";
        const string Passes = "The check passes a selected procedure only when they are known or declared.";
        const string Known = "The check passes a selected procedure only when they are known.";
        var statement = Statement(module, id);
        var change = Changed(module.Database, id);
        var declare = $"{(change is null ? "Declare" : $"{change}, or declare")} them in {file} under {new IrConfigEntry(id, null, IrOverrideSetting.Results).Place}, as \"none\" or a JSON Schema, or leave the procedure out of the selection.";
        if (!Declares(module.Database, id))
            return $"{id}: {Head}{statement} {Known} {(change is null ? "Leave" : $"{change}, or leave")} the procedure out of the selection.";
        var plain = $"{id}: {Head}{statement} {Passes} {declare}";
        if (module.Baseline is not { } baseline || shown is null)
            return plain;
        var fromIr = baseline.IsIr;
        if (module.Database.Objects.FirstOrDefault(o => o.Id == id) is not { Results: not null })
        {
            return fromIr && baseline.Document.Objects.FirstOrDefault(o => o.Id == id) is { Results: null }
                ? $"{plain} The baseline {shown} is an IR file, to which the config file isn't applied, so its result sets stay unknown until it is given as its source (a .dacpac, a .sqlproj or a folder), which is read with the declaration, or moves on to a release whose results can be listed."
                : plain;
        }

        const string Otherwise = "leave the procedure out of the selection; otherwise they are known once the baseline moves on to a release whose results can be listed.";
        if (!Declares(baseline.Document, id))
            return $"{id}: {Head}, since the baseline's can't be listed. {Known} To pass it, {Otherwise}";
        // The release's results may rest on a declaration already there: the procedure's own, or a callee's its results are.
        var declared = module.Config.Procedures.OfType<DeclaredResultsOverride>().Any(p => p.Procedure.ToString() == id);
        // A callee's declared in the release's SQL (decision 0152) isn't the config file's, which alone a baseline is read with.
        var through = module.Database.Overrides
            .Where(o => o.Object == id && o.Path == "results" && o.Setting == IrOverrideSetting.Results && o.Via is not null)
            .Select(o => o.Via)
            .FirstOrDefault(via => module.Config.Procedures.OfType<DeclaredResultsOverride>().Any(p => string.Equals(p.Procedure.ToString(), via, StringComparison.OrdinalIgnoreCase)));
        var remedy = !fromIr
            ? $"Declare them in {file} under {new IrConfigEntry(id, null, IrOverrideSetting.Results).Place}, as \"none\" or a JSON Schema: the baseline {shown} is read with the config file, whose declaration lists them."
            : declared
                ? $"The baseline {shown} is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the declaration in {file}, which lists them."
                : through is not null
                    ? $"The baseline {shown} is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the declaration in {file} of {through}'s results, which lists them."
                    : $"The baseline {shown} is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file, where a declaration under {new IrConfigEntry(id, null, IrOverrideSetting.Results).Place} lists them.";
        return $"{id}: {Head}, since the baseline's can't be listed. {Passes} {remedy} Or {Otherwise}";
    }

    /// <summary>The statement that leaves an object's results unknown and why, as the end of the sentence that says they are.</summary>
    private static string Statement(EmittedModule module, string id) =>
        OneStatement.Of(module, id) is { } unknown ? $": {unknown.Detail} ({unknown.At})" : ".";

    /// <summary>Whether a declaration is a way out of a procedure's unknown results in <paramref name="document"/>, as it is where nothing there makes them unknown.</summary>
    private static bool Declares(IrDocument document, string id)
    {
        var unknowns = document.Unknowns.Where(u => u.Object == id && u.Path == "results").ToList();
        return unknowns.Count == 0 || unknowns.Any(u => IrWaysOut.Of(document, u).Any(w => w.Entry is not null));
    }

    /// <summary>The change to the SQL that would make an object's results known, as the start of a sentence; null where none would.</summary>
    private static string? Changed(IrDocument document, string id)
    {
        var change = document.Unknowns.Where(u => u.Object == id && u.Path == "results").Select(u => IrWaysOut.SqlChange(u.Reason)).FirstOrDefault(c => c is not null);
        return change is null ? null : char.ToUpperInvariant(change[0]) + change[1..];
    }

    /// <summary>
    /// The module's differences from the files in the output folder: each change of claim at its procedure; otherwise each emitted file whose
    /// text differs, line endings aside (git may convert them on checkout). Nothing to compare with is one error saying why.
    /// </summary>
    private static IEnumerable<Diagnostic> Differences(RunRequest request, EmittedModule module) => Committed(request, module) switch
    {
        Failed<CommittedOutput> failed => failed.Diagnostics,
        Succeeded<CommittedOutput> { Value: var committed } => Differences(module, committed),
    };

    /// <summary>
    /// What the output folder holds to compare with: the IR, each of the module's files in its order, and the list of files. Like each
    /// value handed from one step to the next, a class: nothing compares two.
    /// </summary>
    private sealed class CommittedOutput(IrDocument ir, IReadOnlyList<string> files, EarlierList.Readable list)
    {
        public IrDocument Ir { get; } = ir;

        public IReadOnlyList<string> Files { get; } = files;

        public EarlierList.Readable List { get; } = list;
    }

    private static IEnumerable<Diagnostic> Differences(EmittedModule module, CommittedOutput committed)
    {
        // A file generate would remove is said whatever else differs: it is no claim of the IR's, and nothing else says it.
        var stale = NoLongerWritten(module, committed.List);
        var changes = IrComparison.Compare(committed.Ir, module.Document);
        if (changes.Count > 0)
            return [.. changes.Select(change => Placed(module, change, Object(change, committed.Ir, module.Document))), .. stale];

        // The list differs wherever a file would be removed, which those files' own errors say better; otherwise, it is compared
        // as each emitted file is.
        var listPath = Path.Join(module.Out, OutputList.FileName);
        IEnumerable<Diagnostic> list = stale.Count > 0
            ? []
            : OutputList.Of(Written(module), listPath, "The list in the output folder isn't compared with it.") switch
            {
                Succeeded<FilesList> { Value: var files } => TextDiffers(listPath, committed.List.Text, OutputList.Text(files)),
                Failed<FilesList> failed => failed.Diagnostics,
            };
        return
        [
            .. module.Files.Zip(committed.Files).SelectMany(pair => TextDiffers(module.PathOf(pair.First), pair.Second, pair.First.Text)),
            .. list,
            .. stale,
        ];
    }

    /// <summary>The names of the files <c>generate</c> writes for <paramref name="module"/>, as its list names them: the IR and each emitted file.</summary>
    private static IEnumerable<string> Written(EmittedModule module) => [HaruspexCli.IrFileName, .. module.Files.Select(f => f.Name)];

    /// <summary>Each file the list names that <c>generate</c> would remove now, as <see cref="Generate"/> would find it (<see cref="StaleFiles"/>).</summary>
    private static List<Diagnostic> NoLongerWritten(EmittedModule module, EarlierList.Readable list) =>
    [
        .. StaleFiles.Of(module.Out, list.Entries, Written(module)).Stale.Select(entry => CliCodes.NoLongerWritten.At(new FileLocation(StaleFiles.PathOf(module.Out, entry)),
            "generate wrote this file last and doesn't write it now, so the next run removes it. Run haruspex generate, and commit the removal with the rest.")),
    ];

    /// <summary>
    /// An error at <paramref name="path"/> when the text in the output folder, <paramref name="committed"/>, isn't what haruspex
    /// writes, <paramref name="now"/>, line endings aside (git may convert them on checkout); nothing when it is.
    /// </summary>
    private static Diagnostic[] TextDiffers(string path, string committed, string now) =>
        FirstDifference(committed.Replace("\r\n", "\n", StringComparison.Ordinal), now) is { } line
            ? [CliCodes.ModuleDiffers.At(new FileLocation(path),
                $"line {line.Number} is {line.Committed} where haruspex now writes {line.Now}, though no claim the IR makes has changed. A comment written from a reason (why a value is unknown, why a result may be absent) changes so; so does a module another version of haruspex wrote, or one edited. Run haruspex generate, and read the change to the module before committing it.")]
            : [];

    /// <summary>The first line where the module in the output folder and the one haruspex writes differ, each cut short and quoted; null when none does.</summary>
    private static (int Number, string Committed, string Now)? FirstDifference(string committed, string now)
    {
        // Each module ends with a line break, which ends its last line rather than beginning one more.
        var was = committed.TrimEnd('\n').Split('\n');
        var written = now.TrimEnd('\n').Split('\n');
        for (var i = 0; i < Math.Max(was.Length, written.Length); i++)
        {
            var before = i < was.Length ? was[i] : null;
            var after = i < written.Length ? written[i] : null;
            if (before != after)
                return (i + 1, Quoted(before), Quoted(after));
        }

        return null;

        static string Quoted(string? line) => line switch
        {
            null => "nothing (the module ends before)",
            { Length: > LineShown } => $"`{line[..LineShown]}…`",
            _ => $"`{line}`",
        };
    }

    /// <summary>The most of a line a message quotes.</summary>
    private const int LineShown = 100;

    /// <summary>
    /// The IR in the output folder and each of the module's files, in their order; or why there are none to compare with: missing, of another
    /// version, or not readable as IR.
    /// </summary>
    private static Outcome<CommittedOutput> Committed(RunRequest request, EmittedModule module)
    {
        var earlier = EarlierOutput.Read(module);
        var listPath = Path.Join(module.Out, OutputList.FileName);
        if (earlier.Unreadable.Count > 0 || earlier.List is EarlierList.Unreadable)
        {
            return new Failed<CommittedOutput>([
                .. earlier.Unreadable.Select(u => CliCodes.CommittedUnreadable.At(new FileLocation(u.Key), $"this file can't be read: {u.Value}")),
                .. earlier.List is EarlierList.Unreadable { Problem: var problem }
                    ? [CliCodes.CommittedUnreadable.At(new FileLocation(listPath), $"this list of the files generate wrote can't be read: {problem} Run haruspex generate to write it again.")]
                    : Array.Empty<Diagnostic>(),
            ]);
        }

        // The list is a generated file like the others: without it committed, generate on a fresh checkout would remove nothing.
        var missing = module.Files.Select(module.PathOf).Where((_, i) => earlier.Files[i] is null).ToList();
        if (earlier.Ir is EarlierIr.Absent)
            missing.Insert(0, module.IrPath);
        if (earlier.List is not EarlierList.Readable)
            missing.Add(listPath);
        if (missing.Count > 0)
        {
            return ModuleRun.Refused<CommittedOutput>(CliCodes.NothingCommitted,
                $"nothing to compare with: {EnglishList.Of([.. missing.Select(f => DisplayPath.From(request.WorkingDirectory, f))])} {(missing.Count == 1 ? "isn't" : "aren't")} there. Run haruspex generate, read what it writes, and commit it.");
        }

        var at = new FileLocation(module.IrPath);
        var emitted = EnglishList.Of([.. module.Files.Select(f => DisplayPath.From(request.WorkingDirectory, module.PathOf(f)))]);
        return earlier.Ir switch
        {
            EarlierIr.Readable { Document: var document } => new Succeeded<CommittedOutput>(new CommittedOutput(document, [.. earlier.Files.OfType<string>()], (EarlierList.Readable)earlier.List)),
            EarlierIr.OtherVersion { Version: var version } => new Failed<CommittedOutput>([CliCodes.CommittedOtherVersion.At(at,
                $"this file is IR {version}, and this haruspex reads IR {EnglishList.Of([.. IrDocument.ReadableVersions])}, so the two can't be compared claim by claim. Run haruspex generate with this version, read the change to {emitted} before committing it, and commit {(module.Files.Count == 1 ? "both" : "them all")}.")]),
            EarlierIr.Unreadable unreadable => new Failed<CommittedOutput>([CliCodes.CommittedUnreadable.At(at, unreadable.AsIr
                ? $"this file can't be read as IR: {unreadable.Problem} Run haruspex generate to write it again."
                : $"this file can't be read: {unreadable.Problem}")]),

            // An absent IR is reported as missing above. The arm is a discard because the analyser that checks a switch over a
            // closed hierarchy covers each case doesn't look at this assembly (EarlierIr).
            _ => throw new InvalidOperationException($"No IR to compare with: {earlier.Ir}."),
        };
    }

    /// <summary>The object a change is in: the module's, or the earlier one's for an object the module no longer has; null for the document's own.</summary>
    private static IrObject? Object(IrChange change, IrDocument committed, IrDocument document) =>
        document.Objects.FirstOrDefault(o => o.Id == change.Object) ?? committed.Objects.FirstOrDefault(o => o.Id == change.Object);

    /// <summary>
    /// A change of claim, at the place in the SQL it comes from when the IR says: for a value that became nullable, the first of
    /// its reasons that has a place (the column declared nullable, the outer join, the expression that may give null).
    /// Otherwise at its object, since the IR records no place for a field's own definition, nor for a value that is gone.
    /// </summary>
    private static Diagnostic Placed(EmittedModule module, IrChange change, IrObject? obj) =>
        change.NullableBecause.Select(r => module.Project.PlaceOf(r.At)).FirstOrDefault(at => at is not null) is { } reason
            ? ModuleRun.Rooted(CliCodes.ClaimChanged.At(reason, change + ExplainPointer.Of(module.Document, change)), module.Project)
            : At(module, obj, CliCodes.ClaimChanged, change + ExplainPointer.Of(module.Document, change));

    /// <summary>A diagnostic at the object's place in the SQL, under the folder it was read from; with no place when there is none.</summary>
    private static Diagnostic At(EmittedModule module, IrObject? obj, DiagnosticCode code, string message) =>
        ModuleRun.Rooted(code.At(obj is not null && SourceLocation.TryParse(obj.At, out var at) ? at : null, message), module.Project);
}

using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

namespace Haruspex.Cli.Output;

/// <summary>
/// A run's report as text, for a person: the summary on standard output, then the errors and warnings in full on standard
/// error, as compilers write them. The command is run many times a day, so by default it says what it did and what needs
/// attention, and counts the rest: each note is a flag away (<c>--verbose</c>). What it prints, mode by mode:
/// docs/command-line.md; why: docs/decisions/0064-the-command-line-s-output-is-designed.md.
/// </summary>
/// <param name="detail">How much to say.</param>
/// <param name="outputStyle">How standard output is styled.</param>
/// <param name="errorStyle">How standard error is styled.</param>
/// <param name="workingDirectory">The folder paths are shown from.</param>
internal sealed class TextReport(OutputDetail detail, TextStyle outputStyle, TextStyle errorStyle, string workingDirectory)
{
    /// <summary>Writes the report of <paramref name="run"/>.</summary>
    public void Write(RunReport run, TextWriter output, TextWriter error)
    {
        foreach (var refused in run.Refused)
            error.WriteLine(Line(refused));
        foreach (var warning in run.Warnings.Where(Shows))
            error.WriteLine(Line(warning));

        foreach (var module in run.Modules)
        {
            // Under --quiet a module is named only when it has an error to say, so the error says which module it is in.
            if (run.Several && (detail != OutputDetail.Quiet || module.Diagnostics.Any(d => d.IsError)))
                error.WriteLine($"haruspex: module {Shown(module.Config ?? "")}");
            Write(module, output, error);
        }

        if (run.Several && run.Refused.Count == 0 && detail != OutputDetail.Quiet)
        {
            var failed = run.Modules.Where(m => !m.Succeeded).Select(m => Shown(m.Config ?? "")).ToList();
            var modules = Counted(run.Modules.Count, "module");
            output.WriteLine(failed.Count == 0
                ? $"haruspex: {modules}, none failed."
                : $"haruspex: {modules}; {failed.Count} failed: {string.Join(", ", failed)}.");
        }
    }

    /// <summary>Writes what a run with no module found, a line each.</summary>
    /// <param name="found">What it found.</param>
    /// <param name="error">Standard error.</param>
    public void Write(IEnumerable<Diagnostic> found, TextWriter error)
    {
        foreach (var diagnostic in found.Where(Shows))
            error.WriteLine(Line(diagnostic));
    }

    private void Write(ModuleReport module, TextWriter output, TextWriter error)
    {
        if (module.Succeeded && detail != OutputDetail.Quiet && module.Document is { } document)
            output.WriteLine(Summary(module, document));

        var unknownNotes = module.Unknowns.Select(u => u.Note).OfType<Diagnostic>().ToHashSet();
        foreach (var diagnostic in (detail == OutputDetail.Verbose ? module.Diagnostics : module.Said).Where(d => !unknownNotes.Contains(d) && Shows(d)))
            error.WriteLine(Line(diagnostic));

        // Only a run that made no module leaves warnings out without saying the same in another way (OneStatement.Failed).
        if (detail == OutputDetail.Normal && module.Document is null && !module.Succeeded && module.Diagnostics.Count - module.Said.Count is > 0 and var leftOut)
            error.WriteLine($"haruspex: {Counted(leftOut, "warning")} that results can only be declared left out, since this run failed (--verbose gives {(leftOut == 1 ? "it" : "them")}).");

        // An acknowledged warning is said only when asked for, with why it is lived with.
        if (detail == OutputDetail.Verbose)
        {
            foreach (var acknowledged in module.Acknowledged)
                error.WriteLine($"{Line(acknowledged.Warning)} (acknowledged: {Visible.Of(acknowledged.By.Why)})");
        }

        // The unknowns' notes are the subject of a check that fails on unknowns, so it says them without being asked.
        if (detail == OutputDetail.Verbose || module.Diagnostics.Any(d => d.Code == CliCodes.UnknownsFail))
            Notes(module, error);

        // A run that fails after writing (a change no one function bridges) has removed files all the same, which only this says.
        if (!module.Succeeded && detail != OutputDetail.Quiet && Removed(module) is { } removed)
            error.WriteLine(removed);

        if (!module.Succeeded && detail != OutputDetail.Quiet && Closing(module) is { } closing)
            error.WriteLine(closing);
    }

    /// <summary>What a fit doesn't say of what the application sends, where something it claims rests on it; empty otherwise.</summary>
    private static string NotCompared(ModuleReport module) => JsonNotCompared(module)
        + (module.CollationNotCompared ? " It says nothing of a changed collation, which neither gives: set \"collation\" to have it compared." : "");

    /// <summary>What it doesn't say of a parameter's JSON, wherever one is claimed and a procedure that reads some may have changed; empty otherwise.</summary>
    private static string JsonNotCompared(ModuleReport module)
    {
        const int Named = 3;
        var procedures = module.JsonNotCompared;
        if (procedures.Count == 0)
            return "";
        List<string> names = [.. procedures.Take(Named).Select(Visible.Of)];
        if (procedures.Count > Named)
            names.Add($"{procedures.Count - Named} more");
        var what = module.Command == CommandName.Check
            ? $"what a procedure does with a value of a parameter's JSON once it is read, and {EnglishList.Of(names)} may have changed that"
            : $"the type each key of a parameter's JSON is read into, and {EnglishList.Of(names)} may have changed one";
        return $" That doesn't cover {what}: see https://haruspex.tools/diagnostics/HAR6049.";
    }

    /// <summary>The line naming the files <c>generate</c> removed; null when it removed none.</summary>
    private string? Removed(ModuleReport module) =>
        module.Removed.Count == 0 ? null : $"Removed {EnglishList.Of([.. module.Removed.Select(Shown)])}, which this run no longer writes.";

    /// <summary>Whether a diagnostic other than an unknown's note is said: errors always, warnings unless quiet, notes when verbose.</summary>
    private bool Shows(Diagnostic diagnostic) => diagnostic.Severity switch
    {
        DiagnosticSeverity.Error => true,
        DiagnosticSeverity.Warning => detail != OutputDetail.Quiet,
        DiagnosticSeverity.Note => detail == OutputDetail.Verbose,
    };

    /// <summary>
    /// Each unknown's note, grouped under the object it is in, the objects in order of their ids: a developer reads them to fix
    /// one procedure at a time. The lines themselves stay as compilers write them, so editors and terminals still go to each.
    /// </summary>
    private void Notes(ModuleReport module, TextWriter error)
    {
        var notes = module.Unknowns.Where(u => u.Note is not null).Select(u => (u.Unknown.Object, Note: u.Note ?? throw new InvalidOperationException()));
        foreach (var group in notes.GroupBy(n => n.Object).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            error.WriteLine(errorStyle.Strong($"{Visible.Of(group.Key)} ({Counted(group.Count(), "unknown")})"));
            foreach (var (_, note) in group)
                error.WriteLine(Line(note));
        }
    }

    /// <summary>
    /// What a module that succeeded says: what it typed and, for <c>generate</c>, where it wrote, then what changed since the last
    /// run; when it can't say that, why, and its unknowns, counted by reason, each reason's code linking its page.
    /// </summary>
    private string Summary(ModuleReport module, IrDocument document)
    {
        var counted = $"{Typed(document)}, {Unknowns(document.Unknowns.Count)}";
        var listed = document.Unknowns.Count > 0 && detail != OutputDetail.Verbose ? " (--verbose lists them)" : "";

        // A check that passes is one line: it runs in CI and before a commit, where its reader wants the verdict. So is a
        // generate that changed nothing, which is most runs of a command run many times a day.
        var acknowledged = module.Acknowledged.Count == 0
            ? ""
            : $" {Counted(module.Acknowledged.Count, "warning")} acknowledged{(detail == OutputDetail.Verbose ? "" : " (--verbose lists them)")}.";
        if (module.Command == CommandName.Check)
        {
            var verdict = (module.Out, module.Baseline) switch
            {
                ({ } folder, null) => $"{Shown(folder)} is up to date.",
                ({ } folder, { } baseline) => $"{Shown(folder)} is up to date, and fits the baseline {Shown(baseline)}.",
                (null, { } baseline) => $"It fits the baseline {Shown(baseline)}.",
                (null, null) => "",
            };
            return $"haruspex: {OneLine(module, counted)}. {verdict}{NotCompared(module)}";
        }
        var unchanged = module.Since is SinceLastRun.Compared { Nothing: true } && module.Removed.Count == 0;
        var refused = CheckFails(module, document, unchanged);
        if (unchanged)
            return string.Join('\n', [$"haruspex: nothing changed since the last run: {OneLine(module, counted)}.", .. refused]);

        var combined = module.Baseline is { } against ? $" Its types work against the baseline {Shown(against)} too.{NotCompared(module)}" : "";
        var lines = new List<string> { $"haruspex: {counted}. Wrote {WrittenFiles(module)}.{combined}" };
        if (Removed(module) is { } removed)
            lines.Add(removed);
        switch (module.Since)
        {
            case SinceLastRun.Compared compared:
                lines.AddRange(Changes(compared, listed));
                break;
            case SinceLastRun.NotCompared { Why: var why }:
                lines.Add($"Nothing to compare with: {why}.");
                lines.AddRange(ByReason(module));
                break;
            default:
                lines.Add($"First output in {Shown(module.Out ?? "")}, so nothing to compare with.");
                lines.AddRange(ByReason(module));
                break;
        }

        if (acknowledged.Length > 0)
            lines.Add(acknowledged.TrimStart());
        lines.AddRange(refused);
        return string.Join('\n', lines);
    }

    /// <summary>
    /// What <c>generate</c> says of a module that <c>check</c> will fail on however often it is written and committed: the objects whose
    /// results are unknown, and any unknown at all where the config file fails the check on them. A run that changed nothing doesn't
    /// say again why each is unknown (<see cref="OneStatement"/>), so there the line says how to see it.
    /// </summary>
    private IEnumerable<string> CheckFails(ModuleReport module, IrDocument document, bool unchanged)
    {
        const int Named = 5;
        if (Unlisted(document) is { Count: > 0 } unlisted)
        {
            var verbose = detail == OutputDetail.Verbose;
            var names = unlisted.Count > Named && !verbose ? "" : $": {EnglishList.Of([.. unlisted.Select(o => Visible.Of(o.Id))])}";
            var more = (verbose, names.Length == 0, unchanged) switch
            {
                (true, _, _) or (_, false, false) => "",
                (_, true, false) => " (--verbose names them)",
                (_, true, true) => " (--verbose names them and says why)",
                (_, false, true) => " (--verbose says why)",
            };
            yield return $"haruspex check fails on {ObjectCount.Of(unlisted)}, whose results are {(unchanged ? "still " : "")}unknown{names}{more}.";
        }

        if (module.FailsOnUnknowns && document.Unknowns.Count > 0)
            yield return $"haruspex check fails on {(document.Unknowns.Count == 1 ? "the unknown" : $"each of the {document.Unknowns.Count} unknowns")}, as \"check\": {{ \"unknowns\": \"fail\" }} asks.";
    }

    /// <summary>The objects of a module whose results are unknown, each of which fails <c>check</c> (HAR6016), in the order of their ids.</summary>
    private static List<IrObject> Unlisted(IrDocument document) =>
        [.. document.Objects.Where(o => o.Results is null).OrderBy(o => o.Id, StringComparer.Ordinal)];

    /// <summary>
    /// What a one-line summary counts: what the module types and its unknowns, then the warnings acknowledged, and one pointer
    /// to <c>--verbose</c>, which lists both.
    /// </summary>
    private string OneLine(ModuleReport module, string counted)
    {
        var acknowledged = module.Acknowledged.Count == 0 ? "" : $"; {Counted(module.Acknowledged.Count, "warning")} acknowledged";
        var anyToList = module.Document?.Unknowns.Count > 0 || module.Acknowledged.Count > 0;
        return $"{counted}{acknowledged}{(anyToList && detail != OutputDetail.Verbose ? " (--verbose lists them)" : "")}";
    }

    /// <summary>
    /// What changed since the last run: each change of claim, marked as added, removed or changed, then the unknowns that are new
    /// or gone, and a count of those that are neither.
    /// </summary>
    private IEnumerable<string> Changes(SinceLastRun.Compared compared, string listed)
    {
        if (compared.Claims.Count > 0)
        {
            yield return outputStyle.Strong($"{Counted(compared.Claims.Count, "change")} since the last run:");
            foreach (var change in compared.Claims)
                yield return $"  {Marked(change.Kind)} {Visible.Of(change.ToString())}";
        }
        else if (compared.Rewritten.Count > 0)
        {
            // A file that wasn't there has no earlier text to differ from, so neither cause of a change of text is its.
            var changed = compared.Rewritten.Except(compared.Absent).ToList();
            var written = compared.Absent.Count == 0 ? "" : $"{EnglishList.Of([.. compared.Absent])} {(compared.Absent.Count == 1 ? "wasn't there and has" : "weren't there and have")} been written.";
            yield return changed.Count == 0
                ? $"No claim changed since the last run; {written}"
                : $"No claim changed since the last run, but the text of {EnglishList.Of([.. changed])} did: a comment written from a reason, or the output of another version.{(written.Length == 0 ? "" : " " + written)}";
        }
        else if (compared.Recorded.Count == 0)
        {
            yield return compared.IrRewritten
                ? "No claim changed since the last run, but the IR's record of where they came from did: a location, the build of haruspex that wrote it, or the output of another version."
                : "No claim changed since the last run.";
        }

        // An edited script changes the IR alone, by its hash, which explain matches the file against before it shows a line of it.
        if (compared.Claims.Count == 0 && compared.Recorded.Count > 0)
        {
            yield return $"{(compared.Rewritten.Count > 0 ? "And the" : "No claim changed since the last run; the")} IR records the new text of {Counted(compared.Recorded.Count, "file")}: {EnglishList.Of([.. compared.Recorded.Select(Visible.Of)])}.";
        }

        // An unknown's mark is coloured by what it means, not by + and -: a new unknown is the regression (yellow, a warning's
        // colour). One gone has no colour: its field may be known now, or no longer be there.
        if (compared.New.Count > 0 || compared.Gone.Count > 0)
        {
            yield return outputStyle.Strong($"Unknowns: {compared.New.Count} new, {compared.Gone.Count} gone, {compared.Unchanged} as before{listed}.");
            foreach (var added in compared.New)
            {
                var place = added.Note is { } note ? $" ({DiagnosticFormatter.Parts(DisplayPath.Of(workingDirectory, note)).Place})" : "";
                yield return $"  {outputStyle.Changed("+")} {Visible.Of($"{added.Unknown.Object} {added.Unknown.Path}")}: {(added.OnlyInBaseline ? InBaselineOnly : Reason(added.Unknown.Reason))}{Visible.Of(place)}";
            }

            foreach (var gone in compared.Gone)
                yield return $"  - {Visible.Of($"{gone.Object} {gone.Path}")}: {Reason(gone.Reason)}";
            if (compared.New.Select(u => u.Unknown).Concat(compared.Gone).Any(u => InferenceCodes.Of(u.Reason) is not null) && Pages() is { } pages)
                yield return pages;
        }
        else if (compared.Unchanged > 0)
        {
            yield return $"{Counted(compared.Unchanged, "unknown")}, as before{listed}.";
        }
    }

    /// <summary>
    /// Where each code's page is, said once under a list of codes when the codes aren't links themselves: in a log, a pipe, or a
    /// terminal not known to show links. Null when they are links.
    /// </summary>
    private string? Pages() => outputStyle.Links ? null : outputStyle.Faint($"What each code means: {DiagnosticPages.Index}");

    /// <summary>A change's mark: <c>+</c> for what a reader receives that it didn't, <c>-</c> for what it no longer does, <c>~</c> for the rest.</summary>
    private string Marked(IrChangeKind kind) => kind switch
    {
        IrChangeKind.ObjectAdded or IrChangeKind.ParameterAdded or IrChangeKind.ResultAdded or IrChangeKind.FieldAdded
            or IrChangeKind.ValuesAdded or IrChangeKind.ValueSetAdded => outputStyle.Added("+"),
        IrChangeKind.ObjectRemoved or IrChangeKind.ParameterRemoved or IrChangeKind.ResultRemoved or IrChangeKind.FieldRemoved
            or IrChangeKind.ValuesRemoved or IrChangeKind.ValueSetRemoved => outputStyle.Removed("-"),
        _ => outputStyle.Changed("~"),
    };

    /// <summary>An unknown's reason as the report names it: its code, linked, and what the code means.</summary>
    private string Reason(IrUnknownReason reason) => InferenceCodes.Of(reason) is { } code
        ? $"{outputStyle.Link(outputStyle.Note(code.ToString()), DiagnosticPages.Of(code))} {code.Title}"
        : "results only a declaration can give";

    /// <summary>
    /// What the report calls an unknown with no note that only the baseline has, in a run with one: the combination's warning
    /// (HAR6048) names it, and a declaration doesn't give it against an IR baseline, which isn't read with the config file.
    /// </summary>
    private const string InBaselineOnly = "unknown in the baseline only";

    /// <summary>
    /// The unknowns by reason, most first: the count, the code (a link to its page where the terminal shows links) and what the
    /// code means. One only a declaration can resolve has no note of its own; the warnings say what to declare. With a baseline,
    /// one with no note that only the baseline has is counted apart, as the combination's warning says it.
    /// </summary>
    private IEnumerable<string> ByReason(ModuleReport module)
    {
        if (module.Unknowns.Count == 0)
            yield break;
        var reasons = module.Unknowns
            .GroupBy(u => (u.Note?.Code, u.OnlyInBaseline))
            .Select(g => (g.Key.Code, g.Key.OnlyInBaseline, Count: g.Count()))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Code?.Number ?? int.MaxValue)
            .ThenBy(r => r.OnlyInBaseline)
            .ToList();
        var width = reasons.Max(r => r.Count).ToString(CultureInfo.InvariantCulture).Length;
        yield return outputStyle.Strong(detail == OutputDetail.Verbose ? "Unknowns by reason:" : "Unknowns by reason (--verbose lists each):");
        foreach (var (code, onlyInBaseline, count) in reasons)
        {
            var number = count.ToString(CultureInfo.InvariantCulture).PadLeft(width);
            yield return code is null
                ? $"  {number}  {(onlyInBaseline ? InBaselineOnly : "results only a declaration can give")}, as the warnings say"
                : $"  {number}  {outputStyle.Link(outputStyle.Note(code.ToString()), DiagnosticPages.Of(code))}  {code.Title}";
        }

        if (reasons.Any(r => r.Code is not null) && Pages() is { } pages)
            yield return pages;
    }

    /// <summary>The line that closes a module that failed, saying what follows from it; null when the errors say it all.</summary>
    private string? Closing(ModuleReport module)
    {
        if (module.Command == CommandName.Check)
        {
            var changes = module.Diagnostics.Count(d => d.Code == CliCodes.ClaimChanged);
            var refused = module.Diagnostics.Count(d => d.Code == CliCodes.BaselineRefused && !d.Message.Contains(BaselineCheck.NotShown, StringComparison.Ordinal));
            string?[] lines =
            [
                changes == 0 ? null : $"haruspex: {Counted(changes, "change")} from the module in {Shown(module.Out ?? "")}. If {(changes == 1 ? "it is" : "they are")} meant, run haruspex generate and commit what it writes; if not, change back the SQL, or a file a declaration reads.",
                refused == 0 ? null : $"haruspex: {Counted(refused, "change")} the application already running, built against {Shown(module.Baseline ?? "")}, would fail on. Ship each in two steps: first a change it can take, then the rest once it is redeployed.",
                Unknown(module),
            ];
            return lines.Any(l => l is not null) ? string.Join('\n', lines.OfType<string>()) : null;
        }

        // A change that can't be bridged leaves its procedure out of a module that is written all the same.
        var stuck = module.Diagnostics.Count(d => d.Code == CliCodes.Unbridgeable);
        if (stuck > 0)
            return $"haruspex: {Counted(stuck, "change")} no one function bridges, each procedure left out of the module written. Ship each in two releases.";

        var sql = module.Diagnostics.Count(d => d.IsError && d.At is SourceLocation);
        return sql == 0 ? null : $"haruspex: {Counted(sql, "error")}; nothing was written.";
    }

    /// <summary>
    /// What closes a check that fails on what is unknown, last, since writing and committing the module, which a change may ask for,
    /// leaves it as it was; null when nothing unknown fails the check.
    /// </summary>
    private static string? Unknown(ModuleReport module)
    {
        const string Stays = "and committing the module doesn't change that";
        if (module.Document is not { } document)
            return null;
        var unlisted = module.Diagnostics.Any(d => d.Code == CliCodes.ResultsUnknown) ? Unlisted(document) : [];
        string?[] lines =
        [
            unlisted.Count == 0 ? null : $"haruspex: the results of {ObjectCount.Of(unlisted)} are unknown, {Stays}: do what {(unlisted.Count == 1 ? "the" : "each")} error says, or leave {(unlisted.Count == 1 ? "it" : "them")} out of the selection.",
            module.Diagnostics.Any(d => d.Code == CliCodes.UnknownsFail)
                ? $"haruspex: {Counted(document.Unknowns.Count, "unknown")} in the module, {Stays}: do what haruspex explain says of {(document.Unknowns.Count == 1 ? "it" : "each")}, or set \"check\": {{ \"unknowns\": \"report\" }}."
                : null,
        ];
        return lines.Any(l => l is not null) ? string.Join('\n', lines.OfType<string>()) : null;
    }

    /// <summary>A diagnostic as compilers write one, its file shown from the working directory, and its head coloured by severity.</summary>
    private string Line(Diagnostic diagnostic)
    {
        var (place, _, text) = DiagnosticFormatter.Parts(DisplayPath.Of(workingDirectory, diagnostic));
        var word = DiagnosticFormatter.Word(diagnostic.Severity);
        var code = errorStyle.Link(diagnostic.Code.ToString(), DiagnosticPages.Of(diagnostic.Code));
        var styled = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => errorStyle.Error(word),
            DiagnosticSeverity.Warning => errorStyle.Warning(word),
            DiagnosticSeverity.Note => errorStyle.Note(word),
        };
        return $"{Visible.Of(place)}: {styled} {code}: {Visible.Of(text)}";
    }

    /// <summary>
    /// A path as the report shows it: from the working directory when it is below it, which is shorter and what a developer
    /// typed; whole otherwise. With <c>/</c> on every platform (<see cref="DiagnosticFormatter.PathAsShown"/>).
    /// </summary>
    public string Shown(string path) => Visible.Of(DisplayPath.From(workingDirectory, path));

    /// <summary>What a module types: its procedures, and its query files when there are any.</summary>
    internal static string Typed(IrDocument document)
    {
        var procedures = document.Objects.Count(o => o.Kind == IrObjectKind.Procedure);
        var queries = document.Objects.Count - procedures;
        var typed = Counted(procedures, "procedure");
        return queries == 0 ? typed : $"{typed}, {Counted(queries, "query file")}";
    }

    private static string Unknowns(int count) => count == 0 ? "no unknowns" : Counted(count, "unknown");

    /// <summary><paramref name="count"/> and the noun, plural unless it is one: <c>1 procedure</c>, <c>6 procedures</c>.</summary>
    internal static string Counted(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : "s")}");

    /// <summary>
    /// What a run wrote: each file, as one module's few files are said; or, for output split into modules, how many files, where,
    /// and the modules, since a file per emitter per module would make a line nobody reads.
    /// </summary>
    private string WrittenFiles(ModuleReport module)
    {
        if (module.Modules.Count == 0 || module.Out is not { } folder)
            return EnglishList.Of([.. module.Written.Select(Shown)]);
        var shared = module.Written.Any(w => Path.GetFileName(w).StartsWith(IrModules.Shared + ".", StringComparison.Ordinal));
        return $"{Counted(module.Written.Count, "file")} to {Shown(folder)}: the IR and the modules {EnglishList.Of([.. module.Modules])}{(shared ? ", with what they share" : "")}";
    }
}

using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds each view, function, procedure, trigger, table, type and sequence of the project that SQL Server surely refuses to create, for the warning
/// <see cref="InferenceCodes.RefusedObject"/>, whether or not anything reads it: the project can't be deployed as written, and what
/// reads such an object is unknown (docs/decisions/0225-an-object-sql-server-refuses-to-create-is-warned-of.md).
/// </summary>
/// <remarks>
/// An object defined more than once is left out: HAR1002 reports it, and which definition stands isn't known. A view or function
/// over a refused one is refused too (208), but only because the other doesn't exist, so it is not warned of: fixing the one
/// that is creates both.
/// A table over a type or a referenced table the project doesn't have isn't either, for the same reason. A table, type or sequence is left out too
/// where a later statement changes it, where its script may not run its statement or not leave it there (<see cref="SchemaObject.MayNotStand"/>), and
/// where a package holds it, which was made from what a server takes.
/// </remarks>
internal static class RefusedObjects
{
    /// <summary>What the warning adds of a procedure whose results are declared: its function is generated all the same.</summary>
    private const string CallsFail = " Its results are declared, so where it is selected a function that calls it is generated all the same, and each call fails.";

    /// <summary>A warning at each object of <paramref name="model"/> SQL Server surely refuses to create, in the order of their files and positions.</summary>
    /// <param name="model">The project.</param>
    /// <param name="summaries">The run's summaries, whose bindings a view's or inline function's columns are listed from, so none is bound twice.</param>
    public static IEnumerable<Diagnostic> In(DatabaseModel model, Summaries summaries) =>
        Refusals(model, summaries)
            .SelectMany(r => r.Why is { } why ? [(r.Span, Detail: why.Detail(r.Name, r.Kind) + (r.Declared ? CallsFail : ""))] : Array.Empty<(SourceSpan Span, string Detail)>())
            .OrderBy(r => r.Span.Start.File, StringComparer.Ordinal).ThenBy(r => r.Span.Start.Line).ThenBy(r => r.Span.Start.Column)
            .Select(r => InferenceCodes.RefusedObject.At(r.Span.Start, r.Detail));

    /// <summary>
    /// The names of the views and functions of <paramref name="model"/> SQL Server surely refuses to create, which a statement that
    /// reads one then can't find: HAR2110 says the server may not have created them.
    /// </summary>
    /// <param name="model">The project.</param>
    /// <param name="summaries">The run's summaries.</param>
    public static IEnumerable<string> Readable(DatabaseModel model, Summaries summaries) =>
        Refusals(model, summaries).Where(r => r.Why is not null && r.Kind is "view" or "function").Select(r => r.Name);

    private static IEnumerable<(SourceSpan Span, string Name, string Kind, ModuleRefusal? Why, bool Declared)> Refusals(DatabaseModel model, Summaries summaries)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(summaries);
        ModuleRefusal? Sure(SchemaObject module) => ModuleRefusals.Of(summaries, module) is { Sure: true } found ? found.Why : null;
        return model.Views.Select(v => (v.Span, Name: v.Name.ToString(), Kind: "view", Why: Sure(v), Declared: false))
            .Concat(model.Functions.Select(f => (f.Span, Name: f.Name.ToString(), Kind: "function", Why: Sure(f), Declared: false)))
            .Concat(model.Procedures.Select(p => (p.Span, Name: p.Name.ToString(), Kind: "procedure", Why: Sure(p), Declared: summaries.Declared(p.Name) is not null)))
            .Concat(model.Triggers.Select(t => (t.Span, Name: t.Name.ToString(), Kind: "trigger", Why: Sure(t), Declared: false)))
            .Concat(model.Tables.Where(t => IsAsWritten(t) && model.FindTableRedefinition(t.Name) is null).Select(t => (t.Span, Name: t.Name.ToString(), Kind: "table", Why: Sure(t), Declared: false)))
            .Concat(model.UserTypes.Where(IsAsWritten).Select(t => (t.Span, Name: t.Name.ToString(), Kind: "type", Why: Sure(t), Declared: false)))
            .Concat(model.Sequences.Where(IsAsWritten).Select(s => (s.Span, Name: s.Name.ToString(), Kind: "sequence", Why: Sure(s), Declared: false)));

        static bool IsAsWritten(SchemaObject defined) => !defined.IsPackaged && defined.MayNotStand is null;
    }
}

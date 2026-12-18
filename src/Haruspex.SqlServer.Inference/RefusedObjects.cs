using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds each view, function, procedure and trigger of the project that SQL Server surely refuses to create, for the warning
/// <see cref="InferenceCodes.RefusedObject"/>, whether or not anything reads it: the project can't be deployed as written, and what
/// reads such an object is unknown (docs/decisions/0225-an-object-sql-server-refuses-to-create-is-warned-of.md).
/// </summary>
/// <remarks>
/// An object defined more than once is left out: HAR1002 reports it, and which definition stands isn't known. A view or function
/// over a refused one is refused too (208), but only because the other doesn't exist, so it is not warned of: fixing the one
/// that is creates both.
/// </remarks>
internal static class RefusedObjects
{
    /// <summary>A warning at each object of <paramref name="model"/> SQL Server surely refuses to create, in the order of their files and positions.</summary>
    /// <param name="model">The project.</param>
    /// <param name="summaries">The run's summaries, whose bindings a view's or inline function's columns are listed from, so none is bound twice.</param>
    public static IEnumerable<Diagnostic> In(DatabaseModel model, Summaries summaries)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(summaries);
        Binder BinderOf(SchemaObject module) => summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
        var refused = model.Views.Select(v => (v.Span, Name: v.Name.ToString(), Kind: "view", Why: BinderOf(v).Refusal(v)))
            .Concat(model.Functions.Select(f => (f.Span, Name: f.Name.ToString(), Kind: "function", Why: BinderOf(f).Refusal(f))))
            .Concat(model.Procedures.Select(p => (p.Span, Name: p.Name.ToString(), Kind: "procedure", Why: BinderOf(p).Refusal(p))))
            .Concat(model.Triggers.Select(t => (t.Span, Name: t.Name.ToString(), Kind: "trigger", Why: BinderOf(t).Refusal(t))));
        return refused
            .SelectMany(r => r.Why is { } why ? [(r.Span, Detail: why.Detail(r.Name, r.Kind))] : Array.Empty<(SourceSpan Span, string Detail)>())
            .OrderBy(r => r.Span.Start.File, StringComparer.Ordinal).ThenBy(r => r.Span.Start.Line).ThenBy(r => r.Span.Start.Column)
            .Select(r => InferenceCodes.RefusedObject.At(r.Span.Start, r.Detail));
    }
}

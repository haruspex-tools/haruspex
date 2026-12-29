using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Which calls of a table-valued function may share a reading of its body with a call whose arguments differ only in the places they name in the calling body (<see cref="PlaceNames"/>). That is sound where nothing the
/// function reads can name a place in the calling body, so two kinds of call are left out.
/// </summary>
/// <remarks>
/// One is of a function that reaches a cycle of objects, whose reading depends on which of them is being read. The other is from a body that makes or changes an object, or runs text that can't be read: what reads the object
/// names the place of the change, which is in the calling body.
/// </remarks>
/// <param name="model">The model the document is inferred from.</param>
internal sealed class SharedReadings(DatabaseModel model)
{
    private readonly Dictionary<SourceSpan, bool> changes = [];
    private IReadOnlySet<SchemaObject> Cyclic => field ??= ObjectChains.ReachingACycle(model);

    /// <summary>The places the model names of what changes or makes an object, by file; an object's own, with the object.</summary>
    private ILookup<string, (SourceLocation At, ObjectName? Of)> Named => field ??= Every().ToLookup(p => p.At.File, StringComparer.Ordinal);

    /// <summary>Whether a call of <paramref name="function"/> from <paramref name="reader"/> may share.</summary>
    public bool May(Function function, SourceSpan reader)
    {
        if (Cyclic.Contains(function))
            return false;
        if (!changes.TryGetValue(reader, out var changed))
        {
            var own = Objects().FirstOrDefault(o => o.Span == reader)?.Name;
            changes[reader] = changed = Named[reader.File].Any(p => reader.Holds(p.At) && (p.Of is null || p.Of != own));
        }

        return !changed;
    }

    private IEnumerable<SchemaObject> Objects() =>
        [.. model.Tables, .. model.Views, .. model.Functions, .. model.Procedures, .. model.Triggers, .. model.Synonyms, .. model.UserTypes, .. model.Sequences];

    private IEnumerable<(SourceLocation At, ObjectName? Of)> Every()
    {
        var redefined = model.TableRedefinitions.Concat(model.Views.Select(v => v.Redefinition)).Concat(model.Functions.Select(f => f.Redefinition)).Concat(model.Procedures.Select(p => p.Redefinition));
        return
        [
            .. redefined.OfType<Redefinition>().Select(r => (r.At, (ObjectName?)null)),
            .. model.NameChanges.Select(c => (c.At, (ObjectName?)null)),
            .. model.UnreadScripts.Select(s => (s.At, (ObjectName?)null)),
            .. model.NamesMade.Select(n => (n.At, (ObjectName?)n.Name)),
            .. Objects().Select(o => (o.Span.Start, (ObjectName?)o.Name)),
        ];
    }
}

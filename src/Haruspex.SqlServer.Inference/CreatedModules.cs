using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether SQL Server surely creates a view, function or table of the project, and before the module that names it. Over one it doesn't,
/// the error a module would be refused for may never be given: a view or inline function is refused for the missing name instead,
/// and any other module is created, to fail when it runs (observed: <c>BindingObservationTests.RefusedReads</c>).
/// </summary>
/// <remarks>
/// <para>
/// One is surely created where nothing refuses it (<see cref="ModuleRefusals"/>, sure or not) and everything it names is surely there
/// too (<see cref="Binder.NamesOnlyTheProject(SchemaObject, Func{SchemaObject, bool})"/>). A scalar or multi-statement function over a
/// missing name is created unless it is <c>WITH SCHEMABINDING</c>, which the model doesn't record, so it is held to the same.
/// </para>
/// <para>
/// A table is surely created where each function and sequence its computed columns, <c>CHECK</c>s and <c>DEFAULT</c>s name is, before it,
/// and no operator in them is refused (observed: <c>BindingObservationTests.RefusedReads</c>). The server refuses a table for much else that isn't looked for here.
/// </para>
/// <para>
/// Two modules that name each other are created one before the other, and which is first isn't known; a function that calls itself
/// is created before it exists. So a module that reaches the one asked for is not surely there before it. That also ends the
/// search, whose answer is the same whichever module is asked for first.
/// </para>
/// </remarks>
/// <param name="summaries">The run's summaries.</param>
internal sealed class CreatedModules(Summaries summaries)
{
    private readonly Dictionary<SchemaObject, bool> created = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SchemaObject, IReadOnlyList<SchemaObject>> named = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether the server surely creates <paramref name="module"/>, a view, function or table.</summary>
    public bool Surely(SchemaObject module)
    {
        if (!created.TryGetValue(module, out var known))
        {
            created[module] = known = ModuleRefusals.Of(summaries, module) is null
                && Binder(module).NamesOnlyTheProject(module, named => Before(named, module));
        }

        return known;
    }

    /// <summary>Whether the server surely creates <paramref name="module"/>, a view, function or table, before <paramref name="reader"/>, which names it.</summary>
    public bool Before(SchemaObject module, SchemaObject reader) => !Reaches(module, reader) && Surely(module);

    /// <summary>Whether <paramref name="module"/>, a view or function, names itself, or another that names it back.</summary>
    public bool InCycle(SchemaObject module) => Named(module).Any(n => Reaches(n, module));

    /// <summary>Whether <paramref name="module"/> is <paramref name="reader"/>, or names it, itself or through others.</summary>
    private bool Reaches(SchemaObject module, SchemaObject reader)
    {
        // Nothing a view, function or table names is a procedure or trigger.
        if (reader is not (View or Function or Table))
            return false;
        var seen = new HashSet<SchemaObject>(ReferenceEqualityComparer.Instance) { module };
        var waiting = new Stack<SchemaObject>(seen);
        while (waiting.TryPop(out var next))
        {
            if (ReferenceEquals(next, reader))
                return true;
            foreach (var name in Named(next).Where(seen.Add))
                waiting.Push(name);
        }

        return false;
    }

    private IReadOnlyList<SchemaObject> Named(SchemaObject module)
    {
        if (!named.TryGetValue(module, out var names))
            named[module] = names = Binder(module).ModulesNamed(module);
        return names;
    }

    private Binder Binder(SchemaObject module) => summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
}

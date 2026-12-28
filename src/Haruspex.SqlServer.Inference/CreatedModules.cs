using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether SQL Server surely creates a view, function, table, type or sequence of the project, and before the module that names it. Over one it doesn't,
/// the error a module would be refused for may never be given: a view or inline function is refused for the missing name instead,
/// and any other module is created, to fail when it runs (observed: <c>RefusedObjectObservationTests.Reads</c>).
/// </summary>
/// <remarks>
/// <para>
/// One is surely created where nothing refuses it (<see cref="ModuleRefusals"/>, sure or not) and everything it names is surely there
/// too (<see cref="Binder.NamesOnlyTheProject(SchemaObject, Func{SchemaObject, bool})"/>). A view or inline function must also have a query of
/// forms the server is seen to accept (<see cref="AcceptedQueries"/>), a schema that is there and a name nothing else has. A scalar or multi-statement function
/// is never sure: what a function's statements may not do isn't looked at.
/// </para>
/// <para>
/// A table is surely created where its schema is there, its columns, keys, foreign keys, names and clauses are all forms the server is
/// seen to accept (<see cref="SurelyCreatedTable"/>), each table a foreign key references and each function and sequence its computed
/// columns, <c>CHECK</c>s and <c>DEFAULT</c>s name is created before it, and what those say is of forms it accepts too
/// (<see cref="AcceptedDefinitions"/>; observed: <c>RefusedTableObservationTests</c>, <c>RefusedObjectObservationTests.Reads</c>). Two tables whose foreign keys reference each other are both refused.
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

    /// <summary>
    /// The most views and inline functions that may stand in each other. The server creates more, but a procedure over them is refused for their number (217),
    /// whatever else is wrong with it (observed: <c>A_procedure_over_views_too_deep_in_each_other_is_refused_for_that</c>).
    /// </summary>
    private const int MostNested = 32;

    /// <summary>How many views and inline functions stand in each other in each that is surely created, itself among them.</summary>
    private readonly Dictionary<SchemaObject, int> depths = new(ReferenceEqualityComparer.Instance);

    /// <summary>What each batch that creates several tables, types and sequences creates.</summary>
    private readonly ILookup<SourceLocation?, SchemaObject> batches =
        summaries.Model.Tables.Concat<SchemaObject>(summaries.Model.UserTypes).Concat(summaries.Model.Sequences).Where(o => o.SharedBatch is not null).ToLookup(o => o.SharedBatch);

    /// <summary>The objects being asked of now. One that needs itself, through what its batch creates too, can't be created.</summary>
    private readonly HashSet<SchemaObject> asked = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether the server surely creates <paramref name="module"/>, a view, function, table, type or sequence, and all else its batch creates.</summary>
    private bool Surely(SchemaObject module) =>
        module.SharedBatch is { } batch ? batches[batch].All(IsSure) : IsSure(module);

    private bool IsSure(SchemaObject module)
    {
        if (created.TryGetValue(module, out var answer))
            return answer;
        if (!asked.Add(module))
            return false;
        try
        {
            return IsSureAlone(module);
        }
        finally
        {
            asked.Remove(module);
        }
    }

    private bool IsSureAlone(SchemaObject module)
    {
        if (!created.TryGetValue(module, out var known))
        {
            created[module] = known = module.MayNotStand is null && !NamesInDoubt.Holds(module.Name.Name) && !NamesInDoubt.Holds(module.Name.Schema) && ModuleRefusals.Of(summaries, module) is null
                && Binder(module).NamesOnlyTheProject(module, named => Before(named, module))
                && module switch
                {
                    Table table => Accepts(module, table),
                    TableType type => SurelyCreatedTable.Doubt(summaries.Model, type, named => Before(named, type)) is null && Accepts(module, type),
                    AliasType alias => SurelyCreatedType.Doubt(alias) is null,
                    Sequence sequence => SurelyCreatedType.Doubt(summaries.Model, sequence, named => Before(named, sequence)) is null,

                    // One of the CLR's needs its assembly's class, which isn't looked at.
                    ClrType => false,

                    View view => IsFree(view) && NestsFewEnough(view) && AcceptedQueries.Accepts(summaries, view, Binder(view)),
                    InlineFunction function => IsFree(function) && NestsFewEnough(function) && AcceptedQueries.Accepts(summaries, function, Binder(function)),

                    // What the body of a scalar or multi-statement function may not do isn't looked at.
                    _ => false,
                };
        }

        return known;
    }

    private bool Accepts(SchemaObject module, ITable table) => new AcceptedDefinitions(summaries.OperandTypes, summaries.Model, Binder(module), table).Doubt() is null;

    /// <summary>Whether <paramref name="module"/>, a view or inline function over others that are surely created, isn't too deep.</summary>
    private bool NestsFewEnough(SchemaObject module) =>
        (depths[module] = 1 + Named(module).Select(n => depths.GetValueOrDefault(n)).DefaultIfEmpty().Max()) <= MostNested;

    private bool IsFree(SchemaObject module) => SurelyCreatedTable.IsFree(summaries.Model, module.Name, module);

    /// <summary>Whether the schema of <paramref name="module"/> is there when <paramref name="reader"/> is created.</summary>
    private bool HasItsSchema(SchemaObject module, SchemaObject? reader) =>
        SurelyCreatedTable.IsInASchemaThatIsThere(summaries.Model, module, reader);

    /// <summary>Whether the server surely creates <paramref name="module"/>, a view, function, table, type or sequence, before <paramref name="reader"/>, which names it.</summary>
    public bool Before(SchemaObject module, SchemaObject reader) =>
        !Reaches(module, reader) && !IsLaterInItsScript(module, reader) && !(module.IsGuarded && module.Span.File != reader.Span.File) && HasItsSchema(module, reader)
        && (IsOfOneBatch(module, reader) ? module is not UserType && IsSure(module) : Surely(module));

    /// <summary>
    /// Whether one batch creates both. The server looks a type up as it compiles the batch, so one the batch makes isn't there yet (2715), and a table or
    /// sequence as it runs (observed: <c>RefusedScriptObservationTests</c>).
    /// </summary>
    private static bool IsOfOneBatch(SchemaObject module, SchemaObject reader) => module.SharedBatch is { } batch && batch == reader.SharedBatch;

    /// <summary>Whether a script defines <paramref name="module"/> after <paramref name="reader"/>, so that it isn't there yet. A package's objects all start its one text, in no order.</summary>
    private static bool IsLaterInItsScript(SchemaObject module, SchemaObject reader) =>
        module.Span.File == reader.Span.File && SourceSpan.InSourceOrder.Compare(module.Span, reader.Span) > 0;

    /// <summary>
    /// Whether the server surely creates <paramref name="module"/>, a view, function, table, type or sequence, which a query file names: a file is in no
    /// schema, so a table's own must be there without it.
    /// </summary>
    public bool ForAFile(SchemaObject module) => !module.IsGuarded && HasItsSchema(module, null) && Surely(module);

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

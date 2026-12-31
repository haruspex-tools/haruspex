using System.Runtime.CompilerServices;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What each view of the project holds, read once per document from its definition (<see cref="Typer.ReadView"/>),
/// and what each call of a table-valued function returns, read once per function and set of argument values. A
/// view or function reads others; one that reads itself through them cannot be created, and is unknown here.
/// The idea, and the alternatives, are in docs/internals/07-summaries-and-recursion.md.
/// </summary>
/// <remarks>Each reading starts inside another, so each asks first whether enough stack is left: <see cref="ObjectChains"/> refuses a chain that is too deep before any is read, and this is for one that its count misses.</remarks>
/// <param name="model">The model whose views and functions these are.</param>
/// <param name="shares">Whether calls whose arguments differ only in the calling body's places share a reading (<see cref="SharedReadings"/>), which only a test leaves off.</param>
internal sealed class ViewSummaries(DatabaseModel model, bool shares = true)
{
    private readonly Dictionary<(ObjectName, RowsRead), LocalRelationValues> done = [];
    private readonly HashSet<ObjectName> reading = [];
    private readonly Dictionary<Reading, (LocalRelationValues Rows, ReadingRecords Records)> calls = [];

    /// <summary>What a function's body is warned of whatever it is called with, by how it reads its tables.</summary>
    private readonly Dictionary<(ObjectName, RowsRead), IReadOnlySet<Diagnostic>> ofEveryCall = [];

    /// <summary>
    /// What a call of a table-valued function returns, with its parameters holding <paramref name="arguments"/>: an inline
    /// function's query read with them (<see cref="Typer.ReadInline"/>), a multi-statement one's declared return
    /// table (<see cref="Walker.ReadReturnTable"/>), a CLR one's declared columns (<see cref="Typer.ReadClrTable"/>).
    /// </summary>
    /// <remarks>
    /// Where it may (<see cref="SharedReadings"/>), the body is read with the calling body's places numbered (<see cref="PlaceNames"/>), so that functions that each call the one below twice take one reading each and
    /// not twice as many at every level.
    /// </remarks>
    /// <param name="read">How it reads its tables here.</param>
    /// <param name="reader">The body that calls it.</param>
    /// <param name="summaries">What the function's body may ask of the document's other objects.</param>
    public LocalRelationValues Function(Function function, EquatableMap<LocalName, Value> arguments, RowsRead read, SourceSpan reader, Summaries summaries)
    {
        var fields = new List<FieldFacts>();
        var numbered = shares && summaries.Shared.May(function, reader) ? PlaceNames.Of(arguments, reader, f => fields.Add(FieldFacts.Of(f))) : null;
        if (numbered is null)
        {
            fields.Clear();
            Places.AsTheyAre(f => fields.Add(FieldFacts.Of(f))).Of(arguments);
        }

        var key = new Reading(function.Name, read, numbered?.Arguments ?? arguments, [.. fields]);
        if (!calls.TryGetValue(key, out var found))
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            if (!reading.Add(function.Name))
                return LocalRelationValues.Unknown(new UnknownShape(IrUnknownReason.Refused, $"{function.Name} reads itself through the functions and views it reads, which SQL Server refuses.", function.Span.Start));
            try
            {
                calls[key] = found = summaries.Recorded(() => Body(function, key.Arguments, read, summaries), said => WarningLog.OfOneCaller(said, () => OfEveryCall(function, read, summaries)));
            }
            finally
            {
                reading.Remove(function.Name);
            }
        }

        var back = numbered?.Names.Back ?? Places.AsTheyAre();
        summaries.Give(found.Records, back);
        return numbered is null ? found.Rows : back.Of(found.Rows);
    }

    /// <summary>What a function's body is warned of with nothing known of its arguments but what is declared of every one.</summary>
    private IReadOnlySet<Diagnostic> OfEveryCall(Function function, RowsRead read, Summaries summaries)
    {
        if (!ofEveryCall.TryGetValue((function.Name, read), out var found))
        {
            var any = new Typer(model, function.Span, SchemaSearch.Within(function), summaries).AnyArguments(function);
            var (_, records) = summaries.Recorded(() => Body(function, any, read, summaries));
            ofEveryCall[(function.Name, read)] = found = records.Warnings.Where(w => !w.RestsOnCaller).Select(w => w.Warning).ToHashSet();
        }

        return found;
    }

    private LocalRelationValues Body(Function function, EquatableMap<LocalName, Value> arguments, RowsRead read, Summaries summaries) => function switch
    {
        InlineFunction inline => new Typer(model, function.Span, SchemaSearch.Within(function), summaries, arguments, function.AnsiNullsOff, read).ReadInline(inline),
        TableFunction { Body: ClrBody } external => new Typer(model, function.Span, SchemaSearch.Within(function), summaries, arguments, function.AnsiNullsOff, read).ReadClrTable(external),
        TableFunction declared => new Walker(model, function.Span, SchemaSearch.Within(function), summaries, arguments, ansiNullsOff: function.AnsiNullsOff, read: read).ReadReturnTable(declared),
        _ => throw new ArgumentException("Not a table-valued function.", nameof(function)),
    };

    /// <summary>A placeholder location for an unknown about the view as a whole; each read reports its own location instead.</summary>
    private static readonly SourceLocation Nowhere = new("", 0, 0);

    /// <summary>A view's rows, read once per document and per way of reading it.</summary>
    /// <param name="read">
    /// How it is read: a hint or a <c>FOR SYSTEM_TIME</c> on it applies to every table under it, as the level of the statement that reads it does.
    /// </param>
    /// <param name="summaries">What the view's body may ask of the document's other objects.</param>
    public LocalRelationValues Read(View view, RowsRead read, Summaries summaries)
    {
        if (done.TryGetValue((view.Name, read), out var found))
            return found;
        RuntimeHelpers.EnsureSufficientExecutionStack();

        // A view changed after its definition, or defined twice (Sources).
        if (view.Redefinition is { } change)
            return LocalRelationValues.Unknown(new UnknownShape(IrUnknownReason.Redefined, Redefinitions.Why(change), Nowhere));
        if (!reading.Add(view.Name))
            return LocalRelationValues.Unknown(new UnknownShape(IrUnknownReason.Refused, $"{view.Name} reads itself through the views it reads, which SQL Server refuses.", Nowhere));

        try
        {
            found = summaries.Warnings.Apart(() => new Typer(model, view.Span, SchemaSearch.Within(view), summaries, ansiNullsOff: view.AnsiNullsOff, read: read).ReadView(view));
        }
        finally
        {
            reading.Remove(view.Name);
        }

        done[(view.Name, read)] = found;
        return found;
    }

    /// <summary>
    /// One reading of a table-valued function: the function, how it reads its tables, and each argument's value by its
    /// parameter. Two calls with equal arguments, compared by value, read the same rows.
    /// </summary>
    /// <param name="Fields">What a field's equality leaves out, of every field in the arguments, since the rows may hold it.</param>
    private sealed record Reading(ObjectName Function, RowsRead Read, EquatableMap<LocalName, Value> Arguments, EquatableArray<FieldFacts> Fields);
}

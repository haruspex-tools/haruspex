using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Which names may reach a CLR scalar function's call, which the server may compute again after a filter tested it
/// (<see cref="ComputedAgain"/>): the CLR scalar functions themselves, and the T-SQL scalar functions, inline functions, views,
/// tables (by a computed column) and synonyms that name one, directly or through each other. A T-SQL scalar function calling one
/// is copied as the call is when it is inlined or schema-bound (observed: <c>A_filter_proves_nothing_of_a_t_sql_scalar_function_that_calls_a_marked_clr_function</c>).
/// </summary>
/// <remarks>
/// <para>
/// It is an over-approximation by name, as <see cref="MaskedReaders"/> is: a definition reaches one when it names, anywhere and in
/// any part of a name, a CLR scalar function or another definition that reaches one, found until nothing more is added. A name that
/// matches when the object is another only marks a value that wasn't, which claims less. Whether the server inlines a function
/// depends on rules haruspex doesn't model, so every T-SQL scalar function that reaches one is marked, inlined or not. A body the
/// source doesn't hold (an encrypted function's or view's) may call one.
/// </para>
/// <para>
/// A function the source doesn't hold (<see cref="Unread"/>) may be a CLR one, in this database or in another, so a definition that
/// calls one reaches one too (observed: <c>A_function_that_calls_a_clr_function_of_another_database_is_computed_again</c>). Whether it does is read from its calls, since a
/// name alone can't tell such a function from a column.
/// </para>
/// <para>
/// A multi-statement table function's rows are stored before they are read, and a CLR table function's column was observed to
/// hold (<c>A_filter_holds_of_a_clr_table_functions_column_though_it_is_marked_deterministic</c>), so neither reaches one. A view
/// and an inline function read in a FROM clause need none of this, since their columns carry the mark from their own select lists
/// (<see cref="Value.ComputedAgain"/>); this is for a scalar function's call, whose body is not read as an expression, and for
/// a name read inside a subquery's text.
/// </para>
/// </remarks>
/// <param name="summaries">The run's summaries.</param>
/// <param name="functions">The scalar functions, whose calls are read once.</param>
internal sealed class ClrCallers(Summaries summaries, FunctionSummaries functions)
{
    /// <summary>What a definition reaches.</summary>
    /// <param name="Name">The CLR function's name, or words for what the source doesn't hold.</param>
    /// <param name="IsUnread">Whether the source doesn't hold it, so that it only may be a CLR function.</param>
    internal sealed record Reached(string Name, bool IsUnread);

    private readonly DatabaseModel model = summaries.Model;
    private (Dictionary<ObjectName, Reached> Functions, NameMap<Reached> Names)? found;

    private (Dictionary<ObjectName, Reached> Functions, NameMap<Reached> Names) Found => found ??= Find();

    /// <summary>
    /// What a call of the scalar function <paramref name="function"/> reaches: its own name for a CLR function's, the function
    /// a T-SQL one reaches (or why its body may), or null when it reaches none.
    /// </summary>
    public Reached? Of(ObjectName function) => Found.Functions.GetValueOrDefault(function);

    /// <summary>What a name written in a definition may reach, by its last part alone; null when it reaches none.</summary>
    public Reached? Named(string name) => Found.Names.MayBe(name).FirstOrDefault().Value;

    /// <summary>
    /// The function <paramref name="call"/> names when the source doesn't hold it: missing, in another database, or behind a synonym of such a one. Null for one it holds
    /// and for one the server supplies, in <c>sys</c>. A column's method is written alike, so whoever asks tells one from it (<see cref="Cardinality.MayCallFunction"/>).
    /// </summary>
    public string? Unread(FunctionCall call)
    {
        if (FunctionSummaries.CalleeAnywhere(call) is not { } callee || SystemViews.IsSystemSchema(callee.Schema, SystemViews.NamesIn(model, callee.Database)))
            return null;

        // A name with a database's is never one the model holds, though it may mean this one.
        if (model.FindFunction(callee) is not null)
            return null;
        return model.FindReadable(callee) is Synonym synonym
            && summaries.Bindings.For(synonym.Span, SchemaSearch.Within(synonym)).ResolveWritten(synonym) is [_, ..] targets
            && targets.All(t => model.FindFunction(t) is not null)
            ? null
            : callee.ToString();
    }

    /// <summary>
    /// The first table, view or function that <paramref name="fragment"/> reads rows from and that the source doesn't hold (<see cref="DefinitionReads.UnprovenSource"/>), in words for
    /// the reason, which are true of one missing, altered, of a name that several have, in another database, referenced or not, on a linked server or behind a synonym; null when it holds each.
    /// </summary>
    /// <param name="fragment">A query, a source of one or a body.</param>
    /// <param name="schema">The schema a name without one is looked for in first.</param>
    public Reached? UnreadSource(TSqlFragment fragment, string schema) =>
        DefinitionReads.UnprovenSource(fragment, model, schema) is { } source
            ? new Reached($"{source}, whose definition isn't surely known here and which may call a CLR function", IsUnread: true)
            : null;

    /// <summary>The first function a definition calls, or table, view or function it reads, that the source doesn't hold, in words for the reason; null when there is none.</summary>
    private Reached? UnreadIn(SchemaObject definition)
    {
        var binder = summaries.Bindings.For(definition.Span, SchemaSearch.Within(definition));
        foreach (var (fragment, calls) in Fragments(definition))
        {
            if (fragment is null)
                return new Reached($"the body of {definition.Name}, which the source doesn't hold and which may call a CLR function", IsUnread: true);

            if (UnreadSource(fragment, definition.Name.Schema) is { } source)
                return source;

            // Only a call that may be a column's method needs its query bound.
            if ((calls ?? FunctionSummaries.Written(fragment)).FirstOrDefault(c => Unread(c) is not null) is not { } first)
                continue;
            var unread = IsNamedAsAMethod(first)
                ? new Typer(model, definition.Span, SchemaSearch.Within(definition), summaries).UnreadCallee(fragment, definition switch
                {
                    Table table => Typer.RowOf(table),
                    ScalarFunction { Body: SqlBody { Statements: var statements } } scalar => Around(binder.Declarations(scalar.Parameters, statements)),
                    InlineFunction inline => Around(binder.Declarations(inline.Parameters)),
                    _ => QueryScope.Empty(null, NameEnvironment.Empty),
                })
                : Unread(first);
            if (unread is not null)
                return new Reached($"the function {unread}, which the source doesn't hold and which may be a CLR function", IsUnread: true);
        }

        return null;

        static QueryScope Around(BodyDeclarations declarations) => QueryScope.Empty(null, NameEnvironment.Empty.WithDeclarations(declarations));
    }

    private static bool IsNamedAsAMethod(FunctionCall call) =>
        FunctionSummaries.CalleeAnywhere(call) is { } callee
        && TypeMethods.Listed.Select(m => m.Type).Distinct().Append(TypeMethods.Xml).Any(t => TypeMethods.Has(t, callee.Name, call.Parameters.Count));

    private (Dictionary<ObjectName, Reached>, NameMap<Reached>) Find()
    {
        var reaching = new Dictionary<ObjectName, Reached>();
        var named = new NameMap<Reached>(model.Names);
        foreach (var function in model.Functions.OfType<ScalarFunction>().Where(f => f.Body is ClrBody))
        {
            var itself = new Reached(function.Name.ToString(), IsUnread: false);
            reaching[function.Name] = itself;
            named.TryAdd(function.Name.Name, itself);
        }

        var definitions = model.Functions.Where(f => f is ScalarFunction { Body: not ClrBody } or InlineFunction).Cast<SchemaObject>()
            .Concat(model.Views)
            .Concat(model.Tables)
            .ToList();
        foreach (var definition in definitions)
        {
            if (UnreadIn(definition) is not { } unread)
                continue;
            if (definition is ScalarFunction)
                reaching.TryAdd(definition.Name, unread);
            named.TryAdd(definition.Name.Name, unread);
        }

        if (!named.Entries.Any())
            return (reaching, named);

        var bodies = definitions.Select(o => (Object: o, Names: NamesIn(o))).ToList();
        var synonyms = model.Synonyms.Select(s => (s.Name, Target: s.For.Name)).ToList();

        var done = new HashSet<ObjectName>(reaching.Keys);
        bool changed;
        do
        {
            changed = false;
            foreach (var (definition, names) in bodies.Where(b => !done.Contains(b.Object.Name)))
            {
                if (names.SelectMany(named.MayBe).FirstOrDefault().Value is not { } reaches)
                    continue;
                done.Add(definition.Name);
                if (definition is ScalarFunction)
                    reaching[definition.Name] = reaches;
                named.TryAdd(definition.Name.Name, reaches);
                changed = true;
            }

            foreach (var (name, target) in synonyms.Where(s => !named.Contains(s.Name.Name)))
            {
                if (named.MayBe(target).FirstOrDefault().Value is { } reaches)
                    changed |= named.TryAdd(name.Name, reaches);
            }
        }
        while (changed);

        return (reaching, named);
    }

    /// <summary>
    /// What of a definition may call a function, each with its calls where they are known already; for a table, its computed columns' expressions. A null fragment is
    /// a body the source doesn't hold.
    /// </summary>
    private IEnumerable<(TSqlFragment? Fragment, IReadOnlyList<FunctionCall>? Calls)> Fragments(SchemaObject definition) => definition switch
    {
        ScalarFunction { Body: SqlBody body } => [(body.Statements, functions.CallsWritten.GetValueOrDefault(definition.Name))],
        ScalarFunction { Body: EncryptedBody } => [(null, null)],
        InlineFunction inline => [(inline.Query, null)],
        View view => [(view.Query, null)],
        Table table => table.Columns.Select(c => c.ComputedExpression).OfType<TSqlFragment>().Select(e => ((TSqlFragment?)e, (IReadOnlyList<FunctionCall>?)null)),
        _ => [],
    };

    /// <summary>Every identifier in a definition: the names it may read.</summary>
    private HashSet<string> NamesIn(SchemaObject definition)
    {
        var identifiers = new Identifiers();
        foreach (var (fragment, _) in Fragments(definition))
            fragment?.Accept(identifiers);
        return identifiers.Found;
    }

    /// <summary>Collects the value of every identifier a walk of a tree meets.</summary>
    private sealed class Identifiers : TSqlFragmentVisitor
    {
        public HashSet<string> Found { get; } = new(StringComparer.Ordinal);

        public override void Visit(Identifier node) => Found.Add(node.Value);
    }
}

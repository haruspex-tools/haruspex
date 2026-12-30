using System.Collections.Immutable;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Everything an expression's value depends on besides the expression itself: the scope binding gave its query
/// (<see cref="QueryScope"/>), what each relation the scope's sources read holds, the state the statement starts from, and what
/// the conditions around it prove and the construct it is read inside. Binding says which source a name means; this says
/// what that source holds and what is known of it there, so the two never mix: Inference attaches values to what Semantics
/// bound, and never looks a name up itself.
/// </summary>
/// <remarks>
/// Immutable, and passed down rather than kept: a query's scope is entered (<see cref="In"/>), its relations' values attached
/// and its filters' facts added as it is read, and nothing is set before a read and reset after it. A class, not a record:
/// what a source holds is keyed by the source itself, by identity, since two sources of one table in two scopes are equal as
/// records; and nothing compares two scopes.
/// </remarks>
internal sealed class ReadScope
{
    private ReadScope(
        QueryScope bound,
        FlowState state,
        ImmutableDictionary<BoundSource, LocalRelationValues> sources,
        ImmutableDictionary<RelationSymbol, NamedRelation> named,
        Facts facts,
        QuerySpecification? query,
        ImmutableList<QuerySpecification?> aggregating,
        TSqlFragment? foldingMoot,
        TSqlFragment? lengthMoot,
        TSqlFragment? writtenAsJson,
        QuerySpecification? returnedAsRows,
        QuerySpecification? sent,
        OutputReading? output,
        bool fetched,
        bool onPathSteps)
    {
        Bound = bound;
        State = state;
        Sources = sources;
        Named = named;
        Facts = facts;
        Query = query;
        Aggregating = aggregating;
        FoldingMoot = foldingMoot;
        LengthMoot = lengthMoot;
        WrittenAsJson = writtenAsJson;
        ReturnedAsRows = returnedAsRows;
        Sent = sent;
        Output = output;
        Fetched = fetched;
        OnPathSteps = onPathSteps;
    }

    /// <summary>The bound scope of the query being read.</summary>
    public QueryScope Bound { get; }

    /// <summary>The state the statement being read starts from: its variables, temporary tables and JSON.</summary>
    public FlowState State { get; }

    /// <summary>What each source read so far holds, for a source whose target is a relation, by the source itself.</summary>
    public ImmutableDictionary<BoundSource, LocalRelationValues> Sources { get; }

    /// <summary>What each CTE of the statement and <c>inserted</c> and <c>deleted</c> hold, by symbol.</summary>
    public ImmutableDictionary<RelationSymbol, NamedRelation> Named { get; }

    /// <summary>What the filters of the queries and the conditions of the branches being read prove (<see cref="Inference.Facts"/>).</summary>
    public Facts Facts { get; }

    /// <summary>The query whose select list is being read, whose aggregates may be proved and whose grouping an aggregate reads; null outside one.</summary>
    public QuerySpecification? Query { get; }

    /// <summary>The queries whose aggregate's arguments are being read, innermost last: a column read there is a row's, not a group's.</summary>
    public ImmutableList<QuerySpecification?> Aggregating { get; }

    /// <summary>
    /// The expression being read where whether the server folds a CASE, IIF, CHOOSE or COALESCE to one result does not matter, so
    /// its results' JSON is joined: <c>json_query</c>'s argument, which makes either result JSON, and a value assigned, which a
    /// variable or column holds as the same text either way (observed:
    /// Assigned_to_a_variable_coalesce_and_case_over_json_are_the_same_text_whether_or_not_the_server_folds_them). Only the
    /// expression itself: nested in FOR JSON or a constructor, its folding decides whether it is JSON or escaped text.
    /// </summary>
    public TSqlFragment? FoldingMoot { get; }

    /// <summary>
    /// The string being read where a length only its collation decides does not matter, since neither the type, the nullability
    /// nor any value claimed of what reads it depends on that length (<see cref="Typer.AnyLength"/> lists the readers). Only the
    /// expression itself, or what an expression that keeps this mark reads: anywhere else such a string is unknown.
    /// </summary>
    public TSqlFragment? LengthMoot { get; }

    /// <summary>
    /// The expression being read as a value that <c>json_object</c> or <c>json_array</c> writes into its JSON, where a CASE or IIF
    /// whose last result is JSON built here nests as JSON, unless it is in a query without a FROM clause or is folded to a shorter type (observed:
    /// A_case_directly_a_value_of_a_constructor_whose_last_result_is_json_built_here_is_json_over_a_whole_table,
    /// A_case_whose_last_result_is_json_built_here_is_json_in_json_object_and_json_array_in_any_query_with_a_from_but_not_in_json_modify).
    /// Not <c>json_modify</c>'s new value, which the plan decides. Only the expression
    /// itself: inside it, or through a column or variable, it nests as its own reader decides.
    /// </summary>
    public TSqlFragment? WrittenAsJson { get; }

    /// <summary>
    /// The statement's own query whose rows it returns as rows, to the caller or into the table of an <c>INSERT … EXEC</c>: a
    /// column the statement returns as rows, where folding can't change the text, since a CASE there is the text of the result
    /// taken whether or not the server folds it (observed:
    /// A_case_directly_a_column_the_statement_returns_as_rows_is_the_same_text_whether_or_not_the_server_folds_it). Only its
    /// own select list: a derived table's, a CTE's, a view's or a function's column is read again by a query that may nest it.
    /// </summary>
    public QuerySpecification? ReturnedAsRows { get; }

    /// <summary>
    /// The statement's own query whose columns it sends to whoever called it, as rows or as <c>FOR JSON</c> text, so that
    /// nothing in the body cuts one to its type's length: not a query of a set operation, and none under <c>INSERT … EXEC</c>,
    /// whose table is written with them.
    /// </summary>
    public QuerySpecification? Sent { get; }

    /// <summary>What reading a write's <c>OUTPUT</c> knows of the write; null outside one.</summary>
    public OutputReading? Output { get; }

    /// <summary>
    /// Whether this is a cursor's query, read where a <c>FETCH</c> reads its row: the row may have changed since it was kept,
    /// so no filter proves anything of it, and a variable it reads holds what it held when the cursor was declared.
    /// </summary>
    public bool Fetched { get; }

    /// <summary>
    /// Whether an aggregate <c>WITHIN GROUP (GRAPH PATH)</c>'s argument is being read, the one place a <c>FOR PATH</c> table's
    /// column may be: the server refuses it anywhere else (13961; observed: A_for_path_tables_column_is_read_only_in_a_graph_path_aggregate).
    /// </summary>
    public bool OnPathSteps { get; }

    /// <summary>The names in force.</summary>
    public NameEnvironment Names => Bound.Names;

    /// <summary>The scope of a statement, outside any query: no sources, the names in force, the state it starts from, and nothing proved.</summary>
    public static ReadScope Statement(NameEnvironment names, FlowState state) => new(
        QueryScope.Empty(null, names),
        state,
        ImmutableDictionary.Create<BoundSource, LocalRelationValues>(ReferenceEqualityComparer.Instance),
        ImmutableDictionary.Create<RelationSymbol, NamedRelation>(ReferenceEqualityComparer.Instance),
        Facts.None,
        query: null,
        aggregating: [],
        foldingMoot: null,
        lengthMoot: null,
        writtenAsJson: null,
        returnedAsRows: null,
        sent: null,
        output: null,
        fetched: false,
        onPathSteps: false);

    /// <summary>The same values, state and facts in another bound scope: a nested query's, or the one its arguments are read in.</summary>
    public ReadScope In(QueryScope bound) => new(bound, State, Sources, Named, Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope, before any source is attached, for a CTE whose name has a hint: every table it reads is read so, and so is every CTE before it.</summary>
    public ReadScope Under(NameHint hint) => State.Under(hint) is var state && ReferenceEquals(state, State) ? this : new(
        Bound, state, Sources, Named.SetItems(Named.Select(n => KeyValuePair.Create(n.Key, n.Value.Under(hint)))), Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope with what a source's relation holds attached.</summary>
    public ReadScope Attached(BoundSource source, LocalRelationValues values) =>
        new(Bound, State, Sources.SetItem(source, values), Named, Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope with what a CTE or a pseudo-table holds, for the rest of the statement.</summary>
    public ReadScope Naming(RelationSymbol relation, NamedRelation values) =>
        new(Bound, State, Sources, Named.SetItem(relation, values), Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading <paramref name="query"/>'s select list, with what its filters prove added.</summary>
    public ReadScope Selecting(QuerySpecification query, Facts.Found filters) =>
        new(Bound, State, Sources, Named, Facts.With(filters), query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading <paramref name="query"/>'s assignments (<c>SELECT @v = …</c>), whose filters prove nothing kept.</summary>
    public ReadScope Assigning(QuerySpecification query) =>
        new(Bound, State, Sources, Named, Facts, query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading a branch, with what its conditions prove added.</summary>
    public ReadScope Branching(Facts.Found conditions) =>
        new(Bound, State, Sources, Named, Facts.With(conditions), Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading an aggregate's arguments, of the query whose select list is being read.</summary>
    public ReadScope InAggregate() =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating.Add(Query), FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading, in a row that doesn't total over it, an expression <paramref name="query"/> is grouped by: its columns are the group's own, as an aggregate's are.</summary>
    public ReadScope OfTheGroup(QuerySpecification query) =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating.Add(query), FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>
    /// This scope reading what a <c>PIVOT</c> or <c>UNPIVOT</c> computes over its input: inside no query's select list, so no
    /// enclosing query's <c>GROUP BY</c>, <c>HAVING</c> or window reaches its aggregate, which groups as the operator does.
    /// </summary>
    public ReadScope Operating() =>
        new(Bound, State, Sources, Named, Facts, query: null, aggregating: [], foldingMoot: null, lengthMoot: null, writtenAsJson: null, returnedAsRows: null, sent: null, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading an aggregate's argument over a path's steps, each in another row than the current one.</summary>
    public ReadScope OnAPathsSteps() =>
        new(Bound, State, Sources, Named, Facts.InAnotherRow(), Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, onPathSteps: true);

    /// <summary>This scope reading a value of another row than the current one, as <c>LAG</c> does (<see cref="Facts.InAnotherRow"/>).</summary>
    public ReadScope InAnotherRow() =>
        new(Bound, State, Sources, Named, Facts.InAnotherRow(), Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading a value that may be of another group than the current one (<see cref="Facts.InAnyGroup"/>).</summary>
    public ReadScope InAnyGroup() =>
        new(Bound, State, Sources, Named, Facts.InAnyGroup(), Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading <paramref name="expression"/> where whether the server folds it does not matter (<see cref="FoldingMoot"/>).</summary>
    public ReadScope FoldingMootAt(TSqlFragment expression) =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating, expression, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading <paramref name="expression"/> where a length its collation decides does not matter (<see cref="LengthMoot"/>).</summary>
    public ReadScope LengthMootAt(TSqlFragment expression) =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating, FoldingMoot, expression, WrittenAsJson, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading <paramref name="expression"/> as a value a JSON constructor writes (<see cref="WrittenAsJson"/>).</summary>
    public ReadScope WritingAsJson(TSqlFragment expression) =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating, FoldingMoot, LengthMoot, expression, ReturnedAsRows, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading a statement whose own query <paramref name="query"/> returns its rows (<see cref="ReturnedAsRows"/>).</summary>
    public ReadScope ReturningRows(QuerySpecification query) =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, query, Sent, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading a statement whose own query <paramref name="query"/> sends its columns to the caller
    /// (<see cref="Sent"/>).</summary>
    public ReadScope Sending(QuerySpecification query) =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, query, Output, Fetched, OnPathSteps);

    /// <summary>This scope reading a write's <c>OUTPUT</c>, which knows what <paramref name="output"/> says of the write.</summary>
    public ReadScope Outputting(OutputReading output) =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, output, Fetched, OnPathSteps);

    /// <summary>This scope reading a cursor's query where a <c>FETCH</c> reads its row.</summary>
    public ReadScope Fetching() =>
        new(Bound, State, Sources, Named, Facts, Query, Aggregating, FoldingMoot, LengthMoot, WrittenAsJson, ReturnedAsRows, Sent, Output, fetched: true, onPathSteps: OnPathSteps);

    /// <summary>What a source's relation holds; the source's values were attached when its query's scope was entered.</summary>
    public LocalRelationValues Of(BoundSource source) =>
        Sources.TryGetValue(source, out var values) ? values : throw new InvalidOperationException($"No values are attached to the source {Syntax.FragmentText.OneLine(source.Syntax)}.");
}

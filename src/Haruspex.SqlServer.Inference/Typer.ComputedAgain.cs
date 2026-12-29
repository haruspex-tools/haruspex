using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What may differ when an expression is evaluated again: the one rule COALESCE, a select list's columns and the proofs of filters and
// branches read. README.md in this folder ("CLR functions") gives it; the observations are ComputedAgainObservationTests in the
// differential tests, and the decision is docs/decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md.
internal sealed partial class Typer
{
    /// <summary>
    /// What may differ when <paramref name="expression"/> is evaluated again in one row (<see cref="Evaluations"/>).
    /// </summary>
    /// <param name="scope">The scope it is read in, through which its columns are read; null for a table's computed column, whose
    /// expression reads only the table's stored columns.</param>
    /// <param name="row">The scope of the table's own row, where <paramref name="scope"/> is null.</param>
    private Evaluations EvaluationsOf(ScalarExpression expression, ReadScope? scope, QueryScope? row = null)
    {
        var finder = new EvaluationFinder(this, scope, scope?.Bound ?? row, []);
        expression.Accept(finder);
        return new Evaluations(finder.MayDiffer, finder.Again, finder.Call, finder.Carried, finder.Converted);
    }

    /// <summary>
    /// What may differ when an expression is evaluated again in one row.
    /// </summary>
    /// <param name="MayDiffer">
    /// Whether evaluating it again may give another value: it holds a subquery, or a call other than an aggregate (computed once
    /// per group, unless <paramref name="Again"/> says otherwise) or one of the built-ins that read only their arguments. What <c>COALESCE</c> asks of its own arguments, which it
    /// reads twice (observed: <c>Coalesce_reads_a_subquery_twice_so_it_can_be_null_where_isnull_cannot</c>). The current date and
    /// time do not read only their arguments, but are never NULL, so a COALESCE never reads them twice.
    /// </param>
    /// <param name="Again">
    /// The call that makes it a value the server may compute again where a column holding it is read, after a filter tested the
    /// column (<see cref="ComputedAgain"/>): a CLR scalar function's call, or a T-SQL one's that reaches one, written in it or held
    /// by a column, a parameter or a relation it reads. Null when there is none. NEWID, CRYPT_GEN_RANDOM, RAND and the runtime
    /// constants differ between evaluations but don't count: they were observed computed again only as an inline function's argument
    /// (<see cref="Value.Copied"/>) and in a list that reads no table (<see cref="Value.Differs"/>).
    /// </param>
    /// <param name="Call">
    /// The first call in it, outside a subquery, that may give another value each time, whatever function it calls: any but one known to read
    /// only its arguments (<see cref="FunctionTyping.ReadsOnlyItsArguments"/>) or to give one value throughout a statement
    /// (<see cref="FunctionTyping.OnceAStatement"/>), so a function the catalogue lacks counts. Null when there is none.
    /// </param>
    /// <param name="Carried">The same, held by a column it reads outside a subquery (<see cref="Value.Differs"/>).</param>
    /// <param name="Converted">Why a set operation's conversion may have made a column or a parameter it reads outside a subquery NULL (<see cref="Value.ListConverted"/>).</param>
    private readonly record struct Evaluations(bool MayDiffer, ComputedAgain? Again, ComputedAgain? Call, ComputedAgain? Carried, EquatableArray<IrNullReason> Converted);

    /// <summary>
    /// A select list's column, marked when the server may compute it again where it is read (<see cref="Value.ComputedAgain"/>),
    /// whatever its own rule typed: only the expression says so.
    /// </summary>
    /// <param name="value">The column's value.</param>
    /// <param name="expression">The column's expression.</param>
    /// <param name="scope">What it is read under.</param>
    /// <param name="readsNothing">
    /// Whether it is a <c>VALUES</c> row's, or its query has no <c>FROM</c>, so that what it calls goes with the column (<see cref="Value.Differs"/>).
    /// A column it reads is then an outer query's, computed before, which was never computed again (observed:
    /// A_filter_held_of_a_list_of_one_row_a_union_a_table_a_column_a_subquery_and_stored_rows).
    /// </param>
    private Value Projected(Value value, ScalarExpression expression, ReadScope scope, bool readsNothing = false)
    {
        var found = EvaluationsOf(expression, scope);
        var differs = readsNothing ? found.Call : found.Carried;
        var marked = found.Again == value.ComputedAgain && differs == value.Differs && found.Converted == value.ListConverted
            ? value
            : value with { ComputedAgain = found.Again, Differs = differs, ListConverted = found.Converted, Digits = value.Digits, Pieces = value.Pieces };

        // After the mark, which it reads.
        return AsColumn(marked);
    }

    /// <summary>
    /// A column of one row of a <c>VALUES</c> list of several, or of one query of a <c>UNION ALL</c>: where it calls what may give another value
    /// each time and reads no table, the server puts the call where the list's column is read, and computes it for each use (observed:
    /// A_filter_proves_nothing_of_a_column_of_a_list_that_reads_no_table_wherever_the_list_stands). A list where another query reads a table was
    /// not computed again, but is marked alike, since that rests on how the server simplifies the query.
    /// </summary>
    private static Value Listed(Value value) => value is { ComputedAgain: null, Differs: { } differs }
        ? value with { ComputedAgain = differs, Digits = value.Digits, Pieces = value.Pieces }
        : value;

    /// <summary>
    /// Why a value is still nullable where a filter or a branch proved it non-null: never, unless the server may compute it again
    /// after the test, when the test proves nothing and the value keeps its reasons, with the one that says so.
    /// </summary>
    private static EquatableArray<IrNullReason> Proved(EquatableArray<IrNullReason> because, ComputedAgain? again) =>
        again is null || because.Count == 0 ? [] : NullReasons.Join(because, [again.Reason]);

    /// <summary>What a column read in the scope holds that the server may compute again; null for one it may not.</summary>
    /// <param name="column">The column.</param>
    /// <param name="scope">What it is read under.</param>
    /// <param name="seen">The queries this search has looked in, so that each is looked in once: a CTE may read itself.</param>
    private ComputedAgain? ComputedAgainIn(ColumnReferenceExpression column, ReadScope scope, HashSet<QueryExpression> seen) => binder.Resolve(column, scope.Bound) switch
    {
        // A relation inside a subquery has no values attached here: what it reads is looked in where the walk comes to it.
        RelationColumn { Ordinal: >= 0 } local when scope.Sources.TryGetValue(local.Source, out var held) && held.Values is { } values && local.Ordinal < values.Count => values[local.Ordinal].ComputedAgain,
        TableColumn { Table: var table, Column.ComputedExpression: { } computed } => ComputedAgainOf(table, computed),
        UnlistedColumn { Source: var source } => UnreadAt(source, scope, Text(column), At(column), seen),
        Unresolved => Around(scope.Bound).SelectMany(s => s.Sources).Select(s => UnreadAt(s, scope, Text(column), At(column), seen)).FirstOrDefault(a => a is not null),
        _ => null,
    };

    private static IEnumerable<QueryScope> Around(QueryScope scope)
    {
        for (var each = scope; each is not null; each = each.Parent)
            yield return each;
    }

    /// <summary>
    /// What a column of <paramref name="source"/> may hold that the server may compute again, where the source's columns aren't known, or it is a table that computes one: a view, table or function the project
    /// doesn't hold may compute one by a CLR function (observed: <c>A_clr_functions_value_read_from_another_database_is_computed_again</c>). Null for a source whose columns are known, whose
    /// values say so themselves, and for rows that are stored or that the server supplies.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="scope">What the statement reads under.</param>
    /// <param name="read">What reads it, as written.</param>
    /// <param name="at">Where that is.</param>
    /// <param name="seen">The queries this search has looked in.</param>
    private ComputedAgain? UnreadAt(BoundSource source, ReadScope scope, string read, SourceLocation at, HashSet<QueryExpression> seen)
    {
        return source.Target switch
        {
            UnresolvedTarget or RelationTarget { Relation: TableFunctionCall { Columns: null, Callee: not KnownCallee } } => Unread(),

            // A subquery may read any of its columns, by its name or through a star; a referenced database's table isn't among those ClrCallers knows by name.
            TableTarget { Table: var table } => table.Columns.Select(c => c.ComputedExpression is { } computed ? ComputedAgainOf(table, computed) : null).FirstOrDefault(a => a is not null),
            RelationTarget { Relation: CommonTable cte } => InCte(cte, scope, seen),
            RelationTarget { Relation: DerivedTable { Columns: null, Query: var query } } => InQuery(query, scope, seen),
            RelationTarget { Relation: ViewRelation { Columns: null } or TableFunctionCall { Columns: null, Callee: KnownCallee } } => Named(),
            RelationTarget { Relation.Columns: null } when source.Syntax is PivotedTableReference or UnpivotedTableReference => Unread(),
            _ => null,
        };

        ComputedAgain? Unread() => Reaching(summaries.ClrCallers.UnreadSource(source.Syntax, search.Own ?? "dbo"));

        // One the project holds, whose columns it can't list.
        ComputedAgain? Named()
        {
            var names = new NameFinder();
            source.Syntax.Accept(names);
            return Reaching(names.Found.Select(summaries.ClrCallers.Named).FirstOrDefault(r => r is not null));
        }

        ComputedAgain? Reaching(ClrCallers.Reached? reached) => reached is null ? null : new ComputedAgain(read, at, reached.Name) { IsUnread = reached.IsUnread };
    }

    /// <summary>The same for a CTE: what its columns hold, or, where they can't be listed, what its query reads.</summary>
    private ComputedAgain? InCte(CommonTable cte, ReadScope scope, HashSet<QueryExpression> seen) =>
        scope.Named.TryGetValue(cte, out var held) && held.Values.Values is { } values
            ? values.Select(v => v.ComputedAgain).FirstOrDefault(c => c is not null)
            : InQuery(binder.Bind(cte.Definition.QueryExpression, null, scope.Names), scope, seen);

    private ComputedAgain? InQuery(BoundQuery query, ReadScope scope, HashSet<QueryExpression> seen)
    {
        if (!seen.Add(query.Syntax))
            return null;
        var finder = new EvaluationFinder(this, scope, scope.Bound, seen, query);
        query.Syntax.Accept(finder);
        return finder.Again;
    }

    private sealed class NameFinder : TSqlFragmentVisitor
    {
        public List<string> Found { get; } = [];

        public override void Visit(Identifier node) => Found.Add(node.Value);
    }

    /// <summary>
    /// What a table's computed column holds that the server may compute again, PERSISTED or not; null when it holds none. Its
    /// expression is in the table's own file, so it is read by a typer over that file, as <see cref="ComputedColumn"/> reads it.
    /// </summary>
    private ComputedAgain? ComputedAgainOf(Table table, ScalarExpression expression) =>
        new Typer(model, table.Span, SchemaSearch.Caller, summaries, inComputedColumn: true).EvaluationsOf(expression, null, RowOf(table)).Again;

    /// <summary>
    /// Whether <paramref name="fragment"/>, the definition this typer reads or a part of it, calls a function the source doesn't hold
    /// (<see cref="ClrCallers.Unread"/>), and which: the first that isn't surely a method of a column.
    /// </summary>
    /// <param name="fragment">A body, a query or a computed column's expression.</param>
    /// <param name="bound">What is in scope around it.</param>
    internal string? UnreadCallee(TSqlFragment fragment, QueryScope bound)
    {
        var finder = new UnreadFinder(this, bound);
        fragment.Accept(finder);
        return finder.Found;
    }

    /// <summary>The scope of a table's own row, which its computed columns' expressions are read in.</summary>
    internal static QueryScope RowOf(Table table) =>
        QueryScope.OfRow(new BoundSource(null, new TableTarget(table), null, new NamedTableReference()), NameEnvironment.Empty);

    /// <summary>A walk that knows the scope of the query it is in, bound only where it is asked for.</summary>
    private abstract class NestedQueries(Typer typer, QueryScope? bound, BoundQuery? root = null) : TSqlFragmentVisitor
    {
        /// <summary>The statements, subqueries and queries the walk is in, from the outermost.</summary>
        private readonly List<TSqlFragment> within = [];

        public override void ExplicitVisit(SelectStatement node)
        {
            within.Add(node);
            base.ExplicitVisit(node);
            within.RemoveAt(within.Count - 1);
        }

        public override void ExplicitVisit(ScalarSubquery node)
        {
            within.Add(node);
            base.ExplicitVisit(node);
            within.RemoveAt(within.Count - 1);
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            within.Add(node);
            base.ExplicitVisit(node);
            within.RemoveAt(within.Count - 1);
        }

        /// <summary>The scope of <paramref name="query"/>, which the walk comes to next; null where it isn't found.</summary>
        protected QueryScope? Within(QuerySpecification query)
        {
            within.Add(query);
            var scope = BoundHere();
            within.RemoveAt(within.Count - 1);
            return scope;
        }

        /// <summary>The scope of the query the walk is in; null where one isn't found.</summary>
        protected QueryScope? BoundHere()
        {
            var here = bound;
            var queries = new Dictionary<QuerySpecification, QueryScope>(ReferenceEqualityComparer.Instance);
            if (root is not null)
                Add(root);
            foreach (var outer in within)
            {
                if (here is null)
                    return null;
                if (outer is SelectStatement { QueryExpression: var selected } statement)
                {
                    var with = typer.binder.BindWith(statement.WithCtesAndXmlNamespaces, here.Names);
                    foreach (var cte in with.Ctes)
                        Add(cte.Query);
                    Add(typer.binder.Bind(selected, null, with.Names));
                }
                else if (outer is ScalarSubquery subquery)
                {
                    Add(typer.binder.Bind(subquery.QueryExpression, here, here.Names));
                }
                else if (outer is QuerySpecification query)
                {
                    here = queries.GetValueOrDefault(query);
                }

                if (outer is QuerySpecification && here is not null)
                    AddSources(here);
            }

            return here;

            // A derived table that is pivoted is a source of the pivot's input.
            void AddSources(QueryScope scope)
            {
                foreach (var source in scope.Sources)
                {
                    switch (source.Target)
                    {
                        case RelationTarget { Relation: DerivedTable derived }:
                            Add(derived.Query);
                            break;
                        case RelationTarget { Relation: PivotTable { Input: var input } }:
                            AddSources(input);
                            break;
                        case RelationTarget { Relation: UnpivotTable { Input: var input } }:
                            AddSources(input);
                            break;
                        default:
                            break;
                    }
                }
            }

            void Add(BoundQuery query)
            {
                foreach (var specification in Cardinality.Specifications(query))
                    queries[specification.Query] = specification.Scope;
            }
        }
    }

    /// <summary>The first call of a function the source doesn't hold.</summary>
    private sealed class UnreadFinder(Typer typer, QueryScope bound) : NestedQueries(typer, bound)
    {
        private readonly Typer typer = typer;

        public string? Found { get; private set; }

        public override void Visit(FunctionCall node)
        {
            if (Found is null && typer.summaries.ClrCallers.Unread(node) is { } unread && typer.cardinality.MayCallFunction(node, null, BoundHere()))
                Found = unread;
        }
    }

    private sealed class EvaluationFinder(Typer typer, ReadScope? scope, QueryScope? bound, HashSet<QueryExpression> seen, BoundQuery? root = null) : NestedQueries(typer, bound, root)
    {
        private readonly Typer typer = typer;

        /// <summary>How many subqueries deep the walk is, a query looked in for what its columns hold counting as one.</summary>
        private int subqueries = root is null ? 0 : 1;

        public bool MayDiffer { get; private set; }

        public ComputedAgain? Again { get; private set; }

        public ComputedAgain? Call { get; private set; }

        public ComputedAgain? Carried { get; private set; }

        public EquatableArray<IrNullReason> Converted { get; private set; } = [];

        /// <summary>Notes a call that may give another value each time (<see cref="Evaluations"/>).</summary>
        private void Differs(ScalarExpression call)
        {
            if (Call is null && subqueries == 0)
                Call = new ComputedAgain(Text(call), typer.At(call), null) { IsListed = true };
        }

        // CURRENT_TIMESTAMP, CURRENT_USER and their like have no brackets, so ScriptDom reads them apart from a call.
        public override void Visit(ParameterlessCall node)
        {
            if (TypingOf(node) is not { OnceAStatement: true })
                Differs(node);
        }

        // A model's answer, and {fn RAND()}, whose name the catalogue doesn't hold.
        public override void Visit(AIGenerateEmbeddingsFunctionCall node) => Unknown(node);

        public override void Visit(OdbcFunctionCall node) => Unknown(node);

        private void Unknown(ScalarExpression call)
        {
            MayDiffer = true;
            Differs(call);
        }

        public override void Visit(FunctionCall node)
        {
            if (!(node.CallTarget is null && node.OverClause is null && (IsAggregate(node) || TypingOf(node) is { ReadsOnlyItsArguments: true })))
            {
                MayDiffer = true;

                // A method of a column whose type has it, as an xml column's value(), reads the column and nothing else; a type's own (T::Make()) is .NET code.
                var once = node.CallTarget switch
                {
                    null => TypingOf(node) is { OnceAStatement: true },
                    UserDefinedTypeCallTarget => false,
                    _ => !typer.cardinality.MayCallFunction(node, scope, BoundHere()),
                };
                if (!once)
                    Differs(node);
            }

            if (Again is not null)
                return;
            if (FunctionSummaries.Callee(node) is { } callee && typer.model.FindFunction(callee) is not null)
            {
                if (typer.summaries.ClrCallers.Of(callee) is { } reaches)
                    Again = new ComputedAgain(Text(node), typer.At(node), reaches.Name == callee.ToString() ? null : reaches.Name) { IsUnread = reaches.IsUnread };
            }
            else if (FunctionSummaries.CalleeAnywhere(node) is { } named
                && (typer.summaries.ClrCallers.Named(named.Name), typer.summaries.ClrCallers.Unread(node)) is var (known, unread) && (known is not null || unread is not null)
                && typer.cardinality.MayCallFunction(node, scope, BoundHere()))
            {
                // The source doesn't hold it, so it may be a CLR function, in this database or in another; or it is a synonym's name.
                Again = new ComputedAgain(Text(node), typer.At(node), known?.Name) { IsUnread = known is not { IsUnread: false } };
            }
        }

        // A value of the session (@@IDENTITY) reads more than its arguments, so it counts as a call does.
        public override void Visit(GlobalVariableExpression node)
        {
            if (TypingOf(node) is { ReadsOnlyItsArguments: true })
                return;
            Unknown(node);
        }

        // A column holds what its relation's select list computed; one bound outside this expression is read through the scope,
        // and one of a relation inside it (a subquery's) is read below, by the relation's name, or seen as the calls it holds. A name inside a subquery is looked
        // for there first.
        public override void Visit(ColumnReferenceExpression node)
        {
            if (scope is not null && subqueries == 0 && node.ColumnType == ColumnType.Regular
                && typer.binder.Resolve(node, scope.Bound) is RelationColumn { Ordinal: >= 0 } read && scope.Sources.TryGetValue(read.Source, out var held)
                && held.Values is { } values && read.Ordinal < values.Count)
            {
                Carried ??= values[read.Ordinal].Differs;
                Converted = NullReasons.Join(Converted, values[read.Ordinal].ListConverted);
            }

            if (Again is null && scope is not null && node.ColumnType == ColumnType.Regular)
                Again = typer.ComputedAgainIn(node, subqueries > 0 && BoundHere() is { } own ? scope.In(own) : scope, seen);
        }

        // An inline function's parameter is its argument, put in its place by the server, which copies it as written.
        public override void Visit(VariableReference node)
        {
            if (scope is not null && Binder.Resolve(node, scope.Names) is ParameterVariable parameter
                && typer.parameters.TryGetValue(parameter.Name, out var argument))
            {
                if (argument.Copied is not null)
                    Unknown(node);

                Again ??= argument.ComputedAgain;
                if (subqueries == 0)
                    Converted = NullReasons.Join(Converted, argument.ListConverted);
            }
        }

        // Inside a subquery, a relation it reads is known by name only, since the subquery isn't bound here: a CTE of the scope by
        // what its columns hold, and a view, function or table by ClrCallers. A name that matches when it means another only marks
        // more, which claims less.
        public override void ExplicitVisit(ScalarSubquery node)
        {
            MayDiffer = true;
            subqueries++;
            base.ExplicitVisit(node);
            subqueries--;
        }

        // What a subquery reads that the source doesn't hold isn't known by name, so its sources are bound.
        public override void ExplicitVisit(QuerySpecification node)
        {
            if (Again is null && subqueries > 0 && scope is not null)
            {
                var sources = (Within(node) ?? ((BoundSpecification)typer.binder.Bind(node, scope.Bound, scope.Names)).Scope).Sources;
                Again = sources.Select(s => typer.UnreadAt(s, scope, s.WrittenName ?? "A subquery", typer.At(s.Syntax), seen)).FirstOrDefault(a => a is not null);
            }

            base.ExplicitVisit(node);
        }

        // A CTE the name surely means, or else one it may mean: either may compute the value again.
        private CommonTable? Cte(NameEnvironment names, string name) =>
            names.Find(name, typer.model.Names) as CommonTable ?? (names.MayBeCtes(name, typer.model.Names) is [var mayBe, ..] ? mayBe : null);

        public override void Visit(Identifier node)
        {
            if (Again is not null || subqueries == 0)
                return;
            if (scope is not null && Cte(scope.Names, node.Value) is { } cte && scope.Named.ContainsKey(cte))
                Again = typer.InCte(cte, scope, seen);
            else if (typer.summaries.ClrCallers.Named(node.Value) is { } reaches)
                Again = new ComputedAgain(node.Value, typer.At(node), reaches.Name) { IsUnread = reaches.IsUnread };
        }
    }
}

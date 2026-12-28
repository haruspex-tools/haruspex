using Haruspex.Collections;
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
        var finder = new EvaluationFinder(this, scope, scope?.Bound ?? row);
        expression.Accept(finder);
        return new Evaluations(finder.MayDiffer, finder.Again);
    }

    /// <summary>
    /// What may differ when an expression is evaluated again in one row.
    /// </summary>
    /// <param name="MayDiffer">
    /// Whether evaluating it again may give another value: it holds a subquery, or a call other than an aggregate (computed once
    /// per group) or one of the built-ins that read only their arguments. What <c>COALESCE</c> asks of its own arguments, which it
    /// reads twice (observed: <c>Coalesce_reads_a_subquery_twice_so_it_can_be_null_where_isnull_cannot</c>). The current date and
    /// time do not read only their arguments, but are never NULL, so a COALESCE never reads them twice.
    /// </param>
    /// <param name="Again">
    /// The call that makes it a value the server may compute again where a column holding it is read, after a filter tested the
    /// column (<see cref="ComputedAgain"/>): a CLR scalar function's call, or a T-SQL one's that reaches one, written in it or held
    /// by a column, a parameter or a relation it reads. Null when there is none. NEWID, CRYPT_GEN_RANDOM, RAND and the runtime
    /// constants differ between evaluations but were never observed computed again there, so they don't count.
    /// </param>
    private readonly record struct Evaluations(bool MayDiffer, ComputedAgain? Again);

    /// <summary>
    /// A select list's column, marked when the server may compute it again where it is read (<see cref="Value.ComputedAgain"/>),
    /// whatever its own rule typed: only the expression says so.
    /// </summary>
    private Value Projected(Value value, ScalarExpression expression, ReadScope scope) =>
        value.Why is not null || EvaluationsOf(expression, scope).Again is not { } again
            ? value.ComputedAgain is null ? value : value with { ComputedAgain = null, Digits = value.Digits, Pieces = value.Pieces }
            : value with { ComputedAgain = again, Digits = value.Digits, Pieces = value.Pieces };

    /// <summary>
    /// Why a value is still nullable where a filter or a branch proved it non-null: never, unless the server may compute it again
    /// after the test, when the test proves nothing and the value keeps its reasons, with the one that says so.
    /// </summary>
    private static EquatableArray<IrNullReason> Proved(EquatableArray<IrNullReason> because, ComputedAgain? again) =>
        again is null || because.Count == 0 ? [] : NullReasons.Join(because, [again.Reason]);

    /// <summary>What a column read in the scope holds that the server may compute again; null for one it may not.</summary>
    private ComputedAgain? ComputedAgainIn(ColumnReferenceExpression column, ReadScope scope) => binder.Resolve(column, scope.Bound) switch
    {
        RelationColumn { Ordinal: >= 0 } local when scope.Of(local.Source) is { Values: { } values } && local.Ordinal < values.Count => values[local.Ordinal].ComputedAgain,
        TableColumn { Table: var table, Column.ComputedExpression: { } computed } => ComputedAgainOf(table, computed),
        _ => null,
    };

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
    private abstract class NestedQueries(Typer typer, QueryScope? bound) : TSqlFragmentVisitor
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

        /// <summary>The scope of the query the walk is in; null where one isn't found.</summary>
        protected QueryScope? BoundHere()
        {
            var here = bound;
            var queries = new Dictionary<QuerySpecification, QueryScope>(ReferenceEqualityComparer.Instance);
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

                foreach (var source in outer is QuerySpecification ? here?.Sources ?? [] : [])
                {
                    if (source.Target is RelationTarget { Relation: DerivedTable derived })
                        Add(derived.Query);
                }
            }

            return here;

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

    private sealed class EvaluationFinder(Typer typer, ReadScope? scope, QueryScope? bound) : NestedQueries(typer, bound)
    {
        private readonly Typer typer = typer;

        /// <summary>How many subqueries deep the walk is.</summary>
        private int subqueries;

        public bool MayDiffer { get; private set; }

        public ComputedAgain? Again { get; private set; }

        public override void Visit(FunctionCall node)
        {
            MayDiffer |= !(node.CallTarget is null && node.OverClause is null && (IsAggregate(node) || TypingOf(node) is { ReadsOnlyItsArguments: true }));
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
        public override void Visit(GlobalVariableExpression node) => MayDiffer |= TypingOf(node) is not { ReadsOnlyItsArguments: true };

        // A column holds what its relation's select list computed; one bound outside this expression is read through the scope,
        // and one of a relation inside it (a subquery's) is read below, by the relation's name, or seen as the calls it holds.
        public override void Visit(ColumnReferenceExpression node)
        {
            if (Again is null && scope is not null && node.ColumnType == ColumnType.Regular)
                Again = typer.ComputedAgainIn(node, scope);
        }

        // An inline function's parameter is its argument, put in its place by the server, which copies it as written.
        public override void Visit(VariableReference node)
        {
            if (Again is null && scope is not null && Binder.Resolve(node, scope.Names) is ParameterVariable parameter
                && typer.parameters.TryGetValue(parameter.Name, out var argument))
            {
                Again = argument.ComputedAgain;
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

        // A CTE the name surely means, or else one it may mean: either may compute the value again.
        private CommonTable? Cte(NameEnvironment names, string name) =>
            names.Find(name, typer.model.Names) as CommonTable ?? (names.MayBeCtes(name, typer.model.Names) is [var mayBe, ..] ? mayBe : null);

        public override void Visit(Identifier node)
        {
            if (Again is not null || subqueries == 0)
                return;
            if (scope is not null && Cte(scope.Names, node.Value) is { } cte && scope.Named.TryGetValue(cte, out var held))
                Again = held.Values.Values?.Select(v => v.ComputedAgain).FirstOrDefault(c => c is not null);
            else if (typer.summaries.ClrCallers.Named(node.Value) is { } reaches)
                Again = new ComputedAgain(node.Value, typer.At(node), reaches.Name) { IsUnread = reaches.IsUnread };
        }
    }
}

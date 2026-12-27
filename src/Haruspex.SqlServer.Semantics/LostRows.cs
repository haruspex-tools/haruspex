using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which expressions may lose the row they are read for. SQL Server takes an <c>UNPIVOT</c> of a row that is always there for at least one row,
/// though it drops a NULL and may give none; a scalar subquery of it then joins its row away, where any other gives NULL (observed:
/// <c>A_scalar_subquery_of_an_unpivot_of_one_row_loses_the_row_that_reads_it</c>). So a query with such a subquery isn't surely one row, a
/// <c>SET</c> may leave its variable as it was, and an <c>ELSE</c> may be taken whatever its condition holds.
/// </summary>
/// <remarks>
/// <para>
/// It is an over-approximation, by name and from the syntax alone: every <c>UNPIVOT</c> counts but one whose input surely reads a table's rows, which the
/// server knows may be none (<see cref="Reader.IsGrounded(QueryExpression)"/>), and a view, function or synonym counts wherever one that may be it does. A name
/// that matches when the object is another only claims less.
/// </para>
/// <para>
/// A view or function the source doesn't hold is not taken to lose a row, nor is one that <c>sp_rename</c> or a schema's transfer gave the name it is
/// read by: neither is found where it is read, so the value it gives is unknown there.
/// </para>
/// </remarks>
/// <param name="model">The model.</param>
public sealed class LostRows(DatabaseModel model)
{
    private readonly Lazy<Modules> modules = new(() => new Modules(model));

    /// <summary>The first scalar subquery or call in <paramref name="fragment"/>, an expression or a condition, that may lose the row it is read for; null when none may.</summary>
    /// <param name="fragment">The expression or condition.</param>
    /// <param name="names">The names in force where it is read, for its CTEs.</param>
    public TSqlFragment? In(TSqlFragment fragment, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(names);
        var reader = new Reader(modules.Value, names, []);
        fragment.Accept(reader);
        return reader.Found;
    }

    /// <summary>Whether <paramref name="query"/> may lose a row of its own to an expression in it.</summary>
    /// <param name="query">The query.</param>
    /// <param name="aggregates">Whether it is an aggregate query without <c>GROUP BY</c>, whose one row is there whatever its FROM and WHERE lose.</param>
    /// <param name="names">The names in force where it is read, for its CTEs.</param>
    public bool From(QuerySpecification query, bool aggregates, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(names);
        var reader = new Reader(modules.Value, names, []);
        reader.Read(query, aggregates);
        return reader.Found is not null;
    }

    /// <summary>What each name in the source may mean, and which of the views, functions and synonyms may lose a row.</summary>
    private sealed class Modules
    {
        private readonly NameMap<SchemaObject> readable;
        private readonly NameMap<bool> losing;
        private readonly HashSet<SchemaObject> reading = new(ReferenceEqualityComparer.Instance);

        public Modules(DatabaseModel model)
        {
            Model = model;
            readable = new(model.Names);
            losing = new(model.Names);
            foreach (var named in model.Tables.Concat(model.Readable))
                readable.Add(named.Name.Name, named);

            // Until nothing more is added: a module loses a row where one it reads or calls does, and a synonym where what it stands for does.
            var bodies = model.Databases.Values.Prepend(model).SelectMany(Bodies).ToList();
            var synonyms = model.Databases.Values.Prepend(model).SelectMany(d => d.Synonyms).ToList();
            while (bodies.RemoveAll(b => Loses(b.Body) && Add(b.Name)) + synonyms.RemoveAll(s => Loses(s.For.Name) && Add(s.Name.Name)) > 0)
            {
            }
        }

        public DatabaseModel Model { get; }

        /// <summary>Whether a view, function or synonym of this name may lose a row.</summary>
        public bool Loses(string name) => losing.Count > 0 && losing.MayBe(name).Any();

        /// <summary>Whether everything a name in FROM may mean here surely reads a table's rows.</summary>
        public bool IsGrounded(SchemaObjectName name)
        {
            if (name.DatabaseIdentifier is not null)
                return false;
            var may = readable.MayBe(name.BaseIdentifier.Value).ToList();
            return may.Count > 0 && may.All(m => IsGrounded(m.Value));
        }

        private bool IsGrounded(SchemaObject named)
        {
            // One read inside itself is not a deployable view; nothing is claimed of it.
            if (!reading.Add(named))
                return false;
            var grounded = named switch
            {
                Table => true,
                View { Redefinition: null, Query: { } query } => IsGrounded(query),
                InlineFunction { Redefinition: null, Query: var query } => IsGrounded(query),
                _ => false,
            };
            reading.Remove(named);
            return grounded;
        }

        private bool IsGrounded(SelectStatement statement) => new Reader(this, NameEnvironment.Empty, CtesOf(statement)).IsGrounded(statement.QueryExpression);

        private bool Add(string name)
        {
            losing.Add(name, true);
            return true;
        }

        private bool Loses(TSqlFragment body)
        {
            var reader = new Reader(this, NameEnvironment.Empty, CtesOf(body));
            body.Accept(reader);
            return reader.Found is not null;
        }

        private static IEnumerable<(string Name, TSqlFragment Body)> Bodies(DatabaseModel database) =>
            database.Views.Cast<Module>().Concat(database.Functions).SelectMany(m => m switch
            {
                View { Query: { } query } => [(m.Name.Name, query)],
                InlineFunction inline => [(m.Name.Name, inline.Query)],
                ScalarFunction { Body: SqlBody body } => [(m.Name.Name, body.Statements)],
                _ => Array.Empty<(string, TSqlFragment)>(),
            });

        /// <summary>Every CTE of a body, wherever it is in scope: one of the name read elsewhere only claims less.</summary>
        private static List<CommonTableExpression> CtesOf(TSqlFragment body)
        {
            var finder = new CteFinder();
            body.Accept(finder);
            return finder.Found;
        }
    }

    private sealed class CteFinder : TSqlFragmentVisitor
    {
        public List<CommonTableExpression> Found { get; } = [];

        public override void Visit(CommonTableExpression node) => Found.Add(node);
    }

    /// <summary>Reads one expression, query or body, keeping the first thing in it that may lose a row.</summary>
    /// <param name="modules">The source's views and functions.</param>
    /// <param name="names">The names in force, for a statement's CTEs.</param>
    /// <param name="ctes">A module's own CTEs.</param>
    private sealed class Reader(Modules modules, NameEnvironment names, IReadOnlyList<CommonTableExpression> ctes) : TSqlFragmentVisitor
    {
        private readonly HashSet<QueryExpression> reading = new(ReferenceEqualityComparer.Instance);

        public TSqlFragment? Found { get; private set; }

        // A FOR JSON or FOR XML subquery is NULL over no row, and the row that reads it stays (observed: A_for_json_or_for_xml_subquery_of_a_lost_row_is_null).
        // So is one the server knows may give no row, whatever inside it is lost (A_subquery_that_reads_a_table_keeps_the_row_that_reads_it).
        public override void ExplicitVisit(ScalarSubquery node)
        {
            if (Found is null && ForClauses.Of(node.QueryExpression) is null && !IsGrounded(node.QueryExpression) && Loses(node.QueryExpression))
                Found = node;
        }

        // EXISTS keeps its row whatever its subquery loses (observed: Exists_keeps_the_row_whatever_its_subquery_loses).
        public override void ExplicitVisit(ExistsPredicate node)
        {
        }

        // A CTE is read where a query names it.
        public override void ExplicitVisit(WithCtesAndXmlNamespaces node)
        {
        }

        public override void ExplicitVisit(QuerySpecification node) => Read(node, aggregates: Aggregates(node));

        public override void ExplicitVisit(UnpivotedTableReference node)
        {
            if (IsGrounded(node.TableReference))
                base.ExplicitVisit(node);
            else
                Found ??= node;
        }

        public override void Visit(NamedTableReference node)
        {
            if (Ctes(node.SchemaObject) is { Count: > 0 } may ? may.Any(Loses) : modules.Loses(node.SchemaObject.BaseIdentifier.Value))
                Found ??= node;
        }

        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            if (modules.Loses(node.SchemaObject.BaseIdentifier.Value))
                Found ??= node;
        }

        // The server inlines a scalar function's body into the query that calls it, from compatibility level 150.
        public override void Visit(FunctionCall call)
        {
            if (call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [.., var schema] }
                && modules.Loses(new ObjectName(schema.Value, call.FunctionName.Value).Name))
            {
                Found ??= call;
            }
        }

        /// <summary>Reads a query's own parts, but for an aggregate query's FROM and WHERE, whose rows it doesn't need.</summary>
        public void Read(QuerySpecification query, bool aggregates)
        {
            if (!aggregates)
            {
                base.ExplicitVisit(query);
                return;
            }

            foreach (var element in query.SelectElements)
                element.Accept(this);
            query.TopRowFilter?.Accept(this);
            query.HavingClause?.Accept(this);
            query.OrderByClause?.Accept(this);
            query.OffsetClause?.Accept(this);
        }

        /// <summary>
        /// Whether a query surely reads a table's rows, or none, so that the server knows it may give no row: an inner or cross join with a table, a
        /// temporary table or a table variable, not aggregated into one row.
        /// </summary>
        public bool IsGrounded(QueryExpression query) => query switch
        {
            QueryParenthesisExpression parenthesis => IsGrounded(parenthesis.QueryExpression),
            BinaryQueryExpression { BinaryQueryExpressionType: BinaryQueryExpressionType.Union } union => IsGrounded(union.FirstQueryExpression) && IsGrounded(union.SecondQueryExpression),
            BinaryQueryExpression binary => IsGrounded(binary.FirstQueryExpression),
            QuerySpecification specification => (specification.GroupByClause is { } grouping ? OnlyColumns(grouping) : !MayAggregate(specification))
                && specification.FromClause is { } from && from.TableReferences.Any(IsGrounded),
            _ => false,
        };

        // ROLLUP, CUBE and GROUPING SETS may add a group over no rows, and GROUP BY ALL keeps those a filter empties.
        private static bool OnlyColumns(GroupByClause grouping) =>
            !grouping.All && grouping.GroupByOption == GroupByOption.None && grouping.GroupingSpecifications.All(g => g is ExpressionGroupingSpecification);

        private bool IsGrounded(TableReference reference) => reference switch
        {
            VariableTableReference => true,
            NamedTableReference named when Binder.Temporary(named.SchemaObject) is not null => true,
            NamedTableReference named => Ctes(named.SchemaObject) is { Count: > 0 } may ? may.All(IsGroundedOnce) : modules.IsGrounded(named.SchemaObject),
            SchemaObjectFunctionTableReference call => modules.IsGrounded(call.SchemaObject),
            QueryDerivedTable derived => IsGrounded(derived.QueryExpression),
            JoinParenthesisTableReference parenthesis => IsGrounded(parenthesis.Join),
            PivotedTableReference pivoted => IsGrounded(pivoted.TableReference),
            UnpivotedTableReference unpivoted => IsGrounded(unpivoted.TableReference),
            UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.OuterApply } apply => IsGrounded(apply.FirstTableReference),
            UnqualifiedJoin join => IsGrounded(join.FirstTableReference) || IsGrounded(join.SecondTableReference),
            QualifiedJoin { QualifiedJoinType: QualifiedJoinType.Inner } join => IsGrounded(join.FirstTableReference) || IsGrounded(join.SecondTableReference),
            QualifiedJoin { QualifiedJoinType: QualifiedJoinType.LeftOuter } join => IsGrounded(join.FirstTableReference),
            QualifiedJoin { QualifiedJoinType: QualifiedJoinType.RightOuter } join => IsGrounded(join.SecondTableReference),
            QualifiedJoin join => IsGrounded(join.FirstTableReference) && IsGrounded(join.SecondTableReference),
            _ => false,
        };

        private bool Loses(QueryExpression query)
        {
            // A recursive CTE reads itself: what it loses is found in the rest of it.
            if (!reading.Add(query))
                return false;
            var reader = new Reader(modules, names, ctes);
            reader.reading.UnionWith(reading);
            query.Accept(reader);
            reading.Remove(query);
            return reader.Found is not null;
        }

        private bool IsGroundedOnce(QueryExpression query)
        {
            if (!reading.Add(query))
                return false;
            var grounded = IsGrounded(query);
            reading.Remove(query);
            return grounded;
        }

        /// <summary>The queries of the CTEs a name in FROM may mean; none when it surely means none.</summary>
        private List<QueryExpression> Ctes(SchemaObjectName name)
        {
            if (name.SchemaIdentifier is not null || name.DatabaseIdentifier is not null)
                return [];
            var written = name.BaseIdentifier.Value;
            var own = ctes.Where(c => modules.Model.Names.May(c.ExpressionName.Value, written)).Select(c => c.QueryExpression);
            var inForce = names.Find(written, modules.Model.Names) is CommonTable sure ? [sure] : names.MayBeCtes(written, modules.Model.Names);
            return [.. own, .. inForce.Select(c => c.Definition.QueryExpression)];
        }

        /// <summary>
        /// Whether a query is surely an aggregate query without <c>GROUP BY</c> or <c>HAVING</c>: <c>COUNT(*)</c>, or an aggregate whose every column is
        /// surely the query's own, as an aggregate of an enclosing query's columns alone is that query's.
        /// </summary>
        private bool Aggregates(QuerySpecification query)
        {
            if (query.GroupByClause is not null || query.HavingClause is not null)
                return false;
            var finder = new CallFinder();
            foreach (var element in query.SelectElements)
                element.Accept(finder);
            return finder.Found.Where(IsAggregate).Any(call =>
            {
                if (call.Parameters is [ColumnReferenceExpression { ColumnType: ColumnType.Wildcard }])
                    return true;
                var columns = new ColumnFinder();
                foreach (var value in call.Parameters)
                    value.Accept(columns);
                return columns.Found.Count > 0 && columns.Found.All(c => IsOwn(c, query));
            });
        }

        /// <summary>Whether a query without <c>GROUP BY</c> may be one of aggregates, a CLR one among them, and so one row.</summary>
        private bool MayAggregate(QuerySpecification query)
        {
            var finder = new CallFinder();
            foreach (var element in query.SelectElements)
                element.Accept(finder);
            query.OrderByClause?.Accept(finder);
            return query.HavingClause is not null || finder.Found.Any(c => IsAggregate(c) || (c.CallTarget is not null && !IsScalar(c)));
        }

        private bool IsScalar(FunctionCall call) =>
            call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [var schema] }
            && modules.Model.FindFunction(new ObjectName(schema.Value, call.FunctionName.Value)) is ScalarFunction;

        private static bool IsAggregate(FunctionCall call) =>
            call is { CallTarget: null, OverClause: null, WithinGroupClause: not { HasGraphPath: true } }
            && BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is not null;

        private bool IsOwn(ColumnReferenceExpression column, QuerySpecification query)
        {
            if (column.MultiPartIdentifier is not { Identifiers: { Count: 1 or 2 } parts })
                return false;
            var sources = (query.FromClause?.TableReferences ?? []).SelectMany(Sources);
            return parts is [var alias, _]
                ? sources.Any(s => AliasOf(s) is { } exposed && Same(exposed, alias))
                : sources.Any(s => ColumnsOf(s).Any(c => Same(c, parts[0])));
        }

        private bool Same(Identifier one, Identifier other) => modules.Model.Names.Compare(one.Value, other.Value) == NameMatch.Same;

        private static IEnumerable<TableReference> Sources(TableReference reference) => reference switch
        {
            JoinTableReference join => Sources(join.FirstTableReference).Concat(Sources(join.SecondTableReference)),
            JoinParenthesisTableReference parenthesis => Sources(parenthesis.Join),
            _ => [reference],
        };

        private static Identifier? AliasOf(TableReference source) => source switch
        {
            TableReferenceWithAlias { Alias: { } alias } => alias,
            NamedTableReference named => named.SchemaObject.BaseIdentifier,
            _ => null,
        };

        /// <summary>The columns a source writes the names of, some of those it has.</summary>
        private static IEnumerable<Identifier> ColumnsOf(TableReference source) => source switch
        {
            UnpivotedTableReference unpivoted => [unpivoted.ValueColumn, unpivoted.PivotColumn],
            TableReferenceWithAliasAndColumns { Columns: { Count: > 0 } columns } => columns,
            QueryDerivedTable { QueryExpression: QuerySpecification query } => query.SelectElements.OfType<SelectScalarExpression>()
                .Select(e => e.ColumnName?.Identifier ?? (e.Expression as ColumnReferenceExpression)?.MultiPartIdentifier?.Identifiers[^1]).OfType<Identifier>(),
            _ => [],
        };
    }

    /// <summary>The calls in an expression, not inside a subquery.</summary>
    private sealed class CallFinder : TSqlFragmentVisitor
    {
        public List<FunctionCall> Found { get; } = [];

        public override void ExplicitVisit(ScalarSubquery node)
        {
        }

        public override void Visit(FunctionCall node) => Found.Add(node);
    }

    private sealed class ColumnFinder : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Found { get; } = [];

        public override void Visit(ColumnReferenceExpression node) => Found.Add(node);
    }
}

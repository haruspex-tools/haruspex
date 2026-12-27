using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The keys a query's rows have, which what reads it by a name can fix: for the warning HAR2111 alone (SeveralObjects), so no claim rests on them.
internal sealed partial class Cardinality
{
    /// <summary>
    /// The keys of the rows <paramref name="query"/> returns, were every row it reads committed: sets of its columns that no two of its rows share. There are two kinds:
    /// <list type="bullet">
    /// <item>the columns of a plain <c>GROUP BY</c>, each selected unchanged, since each group is one row;</item>
    /// <item>a key of one source, each column selected unchanged, where one row of that source leaves one row at most of every other, as a lookup by
    /// key does. Two rows that shared the key would be of one row of the source, and that has one match (observed: A_key_passes_out_of_a_name_with_the_rows_it_keeps_apart).</item>
    /// </list>
    /// <para>A source that an outer join may leave out gives none, since each row it is left out of has NULL in every column of it. Nor does one that an <c>APPLY</c> reads,
    /// whose key holds among the rows for one outer row only, nor one read <c>FOR SYSTEM_TIME</c>, whose history repeats each key. <c>TOP</c>, <c>DISTINCT</c> and <c>WHERE</c> only drop rows.</para>
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="columns">Its columns, as read.</param>
    /// <param name="scope">Its scope.</param>
    public EquatableArray<RelationKey> KeysOut(QuerySpecification query, IReadOnlyList<RowColumn> columns, ReadScope scope)
    {
        if (Typer.SuperAggregate(query))
            return [];
        if (query.GroupByClause is { } group)
        {
            var grouped = group.GroupingSpecifications.Select(s => s is ExpressionGroupingSpecification { Expression: var by } && Binder.Reference(by) is { } column ? binder.Resolve(column, scope.Bound) : null).ToList();
            return grouped.Count > 0 && Selected(grouped, columns, scope) is { } key ? [key] : [];
        }

        var keys = new List<RelationKey>();
        foreach (var source in scope.Bound.Sources.Where(s => s.Optional is null && !s.History && !IsApplied(s, query)))
        {
            var found = KeysOf(source, scope).Select(k => Selected(k, columns, scope)).OfType<RelationKey>().ToList();
            if (found.Count > 0 && Fixed(query, scope, readUncommitted: false, CountedAs.Committed, alone: false, given: source)?.Count == scope.Bound.Sources.Count)
                keys.AddRange(found);
        }

        return [.. keys.Distinct()];
    }

    /// <summary>Each key of a source as the columns it is, a table's enforced ones and a relation's own.</summary>
    private static IEnumerable<IReadOnlyList<Resolution?>> KeysOf(BoundSource source, ReadScope scope) => source.Target switch
    {
        TableTarget { Table: var table } => SchemaRules.EnforcedKeys(table)
            .Select(k => k.Columns.Select(c => table.Column(c) is { } column ? (Resolution?)new TableColumn(source, table, column) : null).ToList()),
        RelationTarget { Relation: var relation } when scope.Of(source) is { Why: null } values => CommittedKeys(values)
            .Select(k => k.Ordinals.Select(o => (Resolution?)new RelationColumn(source, relation, o)).ToList()),
        _ => [],
    };

    /// <summary>The keys of a relation for a count of its rows as committed: those that pass out of its query, and those a view has with no scan to take them away.</summary>
    private static IEnumerable<RelationKey> CommittedKeys(LocalRelationValues values) => values.CommittedKeys.Concat(values.SoughtKeys).Distinct();

    /// <summary>The key of the query's own columns that <paramref name="key"/> is, or null when one of its columns isn't selected unchanged, or is of a type not known.</summary>
    private RelationKey? Selected(IReadOnlyList<Resolution?> key, IReadOnlyList<RowColumn> columns, ReadScope scope)
    {
        var ordinals = new List<int>();
        var types = new List<BuiltInType>();
        foreach (var column in key)
        {
            var ordinal = columns.ToList().FindIndex(c => IsSame(c.Bare, column));
            if (ordinal < 0 || TypeOf(column) is not { } type)
                return null;
            ordinals.Add(ordinal);
            types.Add(type);
        }

        return new RelationKey([.. ordinals], [.. types]);

        BuiltInType? TypeOf(Resolution? column) => column switch
        {
            TableColumn table => SchemaRules.ResolveType(model, table.Column.Type)?.Type,
            RelationColumn relation when scope.Of(relation.Source).Values is { } values => (values[relation.Ordinal].Shape as ScalarShape)?.BuiltIn?.Type,
            _ => null,
        };

        static bool IsSame(Resolution? a, Resolution? b) => (a, b) switch
        {
            (TableColumn x, TableColumn y) => ReferenceEquals(x.Source, y.Source) && NameComparison.Folds(x.Column.Name, y.Column.Name),
            (RelationColumn x, RelationColumn y) => ReferenceEquals(x.Source, y.Source) && x.Ordinal == y.Ordinal,
            _ => false,
        };
    }

    /// <summary>
    /// The sources that <paramref name="source"/>, on the right side of an <c>APPLY</c>, may be read from: those to its left whose columns that side names. Until each of them is one row, one row
    /// of it is one for each of theirs, whether its key or its own query makes it one, and fixes nothing (observed: A_key_or_a_row_that_an_apply_reads_is_one_for_each_outer_row_only).
    /// A name that the outer query can't tell counts as every one, and a side that names none is the same rows for each.
    /// </summary>
    private List<BoundSource> ReadBy(BoundSource source, QuerySpecification query, ReadScope scope)
    {
        var read = new List<BoundSource>();
        foreach (var reference in query.FromClause?.TableReferences ?? [])
            Within(reference);
        return read;

        void Within(TableReference reference)
        {
            switch (reference)
            {
                case JoinTableReference join:
                    if (join is UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply }
                        && Typer.Sources(join.SecondTableReference, scope).Contains(source))
                    {
                        read.AddRange(Named(join.SecondTableReference, Typer.Sources(join.FirstTableReference, scope)));
                    }

                    Within(join.FirstTableReference);
                    Within(join.SecondTableReference);
                    break;
                case JoinParenthesisTableReference parenthesis:
                    Within(parenthesis.Join);
                    break;
            }
        }

        IEnumerable<BoundSource> Named(TableReference side, HashSet<BoundSource> left)
        {
            var names = new OuterNames();
            side.Accept(names);
            if (names.MayBeAny)
                return left;
            var named = new HashSet<BoundSource>(ReferenceEqualityComparer.Instance);
            foreach (var column in names.Columns)
            {
                switch (binder.Resolve(column, scope.Bound))
                {
                    case TableColumn table:
                        named.Add(table.Source);
                        break;
                    case RelationColumn relation:
                        named.Add(relation.Source);
                        break;

                    // No source of the outer query has it, so it is one of the side's own.
                    case MissingColumn { Owner: null }:
                        break;
                    default:
                        return left;
                }
            }

            named.IntersectWith(left);
            return named;
        }
    }

    /// <summary>
    /// The columns a query names, wherever the parser puts the name: a method's is its call target, and that of XML's <c>nodes()</c> is part of the
    /// name of a function (observed: A_row_that_an_apply_reads_by_a_method_of_the_outer_row_is_one_for_each).
    /// </summary>
    private sealed class OuterNames : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Columns { get; } = [];

        /// <summary>Whether it may name a column that isn't listed here: by a star, or by <c>sql:column()</c>, inside the text of an XQuery.</summary>
        public bool MayBeAny { get; private set; }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType != ColumnType.Wildcard)
                Columns.Add(node);
        }

        // The one part of dbo.f() is a schema, which no source has as a column.
        public override void Visit(MultiPartIdentifierCallTarget node)
        {
            if (Typer.AsColumn(node.MultiPartIdentifier) is { } target)
                Columns.Add(target);
        }

        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            if (XmlNodesCall.TargetOf(node) is { } target)
                Columns.Add(target);
        }

        public override void Visit(SelectStarExpression node) => MayBeAny |= node.Qualifier is not null;

        // Any prefix can be bound to the namespace of sql:column(), or none (declare default function namespace), so only the function's own name is
        // looked for. An element of that name costs a warning at most.
        public override void Visit(StringLiteral node) => MayBeAny |= node.Value.Contains("column", StringComparison.Ordinal);
    }
}

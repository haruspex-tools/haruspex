using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

// What a value of a MERGE may read: an INSERT's the source alone, since no row of the target matched, and a NOT MATCHED BY SOURCE action's the target alone.
// Observed: MergeReadObservationTests; decision 0304.
public sealed partial class Binder
{
    /// <summary>The scope what a <c>WHEN</c> of a MERGE writes is read in: both its tables', or the one that has a row there.</summary>
    /// <param name="merge">The merge.</param>
    /// <param name="when">When the action runs.</param>
    /// <param name="names">The names in force, its WITH's included.</param>
    public QueryScope MergeScope(MergeSpecification merge, MergeCondition when, NameEnvironment names)
    {
        var whole = BindMerge(merge, names).Scope;
        var (seen, hidden) = Sides(whole, merge, when);
        return hidden.Count == 0 ? whole : new QueryScope(null, seen, whole.Names);
    }

    /// <summary>
    /// The first column in <paramref name="read"/> that is surely named by the table of a MERGE that has no row there, which the server refuses (4104), and whether it may refuse
    /// another name there, by that or by another error (207, 107), before it. Nothing is surely so where a table that is read may have a column of that name, whose property the
    /// name then is (<c>q.STSrid</c>), or where the collation leaves a name in doubt.
    /// </summary>
    /// <param name="merge">The merge.</param>
    /// <param name="when">When what is read is.</param>
    /// <param name="read">A value, or a condition.</param>
    /// <param name="names">The names in force, its WITH's included.</param>
    public (ColumnReferenceExpression? Hidden, bool InDoubt) HiddenIn(MergeSpecification merge, MergeCondition when, TSqlFragment read, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(read);
        var whole = BindMerge(merge, names).Scope;
        var (seen, hidden) = Sides(whole, merge, when);
        if (hidden.Count == 0 || !ModuleRefusal.ObservedAt(Model.CompatibilityLevel))
            return (null, false);
        var found = new NamesRead();
        read.Accept(found);

        // Every table a subquery in it reads, whichever of the names is in that subquery, so that less is claimed.
        seen = [.. seen, .. found.Queries.Select(q => Bind(q, whole, names)).OfType<BoundSpecification>().SelectMany(q => q.Scope.Sources)];
        var history = new History();
        merge.Accept(history);

        ColumnReferenceExpression? first = null;
        var inDoubt = history.IsRead || found.Others.Any(o => o.Any(p => MayBeNamed(hidden, p.Value)));
        foreach (var column in found.Columns)
        {
            if (column.ColumnType != ColumnType.Regular || column.MultiPartIdentifier?.Identifiers is not { Count: > 0 } parts)
            {
                inDoubt |= column.ColumnType != ColumnType.Wildcard;
            }
            else if (parts is [var alone])
            {
                inDoubt |= hidden.Any(s => MayHave(s, alone.Value)) && !seen.Any(s => Match(s, alone.Value) == NameMatch.Same);
            }
            else if (MayBeNamed(hidden, parts[^2].Value))
            {
                var isSure = parts.Count < 4 && hidden.Any(s => s.Alias is { } alias && Model.Names.Compare(alias, parts[^2].Value) == NameMatch.Same)
                    && !parts.Take(parts.Count - 1).Any(p => MayBeNamed(seen, p.Value) || seen.Any(s => MayHave(s, p.Value)));
                if (isSure)
                    first ??= column;

                // By the name of a table that is read too, it is that one's.
                else
                    inDoubt |= !IsNamed(parts[^2].Value);
            }
            else
            {
                // By a name no table there has (4104), or a property of a column.
                inDoubt |= !parts.Take(parts.Count - 1).Any(p => IsNamed(p.Value));
            }
        }

        return (first, inDoubt);

        bool IsNamed(string name) => seen.Any(s => s.Alias is { } alias && Model.Names.Compare(alias, name) == NameMatch.Same);
        bool MayHave(BoundSource source, string column) => IsUnlisted(source) || Match(source, column) != NameMatch.Different;
        bool MayBeNamed(IEnumerable<BoundSource> sources, string name) => sources.Any(s => s.Alias is { } alias && Model.Names.Compare(alias, name) != NameMatch.Different);
    }

    /// <summary>The sources of a MERGE that a <c>WHEN</c> may read what it writes from, and those it may not.</summary>
    private static (IReadOnlyList<BoundSource> Seen, IReadOnlyList<BoundSource> Hidden) Sides(QueryScope whole, MergeSpecification merge, MergeCondition when)
    {
        var source = whole.SourcesUnder(merge.TableReference);
        List<BoundSource> target = [.. whole.Sources.Where(s => !source.Any(o => ReferenceEquals(o, s)))];
        return when switch
        {
            MergeCondition.NotMatched or MergeCondition.NotMatchedByTarget => (source, target),
            MergeCondition.NotMatchedBySource => (target, source),
            _ => (whole.Sources, []),
        };
    }

    /// <summary>The names a value reads columns by, and the queries in it.</summary>
    private sealed class NamesRead : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Columns { get; } = [];

        public List<QuerySpecification> Queries { get; } = [];

        /// <summary>The names of what isn't a column by itself: a method's column or schema (<c>q.g.STAsText()</c>), and a star's source.</summary>
        public List<IList<Identifier>> Others { get; } = [];

        public override void Visit(ColumnReferenceExpression node) => Columns.Add(node);

        public override void Visit(QuerySpecification node) => Queries.Add(node);

        public override void Visit(MultiPartIdentifierCallTarget node) => Others.Add(node.MultiPartIdentifier.Identifiers);

        public override void Visit(SelectStarExpression node)
        {
            if (node.Qualifier is { } qualifier)
                Others.Add(qualifier.Identifiers);
        }
    }

    /// <summary>Whether a table is read <c>FOR SYSTEM_TIME</c>, which the server refuses before any name where it has no history (13544).</summary>
    private sealed class History : TSqlFragmentVisitor
    {
        public bool IsRead { get; private set; }

        public override void Visit(TemporalClause node) => IsRead = true;
    }
}

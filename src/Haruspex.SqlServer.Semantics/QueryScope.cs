using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The scope of one query: the sources its FROM binds, in order, the enclosing query's scope beyond them (a correlated
/// subquery reads it), and the names in force. Immutable, and made only by the <see cref="Binder"/>: a compiler's symbol
/// table for one block, chained to its parent's.
/// </summary>
public sealed class QueryScope
{
    internal QueryScope(QueryScope? parent, IReadOnlyList<BoundSource> sources, NameEnvironment names)
    {
        Parent = parent;
        Sources = sources;
        Names = names;
    }

    /// <summary>The enclosing query's scope, or null for an outermost query.</summary>
    public QueryScope? Parent { get; }

    /// <summary>The sources, in the order they are written.</summary>
    public IReadOnlyList<BoundSource> Sources { get; }

    /// <summary>The relations the body has defined that names here may mean: its CTEs in scope, table variables, temporary tables.</summary>
    public NameEnvironment Names { get; }

    /// <summary>
    /// A scope with no sources of its own inside <paramref name="outer"/>, for what is read outside any FROM: <c>SET @v = …</c>,
    /// a <c>VALUES</c> row, a function's arguments.
    /// </summary>
    /// <param name="outer">The scope it reads beyond itself, or null.</param>
    /// <param name="names">The names in force, when it has no outer scope to take them from.</param>
    public static QueryScope Empty(QueryScope? outer, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return new(outer, [], outer?.Names ?? names);
    }

    /// <summary>
    /// The scope a computed column's expression is read in: the one row of its own table, read by <paramref name="row"/>, and
    /// nothing beyond it. Its expression names only that table's columns, unqualified, and reads no subquery (SQL Server refuses
    /// both, 1759 and 1046), so this is all a name in it can mean.
    /// </summary>
    /// <param name="row">The source that reads the table's row.</param>
    /// <param name="names">The names in force where the column is read.</param>
    public static QueryScope OfRow(BoundSource row, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(names);
        return new(null, [row], names);
    }

    /// <summary>Whether each of the sources has a name, and no two may have one between them (1011, 1012, 1013).</summary>
    /// <param name="names">How the database compares names.</param>
    public bool SourcesDiffer(NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return Sources.All(s => !string.IsNullOrEmpty(s.Alias)) && names.AllDiffer([.. Sources.Select(s => s.Alias).OfType<string>()]);
    }

    /// <summary>This scope as a join's <c>ON</c> reads it: with the sources of that join alone, since one further on isn't there yet (4104).</summary>
    /// <param name="join">A join of this scope's FROM.</param>
    public QueryScope Under(TableReference join) => new(Parent, SourcesUnder(join), Names);

    /// <summary>This scope, or one inside another, with <paramref name="joined"/> in place of <paramref name="from"/> where that is this one or around it.</summary>
    /// <param name="from">The scope of a FROM.</param>
    /// <param name="joined">That scope as one of its joins reads it (<see cref="Under"/>).</param>
    public QueryScope With(QueryScope from, QueryScope joined) => ReferenceEquals(this, from) ? joined
        : Parent?.With(from, joined) is { } parent && !ReferenceEquals(parent, Parent) ? new(parent, Sources, Names) : this;

    /// <summary>The sources of this scope that a table reference binds: those of every table source in it, through its joins.</summary>
    /// <param name="reference">A table reference of this scope's FROM, or one inside it.</param>
    public IReadOnlyList<BoundSource> SourcesUnder(TableReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var leaves = new HashSet<TableReference>(ReferenceEqualityComparer.Instance);
        Collect(reference);
        return [.. Sources.Where(s => leaves.Contains(s.Syntax))];

        void Collect(TableReference r)
        {
            switch (r)
            {
                case JoinTableReference join:
                    Collect(join.FirstTableReference);
                    Collect(join.SecondTableReference);
                    break;
                case JoinParenthesisTableReference parenthesis:
                    Collect(parenthesis.Join);
                    break;
                default:
                    foreach (var inside in DmlTarget.NamedInside(r))
                        Collect(inside);
                    leaves.Add(r);
                    break;
            }
        }
    }
}

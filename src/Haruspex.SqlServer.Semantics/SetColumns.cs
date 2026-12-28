using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which column each clause of an <c>UPDATE</c>'s or a <c>MERGE</c>'s <c>SET</c> sets. A name of two parts, <c>g.STSrid</c>, is a column of the source its first part
/// names, or else a property of the column that part names, a CLR type's such as <c>geometry</c>'s. Where that part names both the target and one of its columns, it is the
/// target's column if there is one of the last part's name, and the server refuses it only where the column has such a property too (326). A method that changes its column, <c>.WRITE</c> or <c>.modify</c>, sets
/// that column (observed: <c>SetColumnObservationTests</c>).
/// </summary>
/// <param name="target">The name the target is known by, or null where that isn't sure.</param>
/// <param name="sources">The names the statement's sources are known by, the target's among them.</param>
/// <param name="columns">The target's columns, each with its type where that is known, or null where they aren't known.</param>
/// <param name="names">How names are compared.</param>
public sealed class SetColumns(string? target, IReadOnlyCollection<string> sources, IReadOnlyCollection<(string Name, ScalarType? Type)>? columns, NameComparison names)
{
    /// <summary>The columns an <c>UPDATE</c> sets.</summary>
    /// <param name="update">The <c>UPDATE</c>.</param>
    /// <param name="columns">The target's columns, each with its type where that is known, or null where they aren't known.</param>
    /// <param name="names">How names are compared.</param>
    public static SetColumns Of(UpdateSpecification update, IReadOnlyCollection<(string Name, ScalarType? Type)>? columns, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(update);
        return new(DmlTarget.KnownAs(update, names), Named([update.Target, .. update.FromClause?.TableReferences ?? []]), columns, names);
    }

    /// <summary>The columns a <c>MERGE</c>'s <c>UPDATE</c> sets.</summary>
    /// <param name="merge">The <c>MERGE</c>.</param>
    /// <param name="columns">The target's columns, each with its type where that is known, or null where they aren't known.</param>
    /// <param name="names">How names are compared.</param>
    public static SetColumns Of(MergeSpecification merge, IReadOnlyCollection<(string Name, ScalarType? Type)>? columns, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(merge);
        return new(DmlTarget.KnownAs(merge, names), merge.TableAlias is { Value: var alias } ? [alias, .. Named([merge.TableReference])] : Named([merge.Target, merge.TableReference]), columns, names);
    }

    private static List<string> Named(IEnumerable<TableReference> references) => [.. DmlTarget.Sources(references).Select(DmlTarget.Alias).OfType<string>()];

    /// <summary>
    /// The name of the column a clause sets, or null where that can't be said: a graph table's pseudo column, which has no name, or a name the server refuses for another
    /// reason, or may. A first part that names another source and a column may be refused, one that names the target and a column with such a property is (326), and one that names neither is (4104). So is a property or a method the
    /// column's type hasn't, or that can't be set (4104, 227, 258, 6592, 6595), or that is given another number of arguments (313); one of a type that isn't known may be.
    /// </summary>
    /// <param name="clause">The clause, which sets a column.</param>
    public string? Column(SetClause clause) => clause switch
    {
        AssignmentSetClause { Column: { } column } set when Binder.IsNamed(column) => Assigned(column.MultiPartIdentifier.Identifiers, besideAVariable: set.Variable is not null),
        FunctionCallSetClause { MutatorFunction: { CallTarget: MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [var changed] } } method } when TypeMethods.Changes(method, TypeOf(changed.Value)) => changed.Value,
        _ => null,
    };

    // A variable set beside a property is refused for that (107).
    private string? Assigned(IList<Identifier> parts, bool besideAVariable)
    {
        if (parts is [var one])
            return one.Value;
        var (first, last) = (parts[^2].Value, parts[^1].Value);
        if (sources.Any(s => names.Compare(s, first) != NameMatch.Different))
        {
            // Where the columns aren't known, the target may have one of another source's name, whose property this is.
            var isTarget = target is not null && names.Compare(target, first) == NameMatch.Same;
            if (columns is null)
                return isTarget ? last : null;
            if (!columns.Any(c => names.Compare(c.Name, first) != NameMatch.Different))
                return last;
            return isTarget && columns.Any(c => names.Compare(c.Name, last) == NameMatch.Same)
                && TypeOf(first) is { } type && !IsSettable(last, type) ? last : null;
        }

        return parts.Count == 2 && !besideAVariable && IsSettable(last, TypeOf(first)) ? first : null;
    }

    private ScalarType? TypeOf(string column) => columns?.FirstOrDefault(c => names.Compare(c.Name, column) == NameMatch.Same).Type;

    // The one property of a system type that can be set. A CLR type's names are compared as written.
    private static bool IsSettable(string property, ScalarType? type) => property == "STSrid" && type is { Type: var clr } && clr.IsAnyOf(BuiltInType.Geometry, BuiltInType.Geography);

    /// <summary>
    /// The column whose property a <c>SET</c> may set by the name <paramref name="column"/>: its first part, where it has two and the table written has a column of that name.
    /// Null for any other name, which is a column's: where the first part is the target's own name too, the last names its column, if it has one.
    /// </summary>
    /// <param name="column">The name a clause sets.</param>
    /// <param name="target">The name the target is known by (<see cref="DmlTarget.KnownAs(DataModificationSpecification, NameComparison)"/>); where that isn't sure, null, a name of its columns is taken for one.</param>
    /// <param name="columns">The columns of the table written.</param>
    /// <param name="names">How names are compared.</param>
    public static Identifier? OfProperty(ColumnReferenceExpression column, string? target, IReadOnlyCollection<string> columns, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(columns);
        if (column.MultiPartIdentifier?.Identifiers is not [var first, var last] || !Has(first))
            return null;
        return (target is null || names.Compare(target, first.Value) != NameMatch.Different) && Has(last) ? null : first;

        bool Has(Identifier name) => columns.Any(c => names.Compare(c, name.Value) != NameMatch.Different);
    }
}

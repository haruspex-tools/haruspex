using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because it compares values of a type that can't be compared, <c>xml</c> among them, without an
/// operator: a <c>DISTINCT</c>, an <c>ORDER BY</c>, a <c>GROUP BY</c>, a <c>PARTITION BY</c>, and every set operation but <c>UNION ALL</c>
/// (docs/decisions/0235). Nothing is said of a column whose type isn't known.
/// </summary>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="model">The project's, for how names compare.</param>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
internal sealed class ComparedRefusals(OperandTypes types, Binder binder, DatabaseModel model, int? level) : ICreateCheck
{
    /// <summary>
    /// The types, the error where values are sorted, grouped or partitioned by, and a type to convert to; a <c>DISTINCT</c> and a set operation have
    /// one error for all (each in every place observed: <c>ComparedTypeObservationTests</c>).
    /// </summary>
    private static readonly (BuiltInType Type, string Error, string Compared)[] Incomparable =
    [
        (BuiltInType.Xml, "305", "nvarchar(max)"),
        (BuiltInType.Json, "13636", "nvarchar(max)"),
        (BuiltInType.Vector, "42213", "nvarchar(max)"),
        (BuiltInType.Text, "306", "varchar(max)"),
        (BuiltInType.NText, "306", "nvarchar(max)"),
        (BuiltInType.Image, "306", "varbinary(max)"),
        (BuiltInType.Geography, "249", "varbinary(max)"),
        (BuiltInType.Geometry, "249", "varbinary(max)"),
    ];

    private readonly bool observed = ModuleRefusal.ObservedAt(level);
    private readonly Dictionary<QueryScope, QuerySpecification> queries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundQuery, SeenTypes[]?> seen = new(ReferenceEqualityComparer.Instance);

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        switch (node)
        {
            case ExpressionGroupingSpecification grouped:
                Compares("GROUP BY", grouped.Expression, scope.TypeOf(grouped.Expression), grouped, found, ClauseRefusals.After(grouped));
                break;

            // A window's come after the call's own arguments.
            case FunctionCall call:
                Window(call.OverClause, scope, call, found);
                foreach (var element in SortedInside(call))
                {
                    // A percentile refuses a constant that is no number for its type (402, ArgumentRefusals).
                    if ((SortsAny(call) || SortConstant.Of(element.Expression) is { Position: not null } || element.Expression is NullLiteral || WorkedConstant.Of(element.Expression, scope.TypeOf) is not null)
                        && TakesItsPercentile(call, scope))
                    {
                        Constant(element.Expression, "order by a column", scope, call, found);
                    }

                    if (SortsAny(call))
                        Compares("ORDER BY", element.Expression, scope.TypeOf(element.Expression), call, found);
                }

                break;
            case NextValueForExpression next:
                Window(next.OverClause, scope, next, found);
                break;
        }
    }

    /// <summary>What a call sorts its values by, <c>WITHIN GROUP</c> or in a JSON aggregate; nothing where the level may not have the function.</summary>
    private IList<ExpressionWithSortOrder> SortedInside(FunctionCall call) =>
        Typer.TypingOf(call) is { } typing && (typing.Needs is null || level >= typing.Needs.Level)
            ? call.WithinGroupClause?.OrderByClause?.OrderByElements ?? call.JsonOrderByClause?.OrderByElements ?? []
            : [];

    /// <summary>Whether a call compares what it sorts by whatever its type: it isn't a percentile that refuses anything but a number first (402, <see cref="ArgumentRefusals"/>).</summary>
    private static bool SortsAny(FunctionCall call) =>
        Typer.TypingOf(call)?.Function is { } function
        && function != WindowFunctions.PercentileCont && function != AggregateFunctions.ApproxPercentileCont && function != AggregateFunctions.ApproxPercentileDisc;

    /// <summary>
    /// Whether a call is no percentile, or one whose first argument is of a type the server takes there. It refuses that argument (402, 8117) before a constant the percentile
    /// sorts by (observed: <c>ArgumentTypeGridTests</c>).
    /// </summary>
    private static bool TakesItsPercentile(FunctionCall call, CreateScope scope) =>
        Typer.TypingOf(call)?.Function is not { } function
        || ArgumentTypes.For(function, distinct: false, 2) is not { LastIsColumn: true } row
        || (call.Parameters is [var percentile] && scope.TypeOf(percentile) is { } given && row.Of(0, given.Type) is (true, null));

    /// <summary>
    /// What a query's own <c>ORDER BY</c> and <c>DISTINCT</c> compare: the first where it stands, the second after the whole query.
    /// </summary>
    /// <param name="query">The query, whose contents haven't been checked yet, so that its named windows are known to them.</param>
    /// <param name="exists">
    /// Whether it is all an <c>EXISTS</c> has. A star of its own then counts for nothing under <c>DISTINCT</c>, though <c>t.*</c> does.
    /// </param>
    /// <param name="found">What is found.</param>
    public void Query(BoundSpecification query, bool exists, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(found);
        var specification = query.Query;
        queries[query.Scope] = specification;
        foreach (var element in specification.OrderByClause?.OrderByElements ?? [])
            Compares("ORDER BY", element.Expression, Sorted(query, element.Expression), element, found, ClauseRefusals.After(element));

        if (specification.UniqueRowFilter != UniqueRowFilter.Distinct)
            return;
        var listed = exists
            ? [.. specification.SelectElements.Where(e => e is not SelectStarExpression { Qualifier: null }).SelectMany(e => OfElement(query, e))]
            : types.Selected(query, binder);
        Compares("SELECT DISTINCT", listed, "421", specification, specification.StartOffset + specification.FragmentLength, found);
    }

    /// <summary>What a set operation compares, once both of its queries are bound and before their columns are combined.</summary>
    /// <param name="set">The operation.</param>
    /// <param name="chain">The outermost operation of the chain it is combined with, or itself.</param>
    /// <param name="outermost">The operation after whose queries it is compared (<see cref="QueryChain.ComparedTogether"/>), or itself.</param>
    /// <param name="found">What is found.</param>
    public void Operation(BoundSetOperation set, BoundSetOperation chain, BoundSetOperation outermost, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(outermost);
        ArgumentNullException.ThrowIfNull(found);
        var operation = set.Operation;
        if (operation.All || Seen(set) is not { } given)
            return;

        // A column is compared as the type the whole chain's values take. If one of them can't be compared, neither can that type, but for a vector's beside a string, and one beside
        // a hierarchyid, whose type the column takes where it comes first or the other isn't spatial, and to which nothing converts (206). An xml or a json among them stands.
        var all = Seen(chain);
        OperandType? Compared(int column) =>
            given[column].Incomparable is { } type
            && (all is null ? type.Type?.Type != BuiltInType.Vector : !all[column].VectorBesideString && !all[column].TakesHierarchyId) ? type : null;

        // An INTERSECT and an EXCEPT are refused for types that have none in common (206) before what they compare, and a column whose type isn't known may be one of those.
        var known = operation.BinaryQueryExpressionType == BinaryQueryExpressionType.Union || Seen(outermost)?.All(c => !c.HasUnknown) == true;
        Compares(operation.BinaryQueryExpressionType.ToString().ToUpperInvariant(), [.. given.Select((_, i) => Compared(i))], known ? "5335" : "206 or 5335", outermost.Operation, ClauseRefusals.Combined(outermost), found);
    }

    /// <summary>
    /// What is seen in each column of the single queries <paramref name="query"/> is made of; null where one can't be listed or they differ in how many columns they have. An operation's is
    /// made of its two queries', each looked at once, since every operation of a long chain asks for its own, the chain's and the outermost one's.
    /// </summary>
    private SeenTypes[]? Seen(BoundQuery query)
    {
        if (query is BoundParenthesis parenthesis)
            return Seen(parenthesis.Inner);
        if (!seen.TryGetValue(query, out var known))
        {
            seen[query] = known = query is not BoundSetOperation set ? types.Given(query, binder)?.Select(SeenTypes.Of).ToArray()
                : Seen(set.First) is { } first && Seen(set.Second) is { } second && first.Length == second.Length ? [.. first.Zip(second, SeenTypes.And)]
                : null;
        }

        return known;
    }

    /// <summary>What the <c>ORDER BY</c> of a set operation compares, once the columns are combined.</summary>
    /// <param name="set">The operation.</param>
    /// <param name="found">What is found.</param>
    public void Sorted(BoundSetOperation set, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(found);
        var operation = set.Operation;
        if (operation.OrderByClause?.OrderByElements is not { Count: > 0 } elements || BoundQueries.Of(set).First() is not BoundSpecification first || types.Given(set, binder) is not { } together)
            return;
        foreach (var element in elements)
        {
            var by = Bare(element.Expression);
            var column = by is IntegerLiteral position ? Position(position)
                : StatementNames.SelectListColumn(first.Query, by, model.Names).Column is { } only ? first.Query.SelectElements.IndexOf(only) : null;
            Compares("ORDER BY", element.Expression, column is { } i && i >= 0 && i < together.Count ? together[i] : null, element, found, ClauseRefusals.After(element));
        }
    }

    // ---- what is compared --------------------------------------------------------------------------------------------------

    private void Window(OverClause? over, CreateScope scope, TSqlFragment call, List<PlacedRefusal> found)
    {
        if (over is null)
            return;
        var window = NamedWindows.Resolve(queries.GetValueOrDefault(scope.Bound), over, model.Names);
        if (window.Unresolved is not null)
            return;
        foreach (var partition in window.Partitions)
            Compares("PARTITION BY", partition, scope.TypeOf(partition), call, found);
        foreach (var element in window.Order?.OrderByElements ?? [])
        {
            Constant(element.Expression, "order by a column, or by (SELECT NULL) where any order will do", scope, call, found);
            Compares("ORDER BY", element.Expression, scope.TypeOf(element.Expression), call, found);
        }
    }

    /// <summary>
    /// The refusal of a window, or of what a function sorts its values by, that is a constant: a whole number is no position there, and has an error of its own where it could be one
    /// (observed: <c>RefusedClauseObservationTests</c>). A variable is taken.
    /// </summary>
    private void Constant(ScalarExpression by, string remedy, CreateScope scope, TSqlFragment call, List<PlacedRefusal> found)
    {
        var isPosition = SortConstant.Of(by) is { Kind: SortConstant.Kinds.Constant, Position: var position } ? position >= 1 : WorkedConstant.Of(by, scope.TypeOf)?.IsPosition;
        if (observed && isPosition is { } whole)
        {
            found.Add(new PlacedRefusal(call, call.StartOffset + call.FragmentLength, new ModuleRefusal(
                $"{FragmentText.OneLine(call)} sorts by the constant {FragmentText.OneLine(by)}, which SQL Server refuses (error {(whole ? 5308 : 5309)})", remedy)));
        }
    }

    /// <summary>
    /// The type an <c>ORDER BY</c>'s expression has in a query: a position's or a select-list name's is that column's; null where it isn't known, or
    /// the name may be of two columns (209).
    /// </summary>
    private OperandType? Sorted(BoundSpecification query, ScalarExpression expression)
    {
        var by = Bare(expression);
        if (by is IntegerLiteral position)
            return types.Selected(query, binder) is { } given && Position(position) is { } i && i >= 0 && i < given.Count ? given[i] : null;
        return StatementNames.SelectListColumn(query.Query, by, model.Names) is (true, var column)
            ? column is null ? null : types.Of(column.Expression, query.Scope, binder)
            : types.Of(by, query.Scope, binder);
    }

    private IEnumerable<OperandType?> OfElement(BoundSpecification query, SelectElement element) => element switch
    {
        SelectScalarExpression scalar => [types.Of(scalar.Expression, query.Scope, binder)],

        // t.*, whose columns are those a query of it alone gives.
        SelectStarExpression star => types.Starred(star, query.Scope, binder) ?? [],
        _ => [],
    };

    private static ScalarExpression Bare(ScalarExpression expression) => expression is ParenthesisExpression inner ? Bare(inner.Expression) : expression;

    private static int? Position(IntegerLiteral literal) => int.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var position) ? position - 1 : null;

    // ---- what is refused ---------------------------------------------------------------------------------------------------

    /// <summary>Whether a type is known to be one that can't be compared.</summary>
    /// <param name="type">The type; null where it isn't known.</param>
    internal static bool IsIncomparable(OperandType? type) => Of(type) is not null;

    private static (BuiltInType Type, string Error, string Compared)? Of(OperandType? type) =>
        type?.Type is { Type: var of } && Incomparable.FirstOrDefault(u => u.Type == of) is { Type: not null } refused ? refused : null;

    private void Compares(string clause, ScalarExpression by, OperandType? type, TSqlFragment at, List<PlacedRefusal> found, int? offset = null)
    {
        if (observed && Of(type) is var (_, error, compared) && type is not null)
            found.Add(new PlacedRefusal(at, offset ?? (at.StartOffset + at.FragmentLength), Why($"{clause} {FragmentText.OneLine(by)}", type, "", error, compared)));
    }

    private void Compares(string clause, IReadOnlyList<OperandType?>? columns, string error, TSqlFragment at, int offset, List<PlacedRefusal> found)
    {
        for (var i = 0; observed && i < (columns?.Count ?? 0); i++)
        {
            if (columns?[i] is { } type && Of(type) is var (_, _, compared))
            {
                found.Add(new PlacedRefusal(at, offset, Why(clause, type, string.Create(CultureInfo.InvariantCulture, $" in column {i + 1}"), error, compared)));
                return;
            }
        }
    }

    private static ModuleRefusal Why(string what, OperandType type, string where, string error, string compared) =>
        new($"{what} compares values of {type.Text}{where}, which SQL Server refuses (error {error})", $"convert them to `{compared}`");

    /// <summary>What is known of the types one column has in the queries of a set operation.</summary>
    /// <param name="Incomparable">The first that can't be compared, or null for none.</param>
    /// <param name="HasVector">Whether one is a vector.</param>
    /// <param name="HasString">Whether one is a string.</param>
    /// <param name="HasUnknown">Whether one isn't known.</param>
    /// <param name="HasXmlOrJson">Whether one is an <c>xml</c> or a <c>json</c>.</param>
    /// <param name="Highest">The first of the highest rank (<see cref="ImplicitConversion.Highest"/>), of those whose type is known; null for none.</param>
    private sealed record SeenTypes(OperandType? Incomparable, bool HasVector, bool HasString, bool HasUnknown, bool HasXmlOrJson, OperandType? Highest)
    {
        /// <summary>Whether a vector is beside a string, or beside what may be one (<see cref="ImplicitConversion.VectorBesideString"/>).</summary>
        public bool VectorBesideString => HasVector && (HasString || HasUnknown);

        /// <summary>Whether they are taken together as a <c>hierarchyid</c>: not where one is an <c>xml</c> or a <c>json</c>, which is refused as it is (5335).</summary>
        public bool TakesHierarchyId => !HasXmlOrJson && Highest?.Type?.Type == BuiltInType.HierarchyId;

        /// <summary>What one type is.</summary>
        /// <param name="type">The type; null where it isn't known.</param>
        public static SeenTypes Of(OperandType? type) =>
            new(IsIncomparable(type) ? type : null, type?.Type?.Type == BuiltInType.Vector, type?.Type?.IsString == true, type is null, type?.Type?.Type == BuiltInType.Xml || type?.Type?.Type == BuiltInType.Json, type is { Type: not null } ? type : null);

        /// <summary>What two lists of types have between them, the first list's first.</summary>
        /// <param name="first">What the first has.</param>
        /// <param name="second">What the second has.</param>
        public static SeenTypes And(SeenTypes first, SeenTypes second) =>
            new(first.Incomparable ?? second.Incomparable, first.HasVector || second.HasVector, first.HasString || second.HasString, first.HasUnknown || second.HasUnknown,
                first.HasXmlOrJson || second.HasXmlOrJson, first.Highest is { } one && second.Highest is { } other ? ImplicitConversion.Highest([one, other]) : first.Highest ?? second.Highest);
    }
}

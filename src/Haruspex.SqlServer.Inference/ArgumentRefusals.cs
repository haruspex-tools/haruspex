using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because a built-in function or an aggregate doesn't take an argument's type
/// (<see cref="ArgumentTypes"/>), <c>CONVERT</c>'s style among them. Nothing is said where the type of an argument that may be refused
/// isn't known exactly, nor of a call with a clause or a number of arguments that wasn't observed (docs/decisions/0235).
/// </summary>
/// <param name="types">The types of expressions.</param>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
internal sealed class ArgumentRefusals(OperandTypes types, int? level) : ICreateCheck
{
    /// <summary>The clauses a call may have and be refused as it is without them (observed: <c>ArgumentTypeGridTests</c>).</summary>
    private const Clause Observed = Clause.Over | Clause.Distinct | Clause.WithinGroup | Clause.NullTreatment | Clause.TrimSide | Clause.KeyValuePairs | Clause.JsonOrderBy | Clause.NullOnNull | Clause.ArrayWrapper;

    private static readonly BuiltInType[] Clr = [BuiltInType.Geography, BuiltInType.Geometry, BuiltInType.HierarchyId];

    /// <summary>
    /// The window functions that give another row's value, which refuse a NULL without a type but with <c>IGNORE NULLS</c> (observed:
    /// <c>NullColumnObservationTests.A_window_function_takes_null_only_where_it_ignores_nulls</c>).
    /// </summary>
    private static readonly BuiltInFunction[] OfARow = [WindowFunctions.FirstValue, WindowFunctions.LastValue, WindowFunctions.Lag, WindowFunctions.Lead];

    private readonly bool observed = ModuleRefusal.ObservedAt(level);

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        var (function, needs) = node switch
        {
            RegexpLikePredicate => (ScalarFunctions.RegexpLike, Typer.RegexpLikeNeeds),
            ScalarExpression called when Typer.TypingOf(called) is { } typing => (typing.Function, typing.Needs),
            _ => (null, null),
        };
        if (!observed || function is null || (needs is not null && !(level >= needs.Level)) || Arguments(node, scope) is not { } arguments
            || ArgumentTypes.For(function, node is FunctionCall { UniqueRowFilter: UniqueRowFilter.Distinct }, arguments.Count) is not { } row
            || (row.LastIsColumn && arguments[^1] is not ColumnReferenceExpression))
        {
            return;
        }

        // A type an argument can't be (8116, 8117) comes before one that can't be converted, wherever each stands.
        (int Argument, OperandType Type, string Error)? first = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (!row.Matters(i))
                continue;
            if (scope.TypeOf(arguments[i]) is not { } given)
                return;

            // The table is of calls without a clause.
            if (i == 0 && given == OperandType.Null && OfARow.Contains(function))
            {
                if (node is not FunctionCall call || CallClauses.IgnoresNulls(call))
                    return;
                first = (i, given, "8117");
                continue;
            }

            if (row.Of(i, given.Type) is not (true, var error))
                return;
            if (error is not null && (first is null || (IsKind(error) && !IsKind(first.Value.Error))))
                first = (i, given, error);
        }

        if (first is not var (argument, type, number))
            return;
        var name = function.Name.ToUpperInvariant();
        found.Add(new PlacedRefusal(node, node.StartOffset + node.FragmentLength, new ModuleRefusal(
            $"{FragmentText.OneLine(node)} is given {type.Text}{Place(node, argument, arguments.Count)}, which SQL Server refuses (error {number})",
            type.Converted().Any(t => row.Of(argument, t) is (true, null)) ? $"convert it to a type `{name}` takes" : $"write it without `{name}`")));
    }

    private static bool IsKind(string error) => error is "8116" or "8117";

    /// <summary>Which argument is refused, as a message names it; nothing where there is one.</summary>
    private static string Place(TSqlFragment call, int argument, int count) => call switch
    {
        ConvertCall or TryConvertCall => " as its style",
        FunctionCall { WithinGroupClause: not null } when argument == 1 => " to sort by",
        _ => count == 1 ? "" : $" as argument {argument + 1}",
    };

    /// <summary>
    /// A call's arguments, in the order the server goes through them; null for what isn't a call, or for one that wasn't observed:
    /// with another clause, or a <c>CONVERT</c> that is refused for its types first (529, <see cref="CastRefusals"/>) or may be.
    /// </summary>
    private IReadOnlyList<ScalarExpression>? Arguments(TSqlFragment call, CreateScope scope) => call switch
    {
        RegexpLikePredicate like => [like.Text, like.Pattern, .. Given(like.Flags)],
        LeftFunctionCall left => [.. left.Parameters],
        RightFunctionCall right => [.. right.Parameters],
        AtTimeZoneCall zoned => [zoned.DateValue, zoned.TimeZone],
        ParseCall parse => [parse.StringValue, .. Given(parse.Culture)],
        TryParseCall parse => [parse.StringValue, .. Given(parse.Culture)],
        ConvertCall { Style: { } style } convert when Converts(convert.Parameter, convert.DataType, scope) => [style],
        TryConvertCall { Style: { } style } convert when Converts(convert.Parameter, convert.DataType, scope) => [style],
        FunctionCall function when (CallClauses.Of(function) & ~Observed) == Clause.None => function switch
        {
            { JsonParameters: [var pair] } => [pair.JsonValue],
            { JsonParameters.Count: > 0 } => null,

            // A percentile has the one argument, and what it sorts by; STRING_AGG's order is no argument.
            { Parameters: [var fraction], WithinGroupClause.OrderByClause.OrderByElements: [var sorted], OverClause: null or { OrderByClause: null } } => [fraction, sorted.Expression],
            { Parameters: [_], WithinGroupClause: not null } => null,
            _ => [.. function.Parameters],
        },
        _ => null,
    };

    /// <summary>
    /// Whether the server converts <paramref name="value"/> to <paramref name="target"/>, so that it goes on to the style. It converts
    /// the NULL literal to every type, a CLR one too, of which haruspex knows no more than the name.
    /// </summary>
    private bool Converts(ScalarExpression value, DataTypeReference target, CreateScope scope) => scope.TypeOf(value) switch
    {
        null => false,
        { Type: null } => types.OfTarget(target) is not null || (target.Name?.Identifiers is [var name] && Clr.Any(t => t.Name.Equals(name.Value, StringComparison.OrdinalIgnoreCase))),
        { Type: var from } => types.OfTarget(target) is { Type: { } to } && ImplicitConversion.KindOf(from, to.Type) != ConversionKind.Refused,
    };

    private static ScalarExpression[] Given(ScalarExpression? argument) => argument is null ? [] : [argument];
}

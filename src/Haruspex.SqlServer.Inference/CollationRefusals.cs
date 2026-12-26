using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because two strings it compares (468) or combines (457) have collations that conflict
/// (<see cref="CollationMeeting"/>). Nothing is said where the collation of either isn't known, nor of a string left without one, which the
/// server refuses only for what reads it (docs/decisions/0257-strings-whose-collations-conflict-refuse-their-module.md).
/// </summary>
/// <param name="collations">The collations of expressions.</param>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="model">The project's, for where the database's collation comes from.</param>
internal sealed class CollationRefusals(OperandCollations collations, OperandTypes types, Binder binder, DatabaseModel model)
{
    private const string Compared = "468";
    private const string Combined = "457";

    private readonly HashSet<QueryScope> windowed = new(ReferenceEqualityComparer.Instance);

    private readonly bool observed = ModuleRefusal.ObservedAt(model.CompatibilityLevel);

    /// <summary>Adds what the server surely refuses <paramref name="node"/> for, in its place.</summary>
    /// <param name="node">An expression or a predicate.</param>
    /// <param name="scope">The scope its columns are read in.</param>
    /// <param name="found">What is found so far.</param>
    public void Check(TSqlFragment node, QueryScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (!observed || RefusesWindow(scope))
            return;
        switch (node)
        {
            case BooleanComparisonExpression comparison:
                Pairs(comparison, [(comparison.FirstExpression, comparison.SecondExpression)], scope, found);
                break;
            case DistinctPredicate distinct:
                Pairs(distinct, [(distinct.FirstExpression, distinct.SecondExpression)], scope, found);
                break;
            case SubqueryComparisonPredicate quantified:
                Pairs(quantified, [(quantified.Expression, quantified.Subquery)], scope, found);
                break;
            case BooleanTernaryExpression between:
                Pairs(between, [(between.FirstExpression, between.SecondExpression), (between.FirstExpression, between.ThirdExpression)], scope, found);
                break;
            case InPredicate { Subquery: { } subquery } listed:
                Pairs(listed, [(listed.Expression, subquery)], scope, found);
                break;
            case InPredicate listed:
                Pairs(listed, [.. listed.Values.Reverse().Select(v => (listed.Expression, v))], scope, found);
                break;
            case NullIfExpression nullIf:
                Pairs(nullIf, [(nullIf.FirstExpression, nullIf.SecondExpression)], scope, found);
                break;
            case LikePredicate { EscapeExpression: null } like:
                Pairs(like, [(like.FirstExpression, like.SecondExpression)], scope, found);
                break;
            case LikePredicate { EscapeExpression: { } escape } like:
                Escaped(like, [collations.Of(like.FirstExpression, scope, binder), collations.Of(like.SecondExpression, scope, binder), collations.Of(escape, scope, binder)], found);
                break;
            case SimpleCaseExpression simple:
                foreach (var when in simple.WhenClauses)
                    Pairs(when.WhenExpression, simple, [(simple.InputExpression, when.WhenExpression)], scope, found);
                Combines(simple, collations.Chain(OperandCollations.ResultsOf(simple), scope, binder), CollationRule.Combines, found);
                break;
            case SearchedCaseExpression or IIfCall:
                Combines(node, collations.Chain(OperandCollations.ResultsOf((ScalarExpression)node), scope, binder), CollationRule.Combines, found);
                break;
            case CoalesceExpression coalesce:
                Combines(coalesce, collations.Chain(coalesce.Expressions, scope, binder), CollationRule.Combines, found);
                break;
            case BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } sum:
                Combines(sum, OperandCollations.Together([collations.Of(sum.FirstExpression, scope, binder), collations.Of(sum.SecondExpression, scope, binder)]), CollationRule.Combines, found);
                break;
            case RegexpLikePredicate like:
                Called(like, ScalarFunctions.RegexpLike, scope, found);
                break;
            case ScalarExpression called when Typer.TypingOf(called) is { Function: { } function, Needs: var needs } && (needs is null || model.CompatibilityLevel >= needs.Level):
                Called(called, function, scope, found);
                break;
        }
    }

    /// <summary>Adds what a chain of set operations is refused for, once its queries are bound: the first column whose values conflict.</summary>
    /// <param name="set">The outermost operation of the chain (<see cref="QueryChain"/>).</param>
    /// <param name="found">What is found so far.</param>
    public void Operation(BoundSetOperation set, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(found);
        if (!observed || collations.Met(set, binder) is not { } columns || QueryChain.Of(set).Any(q => q is BoundSpecification one && RefusesWindow(one.Scope)))
            return;
        var operation = set.Operation;
        var name = operation.BinaryQueryExpressionType.ToString().ToUpperInvariant() + (operation.All ? " ALL" : "");

        // A UNION compares column by column, so one before the conflict whose type can't be compared (5335) is what it is refused for (observed: RefusedCollationObservationTests).
        var compared = operation is { All: false, BinaryQueryExpressionType: BinaryQueryExpressionType.Union } ? types.Given(QueryChain.Of(set), binder) : null;
        for (var i = 0; i < columns.Count && compared?.Any(q => ComparedRefusals.IsIncomparable(q[i])) != true; i++)
        {
            // One without a collation may be what the operation is refused for.
            if (columns[i].Any(OperandCollations.IsNone))
                return;
            var met = OperandCollations.Together(columns[i]);
            if (met.Conflict is not { } conflict || Error(met, operation.All ? CollationRule.Combines : CollationRule.Compares) is not { } error)
                continue;
            found.Add(new PlacedRefusal(operation, ClauseRefusals.Combined(set), Why(name, operation.All ? "combines" : "compares", conflict, error, string.Create(CultureInfo.InvariantCulture, $" in column {i + 1}"))));
            return;
        }
    }

    /// <summary>Adds what a <c>VALUES</c> list's rows are refused for, read or not: the first column whose values conflict.</summary>
    /// <param name="values">The list.</param>
    /// <param name="found">What is found so far.</param>
    public void Rows(ValuesTable values, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(found);
        // A window function may not stand in one at all (4108).
        if (GroupRefusals.Windows(values.Syntax).Count > 0)
            return;
        for (var i = 0; observed && i < (values.Syntax.RowValues.FirstOrDefault()?.ColumnValues.Count ?? 0); i++)
        {
            var met = collations.Chain(values.Syntax.RowValues.Select(r => r.ColumnValues.ElementAtOrDefault(i)), values.Rows, binder);
            if (met.Conflict is not { } conflict || Error(met, CollationRule.Combines) is not { } error)
                continue;
            found.Add(new PlacedRefusal(values.Syntax, values.Syntax.StartOffset + values.Syntax.FragmentLength, Why("VALUES", "combines", conflict, error, string.Create(CultureInfo.InvariantCulture, $" in column {i + 1}"))));
            return;
        }
    }

    /// <summary>Whether a query around is refused for a window function first.</summary>
    private bool RefusesWindow(QueryScope? scope)
    {
        for (var at = scope; at is not null; at = at.Parent)
        {
            if (windowed.Contains(at))
                return true;
        }

        return false;
    }

    /// <summary>Notes a query with a window function in its <c>WHERE</c> or <c>HAVING</c>, which it is refused for (4108) unless a conflict stands before it, so that nothing is said of a collation in it.</summary>
    /// <param name="query">The query, before anything in it is checked.</param>
    public void Enter(BoundSpecification query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (GroupRefusals.RefusesWindow(query.Query))
            windowed.Add(query.Scope);
    }

    /// <summary>As <see cref="Enter(BoundSpecification)"/>, of a join's condition or what a write reads, where a window function may not stand either.</summary>
    /// <param name="scope">The scope it is read in.</param>
    /// <param name="part">The condition or the value, before anything in it is checked.</param>
    public void Enter(QueryScope scope, TSqlFragment? part)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (part is not null && GroupRefusals.Windows(part).Count > 0)
            windowed.Add(scope);
    }

    private void Called(TSqlFragment call, BuiltInFunction function, QueryScope scope, List<PlacedRefusal> found)
    {
        if (function == ScalarFunctions.Choose && call is FunctionCall { Parameters: var choices })
        {
            Combines(call, collations.Chain(choices.Skip(1), scope, binder), CollationRule.Combines, found);
            return;
        }

        if (OperandCollations.RuleOf(function) is not { } rule || rule is CollationRule.GivesDefault or CollationRule.KeepsFirst || OperandCollations.Meeting(call, function) is not { Count: > 1 } arguments)
            return;
        var given = arguments.Select(a => OperandCollations.Given(function, collations.Of(a, scope, binder))).ToList();
        var met = function == ScalarFunctions.Greatest || function == ScalarFunctions.Least ? OperandCollations.Together(given) : CollationMeeting.Of(given);
        if (met.Conflict is not { } conflict || Error(met, rule) is not { } error
            || (error == Combined && rule == CollationRule.CombinesFirst && !(given[0]?.National == false && types.Of(arguments[0], scope, binder) is { Type.IsMax: false })))
        {
            return;
        }

        // TRIM's characters of a max type are refused only after their collation (536, observed: RefusedCollationObservationTests).
        var why = At(call, Why(FragmentText.OneLine(call), "is given", conflict, error));
        var before = found.FindIndex(f => ReferenceEquals(f.At, call) && f.Offset == why.Offset);
        if (function == ScalarFunctions.Trim && before >= 0)
            found.Insert(before, why);
        else
            found.Add(why);
    }

    /// <summary>Adds what a <c>LIKE</c> with an <c>ESCAPE</c> is refused for: its three strings are combined at once, as a function's are, so that one <c>COLLATE</c> decides for all.</summary>
    private void Escaped(LikePredicate like, IReadOnlyList<StringCollation?> given, List<PlacedRefusal> found)
    {
        if (given.Any(g => g is null or { Strength: CollationStrength.NoString }))
            return;
        var none = given.Any(OperandCollations.IsNone);
        var met = CollationMeeting.Of([.. given.Where(g => !OperandCollations.IsNone(g))]);

        // One without a collation is what it is refused for, unless two COLLATEs conflict. Two that differ in _UTF8 alone may be one beside such a string that is national.
        if (met.Conflict is { } conflict && (!none || (met.Explicit && conflict.One.DiffersFrom(conflict.Other, true) == true)))
            found.Add(At(like, Why(FragmentText.OneLine(like), "compares", conflict, Compared)));
    }

    private void Pairs(TSqlFragment whole, IReadOnlyList<(ScalarExpression Left, ScalarExpression Right)> pairs, QueryScope scope, List<PlacedRefusal> found) =>
        Pairs(whole, whole, pairs, scope, found);

    /// <summary>
    /// Adds the first pair, in the order the server compares them, whose collations conflict. One not known before it may be refused for something
    /// else first, so nothing is said past it.
    /// </summary>
    private void Pairs(TSqlFragment at, TSqlFragment whole, IReadOnlyList<(ScalarExpression Left, ScalarExpression Right)> pairs, QueryScope scope, List<PlacedRefusal> found)
    {
        foreach (var (left, right) in pairs)
        {
            if (collations.Of(left, scope, binder) is not { } one || collations.Of(right, scope, binder) is not { } other)
                return;
            if (OperandCollations.IsNone(one) || OperandCollations.IsNone(other))
            {
                var none = OperandCollations.IsNone(one) ? one : other;
                var beside = OperandCollations.IsNone(one) ? other : one;

                // A national one gives way to a COLLATE, and the next is compared. Any other may be what it is refused for.
                if (none.National == true && beside.Strength == CollationStrength.Explicit)
                    continue;
                return;
            }

            var met = OperandCollations.Together([one, other]);
            if (met.Conflict is not { } conflict)
                continue;

            // A text or ntext can't be compared at all but by LIKE (402), which OperatorRefusals says.
            if (whole is LikePredicate || !(IsLong(left, scope) || IsLong(right, scope)))
                found.Add(new PlacedRefusal(at, Compares(whole, right) ?? (at.StartOffset + at.FragmentLength), Why(FragmentText.OneLine(whole), "compares", conflict, Compared)));
            return;
        }
    }

    /// <summary>
    /// Where the server compares <paramref name="value"/>, if that is before it has read all of <paramref name="whole"/>: a list from its last value, a <c>BETWEEN</c> from its first, and each
    /// <c>WHEN</c> before any <c>THEN</c> (observed: <c>RefusedCollationObservationTests</c>). Null where a value read before it is more than a column, a literal or a variable, and may hold
    /// a refusal of its own that comes first.
    /// </summary>
    private static int? Compares(TSqlFragment whole, ScalarExpression value)
    {
        static bool IsRead(ScalarExpression expression) => expression is ColumnReferenceExpression or Literal or VariableReference;
        return whole switch
        {
            BooleanTernaryExpression => value.StartOffset + value.FragmentLength,
            InPredicate { Values: { Count: > 0 } values } when IsRead(value) && values.SkipWhile(v => !ReferenceEquals(v, value)).All(IsRead) => values[0].StartOffset,
            SimpleCaseExpression simple when simple.WhenClauses.Select(w => w.WhenExpression).TakeWhile(w => !ReferenceEquals(w, value)).Append(value).All(IsRead) =>
                simple.InputExpression.StartOffset + simple.InputExpression.FragmentLength + 1,
            _ => null,
        };
    }

    private bool IsLong(ScalarExpression expression, QueryScope scope) => types.Of(expression, scope, binder)?.Type is { } type && type.Type.IsAnyOf(BuiltInType.Text, BuiltInType.NText);

    private void Combines(TSqlFragment whole, CollationMeeting met, CollationRule rule, List<PlacedRefusal> found)
    {
        if (met.Conflict is { } conflict && Error(met, rule) is { } error)
            found.Add(At(whole, Why(FragmentText.OneLine(whole), "combines", conflict, error)));
    }

    /// <summary>The error two that conflict are refused with where they meet, or null where the string they make is refused only for what reads it, or that isn't known.</summary>
    private static string? Error(CollationMeeting met, CollationRule rule) =>
        met.Explicit || rule == CollationRule.Compares ? Compared
        : rule == CollationRule.CombinesFirst || (rule == CollationRule.Combines && met.Result?.National == false) ? Combined
        : null;

    private static PlacedRefusal At(TSqlFragment at, ModuleRefusal why) => new(at, at.StartOffset + at.FragmentLength, why);

    private ModuleRefusal Why(string what, string does, (StringCollation One, StringCollation Other) conflict, string error, string where = "")
    {
        var (one, other) = conflict;
        return new(
            $"{what} {does} strings of two collations, {Named(one)} and {Named(other)}{where}, which SQL Server refuses (error {error})",
            one.Strength == CollationStrength.Explicit ? "give them one collation" : "give one of them the other's collation with `COLLATE`");
    }

    /// <summary>A collation as a message names it: with where the database's comes from, since a wrong one there would be the cause.</summary>
    private string Named(StringCollation collation) =>
        !collation.OfDatabase ? $"{collation.Name}"
        : model.Settings is null ? $"{collation.Name} (the database's, by the config file's collation)"
        : $"{collation.Name} (the database's, by the project's settings)";
}

using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because two strings it compares (468) or combines (457, or 4189 where one is an <c>ntext</c>) have collations that conflict
/// (<see cref="CollationMeeting"/>), or because a string left without a collation is read (4191, 446, 456 and 451). Nothing is said where a
/// collation isn't known, nor of a reader that wasn't observed (docs/decisions/0257-strings-whose-collations-conflict-refuse-their-module.md).
/// </summary>
/// <param name="collations">The collations of expressions.</param>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="model">The project's, for where the database's collation comes from.</param>
internal sealed class CollationRefusals(OperandCollations collations, OperandTypes types, Binder binder, DatabaseModel model)
{
    private const string Compared = "468";
    private const string Combined = "457";

    /// <summary>What combining them gives where one is an <c>ntext</c>, and a cast to one of a string without a collation.</summary>
    private const string ConvertedToNText = "4189";

    /// <summary>The functions refused for a string without a collation (4191), whichever of their strings it is.</summary>
    private static readonly HashSet<BuiltInFunction> Readers =
    [
        ScalarFunctions.Len, ScalarFunctions.Upper, ScalarFunctions.Lower, ScalarFunctions.Left, ScalarFunctions.Right, ScalarFunctions.Substring, ScalarFunctions.Reverse, ScalarFunctions.LTrim,
        ScalarFunctions.RTrim, ScalarFunctions.Trim, ScalarFunctions.Stuff, ScalarFunctions.Replace, ScalarFunctions.Translate, ScalarFunctions.CharIndex, ScalarFunctions.PatIndex, ScalarFunctions.Unicode,
        ScalarFunctions.Soundex, ScalarFunctions.IsNumeric, AggregateFunctions.Min, AggregateFunctions.Max, AggregateFunctions.StringAgg,
    ];

    private readonly HashSet<QueryScope> windowed = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a <c>$PARTITION</c> was read since the last statement that returns rows.</summary>
    private bool partitions;

    private readonly bool observed = ModuleRefusal.ObservedAt(model.CompatibilityLevel);

    /// <summary>Adds what the server surely refuses <paramref name="node"/> for, in its place.</summary>
    /// <param name="node">An expression or a predicate.</param>
    /// <param name="scope">The scope its columns are read in.</param>
    /// <param name="found">What is found so far.</param>
    public void Check(TSqlFragment node, QueryScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(found);
        partitions |= node is PartitionFunctionCall;
        if (!observed || RefusesWindow(scope))
            return;
        Reads(node, scope, found);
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
    /// <returns>The number of that column, from 1, or null where none conflicts.</returns>
    public int? Operation(BoundSetOperation set, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(found);
        if (!observed || collations.Met(set, binder) is not { } columns || QueryChain.Of(set).Any(q => q is BoundSpecification one && RefusesWindow(one.Scope)))
            return null;
        var operation = set.Operation;
        var name = operation.BinaryQueryExpressionType.ToString().ToUpperInvariant() + (operation.All ? " ALL" : "");

        // A UNION compares column by column, so one before the conflict that takes a type that can't be compared (5335) is what it is refused for (observed: RefusedCollationObservationTests).
        var compared = operation is { All: false, BinaryQueryExpressionType: BinaryQueryExpressionType.Union } ? types.Given(QueryChain.Of(set), binder) : null;
        for (var i = 0; i < columns.Count && !(compared is not null && SetOperationRefusals.MayTakeIncomparable([.. compared.Select(q => q[i])])); i++)
        {
            var met = operation.All ? CollationMeeting.Combining(OperandCollations.Together(columns[i])) : OperandCollations.Together(columns[i]);
            var none = columns[i].All(c => c is not null) ? columns[i].FirstOrDefault(OperandCollations.IsNone) : null;
            var unread = none is null ? null : operation.All ? NotCombined(columns[i]) : NotCompared(columns[i], none, operation.BinaryQueryExpressionType);
            if (unread is var (read, unreadError))
            {
                found.Add(new PlacedRefusal(operation, ClauseRefusals.Combined(set), Unread(string.Create(CultureInfo.InvariantCulture, $"{name}, in column {i + 1},"), read, unreadError)));
                return i + 1;
            }

            if (met.Conflict is not { } conflict || Error(met, operation.All ? CollationRule.Combines : CollationRule.Compares) is not { } error)
                continue;
            found.Add(new PlacedRefusal(operation, ClauseRefusals.Combined(set), Why(name, operation.All ? "combines" : "compares", conflict, error, string.Create(CultureInfo.InvariantCulture, $" in column {i + 1}"))));
            return i + 1;
        }

        return null;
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

    /// <summary>Adds what a statement's own result is refused for, once the statement has nothing else: a string without a collation in it, or in what sorts or groups it (451).</summary>
    /// <param name="query">The statement's query.</param>
    /// <param name="found">What is found so far.</param>
    public void Sent(BoundQuery query, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(found);

        // It comes after everything else, a window function in a WHERE of any of its queries among them.
        // A statement with a $PARTITION isn't refused for it, since its function may not be there.
        var partitioned = partitions;
        partitions = false;
        if (!observed || windowed.Count > 0 || partitioned)
            return;
        if (query is BoundSpecification { Query: var written, Scope: var scope })
        {
            // A TOP beside an OFFSET is refused for that first (10741).
            if (written is { TopRowFilter: not null, OffsetClause: not null })
                return;

            // A document of type xml takes any string.
            var sent = written.ForClause is XmlForClause xml && xml.Options.Any(o => o.OptionKind == XmlForClauseOptions.Type) ? [] : written.SelectElements.OfType<SelectScalarExpression>().Select(e => e.Expression);
            var read = sent.Concat((written.OrderByClause?.OrderByElements ?? []).Select(e => e.Expression))
                .Concat((written.GroupByClause?.GroupingSpecifications ?? []).OfType<ExpressionGroupingSpecification>().Select(g => g.Expression));
            foreach (var expression in read)
            {
                if (collations.Of(expression, scope, binder) is { Strength: CollationStrength.None } none)
                {
                    found.Add(At(query.Syntax, Unread(FragmentText.OneLine(expression), none, "451")));
                    return;
                }
            }
        }

        // What a star reads, and a set operation's columns.
        var columns = query is BoundSpecification { Query.ForClause: not null } ? null : collations.Columns(query, binder);
        if (columns?.FirstOrDefault(OperandCollations.IsNone) is { } column)
            found.Add(At(query.Syntax, Unread(string.Create(CultureInfo.InvariantCulture, $"column {columns.Index().First(c => ReferenceEquals(c.Item, column)).Index + 1} of the result"), column, "451")));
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

    /// <summary>Adds what <paramref name="node"/> is refused for because a string it reads has no collation.</summary>
    private void Reads(TSqlFragment node, QueryScope scope, List<PlacedRefusal> found)
    {
        var (value, error) = node switch
        {
            BooleanIsNullExpression test => (None(test.Expression), "4191"),

            // A COLLATE over a national one gives it that collation.
            PrimaryExpression { Collation: not null } collated => (collations.NoneUnder(collated, scope, binder) is { National: false } none ? none : null, "446"),

            // It tests every value but the last, which it combines as a CASE does.
            CoalesceExpression coalesce when coalesce.Expressions.SkipLast(1).All(e => collations.Of(e, scope, binder) is not null) && coalesce.Expressions.SkipLast(1).Select(None).FirstOrDefault(n => n is not null) is { } tested =>
                (tested, "4191"),
            CoalesceExpression coalesce => Alone(coalesce.Expressions),
            CastCall cast => Cast(cast.Parameter, cast.DataType),
            ConvertCall convert => Cast(convert.Parameter, convert.DataType),
            TryCastCall cast => Cast(cast.Parameter, cast.DataType),
            TryConvertCall convert => Cast(convert.Parameter, convert.DataType),
            FunctionCall { UniqueRowFilter: UniqueRowFilter.Distinct, Parameters: [var counted] } call when Typer.TypingOf(call)?.Function == AggregateFunctions.Count => (None(counted), "446"),
            FunctionCall { Parameters: [var only] } call when Typer.TypingOf(call)?.Function == ScalarFunctions.Checksum => (None(only), "446"),

            // Not national, one is refused where it is combined, set in a variable or given to a function.
            BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } sum when !new[] { sum.FirstExpression, sum.SecondExpression }.Any(e => types.Of(e, scope, binder)?.Type?.Type == BuiltInType.UniqueIdentifier) => NotCombined([Added(sum.FirstExpression), Added(sum.SecondExpression)]) is var (left, order) ? (left, order) : (null, ""),
            SearchedCaseExpression or SimpleCaseExpression or IIfCall => Alone(OperandCollations.ResultsOf((ScalarExpression)node)),
            SelectSetVariable { AssignmentKind: AssignmentKind.Equals } set => Converted(set.Expression, types.Of(set.Variable, scope, binder)),
            SetVariableStatement { AssignmentKind: AssignmentKind.Equals, Expression: { } set } statement => Converted(set, types.Of(statement.Variable, scope, binder)),
            DeclareVariableElement { Value: { } set } declared => Converted(set, types.OfTarget(declared.DataType)),
            FunctionCall { Parameters: var given } call when types.Called(call) is { Parameters: var parameters } =>
                (given.Zip(parameters, (g, p) => Converted(g, types.Of(p.Type)).None).FirstOrDefault(n => n is not null), "456"),
            FunctionCall { Parameters: [var tried, var instead] } call when Typer.TypingOf(call)?.Function == ScalarFunctions.IsNull =>
                None(tried) is { National: false } first ? (collations.Of(instead, scope, binder) is null ? null : first, None(instead) is { National: false } ? "456" : Combined) : Converted(instead, types.Of(tried, scope, binder)),
            FunctionCall { Parameters: [var only, ..] } call when Typer.TypingOf(call)?.Function is { } function && (function == ScalarFunctions.QuoteName || function == ScalarFunctions.JsonValue) =>
                (None(only) is { National: false } one ? one : null, "456"),
            FunctionCall { Parameters: [_, var format, ..] } call when Typer.TypingOf(call)?.Function == ScalarFunctions.Format => (None(format) is { National: false } one ? one : null, "456"),
            FunctionCall { Parameters: [var only] } call when Typer.TypingOf(call)?.Function == ScalarFunctions.Ascii => (None(only) is { National: true } one ? one : null, "457"),
            ScalarExpression called when Typer.TypingOf(called) is { Function: { } function } && Readers.Contains(function) && Arguments(called) is { } given => (Read(given), "4191"),
            _ => (null, ""),
        };
        if (value is not null)
            found.Add(At(node, Unread(FragmentText.OneLine(node).TrimEnd(';'), value, error)));

        StringCollation? None(ScalarExpression expression) => collations.Of(expression, scope, binder) is { Strength: CollationStrength.None } none ? none : null;

        // One that isn't national, converted to a type that needs its collation.
        (StringCollation? None, string Error) Converted(ScalarExpression expression, OperandType? target) =>
            None(expression) is { National: false } none && OperandCollations.OfType(target) is { } to && (to.Strength != CollationStrength.NoString || to.NeedsCollation == true) ? (none, "456") : (null, "");

        // The one that isn't national among others.
        (StringCollation? None, string Error) Alone(IEnumerable<ScalarExpression?> values) =>
            NotCombined([.. values.OfType<ScalarExpression>().Select(v => collations.Of(v, scope, binder))]) is var (none, error) ? (none, error) : (null, "");

        // A COLLATE beside it was seen for two of the functions only.
        StringCollation? Read(IEnumerable<ScalarExpression> values)
        {
            var given = values.Select(v => collations.Of(v, scope, binder)).ToList();
            return given.Any(g => g is null || g.Strength == CollationStrength.Explicit) ? null : given.FirstOrDefault(OperandCollations.IsNone);
        }

        static IList<ScalarExpression>? Arguments(ScalarExpression call) => call switch
        {
            FunctionCall { JsonParameters.Count: 0, OverClause: null } written => written.Parameters,
            LeftFunctionCall left => left.Parameters,
            RightFunctionCall right => right.Parameters,
            _ => null,
        };

        // A + takes no text or ntext at all (402), so that one among its strings has no error of its own here.
        StringCollation? Added(ScalarExpression expression) => collations.Of(expression, scope, binder) is { } given ? given with { Long = LongText.None } : null;

        // One converted by a cast, national or not, to a string that isn't national or to an ntext.
        (StringCollation? None, string Error) Cast(ScalarExpression expression, DataTypeReference target) =>
            types.OfTarget(target)?.Type is not { } to ? (null, "")
            : to.Type == BuiltInType.NText ? (None(expression), ConvertedToNText)
            : to.Type == BuiltInType.Text || to is { IsString: true, IsNational: false } ? (None(expression), "446")
            : (null, "");
    }

    /// <summary>
    /// The first string among those combined that has no collation and isn't national, with the error it is refused with. Where a string stands before it and all are strings without a <c>COLLATE</c>, that
    /// is 4189 beside an <c>ntext</c>, and 457 beside a <c>text</c> or where none is national. Otherwise it is 456. Null where there is none, or it isn't known.
    /// </summary>
    private static (StringCollation None, string Error)? NotCombined(IReadOnlyList<StringCollation?> given)
    {
        if (given.Any(g => g is null or { Strength: CollationStrength.None, National: true }) || given.FirstOrDefault(OperandCollations.IsNone) is not { } none
            || CollationMeeting.Of([.. given.Where(g => !OperandCollations.IsNone(g))]).Conflict is not null)
        {
            return null;
        }

        // Beside a date or another type that needs no collation, it is taken.
        if (given.Any(g => g is { Strength: CollationStrength.NoString, NeedsCollation: not true }))
            return null;
        var before = given.TakeWhile(g => !OperandCollations.IsNone(g)).ToList();
        if (given.Any(g => g is { Strength: not CollationStrength.NoString, National: null }))
            return null;
        var type = given.Max(g => g?.Long ?? LongText.None);
        if (before.Count == 0 || given.Any(g => g?.Strength is CollationStrength.NoString or CollationStrength.Explicit || (g?.National == true && type == LongText.None)))
            return (none, "456");
        return (none, type == LongText.NText ? ConvertedToNText : Combined);
    }

    /// <summary>
    /// What a set operation that compares its rows is refused for in a column with a string without a collation, or null where it is taken or where which error comes first isn't known: beside
    /// strings without a <c>COLLATE</c>, 4191 for an <c>INTERSECT</c> or an <c>EXCEPT</c>, and 5335 for a <c>UNION</c> whose first query gives it.
    /// </summary>
    private static (StringCollation None, string Error)? NotCompared(IReadOnlyList<StringCollation?> column, StringCollation none, BinaryQueryExpressionType operation)
    {
        if (column.Any(c => c is null or { Strength: CollationStrength.Explicit or CollationStrength.NoString }))
            return null;
        if (operation != BinaryQueryExpressionType.Union)
            return (none, "4191");
        return ReferenceEquals(column[0], none) && (none.National == true || column.All(c => c?.National == false)) ? (none, "5335") : null;
    }

    /// <summary>
    /// The error a comparison with a string without a collation is refused with, or null where it is taken or wasn't observed: one that isn't national is
    /// refused beside a <c>COLLATE</c> or a number too, with another error.
    /// </summary>
    private static string? NotCompared(TSqlFragment whole, StringCollation none, StringCollation other) => other.Strength switch
    {
        // LIKE converts everything to a string, a number too.
        CollationStrength.NoString when whole is LikePredicate => "4191",
        CollationStrength.Default or CollationStrength.Column => "4191",
        CollationStrength.Explicit when none.National == false && whole is BooleanComparisonExpression or LikePredicate or InPredicate { Subquery: null } => "456",
        CollationStrength.NoString when none.National == false && other.NeedsCollation == true => "456",
        _ => null,
    };

    /// <summary>Adds what a <c>SELECT DISTINCT</c> is refused for, after what its query holds: a column that is a string without a collation (446).</summary>
    /// <param name="query">The query.</param>
    /// <param name="found">What is found so far.</param>
    public void Distinct(BoundSpecification query, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(found);
        if (observed && !RefusesWindow(query.Scope) && query.Query is { UniqueRowFilter: UniqueRowFilter.Distinct } written && collations.Columns(query, binder)?.FirstOrDefault(OperandCollations.IsNone) is { } none)
            found.Add(At(written, Unread("DISTINCT", none, "446")));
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
        var none = given.FirstOrDefault(g => g is { Strength: CollationStrength.None, National: not true }) ?? given.FirstOrDefault(OperandCollations.IsNone);
        var met = CollationMeeting.Of([.. given.Where(g => !OperandCollations.IsNone(g))]);
        if (met.Conflict is { } conflict && (none is null || met.Explicit))
        {
            // Two that differ in _UTF8 alone may be one beside a national string without a collation.
            if (none is null || conflict.One.DiffersFrom(conflict.Other, true) == true)
                found.Add(At(like, Why(FragmentText.OneLine(like), "compares", conflict, Compared)));
        }
        else if (none is not null && given.Any(g => g?.Strength == CollationStrength.Explicit))
        {
            if (none.National == false)
                found.Add(At(like, Unread(FragmentText.OneLine(like), none, "456")));
        }
        else if (none is not null)
        {
            found.Add(At(like, Unread(FragmentText.OneLine(like), none, "4191")));
        }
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

                // A national one gives way to a COLLATE, and the next is compared.
                if (none.National == true && beside.Strength == CollationStrength.Explicit)
                    continue;
                if ((whole is LikePredicate || !(IsLong(left, scope) || IsLong(right, scope))) && NotCompared(whole, none, beside) is { } error)
                    found.Add(new PlacedRefusal(at, Compares(whole, right) ?? (at.StartOffset + at.FragmentLength), Unread(FragmentText.OneLine(whole), none, error)));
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
        : met.Long != LongText.None ? met.Long == LongText.NText ? ConvertedToNText : Combined
        : rule == CollationRule.CombinesFirst || (rule == CollationRule.Combines && met.Result?.National == false) ? Combined
        : null;

    private static PlacedRefusal At(TSqlFragment at, ModuleRefusal why) => new(at, at.StartOffset + at.FragmentLength, why);

    private ModuleRefusal Unread(string what, StringCollation none, string error) => none.MadeOf is not var (one, other) ? new($"{what} reads a string without a collation, which SQL Server refuses (error {error})", "give it one with `COLLATE`")
        : new($"{what} reads a string made of strings of two collations, {Named(one)} and {Named(other)}, which SQL Server refuses (error {error})", "give one of them the other's collation with `COLLATE`");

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

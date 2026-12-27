using System.Globalization;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because of what a call or a <c>CASE</c> is written with, rather than an argument's type alone: nothing but <c>NULL</c> where a
/// type is needed, <c>NTILE</c>'s number of groups, <c>STRING_AGG</c>'s separator, a negative length and text that isn't JSON (observed: <c>RefusedClauseObservationTests</c>).
/// </summary>
/// <remarks>The server works a constant out before it looks, so only a literal, a variable and a column are judged here (<see cref="SortConstant"/>).</remarks>
/// <param name="binder">The binder of the module.</param>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
internal sealed class CallRefusals(Binder binder, int? level) : ICreateCheck
{
    private readonly bool observed = ModuleRefusal.ObservedAt(level);

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        if (observed && Refusal(node, scope) is var (what, error, remedy, offset))
            found.Add(new PlacedRefusal(node, offset ?? (node.StartOffset + node.FragmentLength), new ModuleRefusal($"{what}, which SQL Server refuses (error {error})", remedy)));
    }

    private Refused? Refusal(TSqlFragment node, CreateScope scope) => node switch
    {
        CoalesceExpression { Expressions: var values } when values.All(IsNull) => Untyped(node, "4127", "every value"),
        SearchedCaseExpression { WhenClauses: var branches, ElseExpression: var other } when branches.All(b => IsNull(b.ThenExpression)) && IsNull(other) => Untyped(node, "8133", "every result"),
        SimpleCaseExpression { WhenClauses: var branches, ElseExpression: var other } when branches.All(b => IsNull(b.ThenExpression)) && IsNull(other) => Untyped(node, "8133", "every result"),
        IIfCall { ThenExpression: var then, ElseExpression: var other } when IsNull(then) && IsNull(other) => Untyped(node, "8133", "every result"),
        NullIfExpression { FirstExpression: var first } when IsNull(first) => Untyped(node, "4151", "the first value"),
        FunctionCall { Parameters: [var groups], OverClause: not null } call when Named(call, WindowFunctions.NTile) => Groups(groups, scope),
        FunctionCall { Parameters: [_, var separator] } call when Named(call, AggregateFunctions.StringAgg) => Separator(separator, scope),
        LeftFunctionCall { Parameters: [var text, var length] } => Negative(node, [text], length, scope),
        RightFunctionCall { Parameters: [var text, var length] } => Negative(node, [text], length, scope),
        FunctionCall { Parameters: [var text, var start, var length] } call when Named(call, ScalarFunctions.Substring) => Negative(node, [text, start], length, scope),
        FunctionCall { Parameters: [var text, var path] } call when IsPlain(call) && (Named(call, ScalarFunctions.JsonValue) || Named(call, ScalarFunctions.JsonQuery)) => NotJson(call, text, path),
        FunctionCall { Parameters: [var text] } call when IsPlain(call) && Named(call, ScalarFunctions.JsonQuery) => NotJson(call, text, path: null),
        _ => null,
    };

    private static bool Named(FunctionCall call, BuiltInFunction function) => Typer.TypingOf(call)?.Function == function;

    private static Refused Untyped(TSqlFragment node, string error, string which) =>
        new($"{FragmentText.OneLine(node)} has the NULL literal for {which}", error, "give one a type, such as CAST(NULL AS int)");

    /// <summary>Whether a value is the <c>NULL</c> literal, in parentheses or signed, or a branch that isn't written, which gives it.</summary>
    private static bool IsNull(ScalarExpression? value) => value switch
    {
        null or NullLiteral => true,
        ParenthesisExpression { Expression: var inner } => IsNull(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive or UnaryExpressionType.Negative, Expression: var inner } => IsNull(inner),
        _ => false,
    };

    // ---- NTILE -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What <c>NTILE</c> takes for its number of groups: a whole number above 0 that is the same for every row, so nothing with a column of its own query, which is found before what
    /// the number is worked out with.
    /// </summary>
    private Refused? Groups(ScalarExpression groups, CreateScope scope)
    {
        var shown = $"NTILE({FragmentText.OneLine(groups)})";
        var parts = Parts.Of(groups);
        foreach (var column in parts.Columns)
        {
            if (ColumnReads.SourceOf(binder.Resolve(column, scope.Bound)) is not { } source)
                return null;
            if (scope.Bound.Sources.Contains(source))
                return new Refused($"{shown} reads {FragmentText.OneLine(column)}, a column of its own query", "4195", "give it one number for the whole query, such as a variable set before it", column.StartOffset + column.FragmentLength);
        }

        if (SortConstant.Of(groups) is { Kind: SortConstant.Kinds.Constant, Position: < 1 })
            return new Refused($"{shown} has a number of groups below 1", "4116", "give it an `int` or a `bigint` from 1");
        return parts is { Aggregates.Count: 0, HasWindow: false } && scope.TypeOf(groups) is { } type && !ClauseRefusals.IsWhole(groups, type)
            ? new Refused($"{shown} is given {type.Text}", "4116", "give it an `int` or a `bigint` from 1")
            : null;
    }

    // ---- STRING_AGG --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What <c>STRING_AGG</c> takes for its separator: a string that is the same for every row, and not a <c>max</c> variable. What is worked out from a variable
    /// or a column is refused whatever it gives.
    /// </summary>
    private Refused? Separator(ScalarExpression separator, CreateScope scope)
    {
        const string Remedy = "give it a literal, or a variable that isn't of a `max` type";
        if (scope.TypeOf(separator) is not { } type || Parts.Of(separator) is not { Subqueries.Count: 0, Aggregates.Count: 0, HasWindow: false } parts || parts.Columns.Any(c => ColumnReads.SourceOf(binder.Resolve(c, scope.Bound)) is null))
            return null;
        var shown = $"STRING_AGG's separator {FragmentText.OneLine(separator)}";
        if (type.Type is { } given && !given.Type.IsAnyOf(BuiltInType.Char, BuiltInType.VarChar, BuiltInType.NChar, BuiltInType.NVarChar))
            return new Refused($"{shown} is {type.Text}", "8116", "give it a string");
        return Bare(separator) switch
        {
            VariableReference { Collation: null } => type.Type is { IsMax: true } ? new Refused($"{shown} is a variable of {type.Text}", "8734", Remedy) : null,
            ColumnReferenceExpression => new Refused($"{shown} is a column", "8733", Remedy),
            var worked when ComputedExpression.Surely(worked) => new Refused($"{shown} is worked out when the query runs", "8733", Remedy),
            _ => null,
        };
    }

    // ---- a length ----------------------------------------------------------------------------------------------------------

    /// <summary>A length that is a negative whole number, but of a <c>max</c> value, over which the server creates the module and fails it at the first row that isn't NULL (536, 537). The other arguments' types are looked at first (8116), so they have to be known, and that check has to have found nothing.</summary>
    private static Refused? Negative(TSqlFragment call, ScalarExpression[] others, ScalarExpression length, CreateScope scope) =>
        SortConstant.Of(length) is { Kind: SortConstant.Kinds.Constant, Position: < 0 } && others.All(o => scope.TypeOf(o) is not null)
            && scope.TypeOf(others[0]) is not { Type.IsMax: true }
            ? new Refused($"{FragmentText.OneLine(call)} has a negative length", "536", "give it a length of 0 or more")
            : null;

    // ---- JSON --------------------------------------------------------------------------------------------------------------

    private static bool IsPlain(FunctionCall call) => !call.WithArrayWrapper && call.ReturnType is not { Count: > 0 };

    /// <summary>
    /// A literal the server reads as JSON when it creates the module, and that has neither an object nor an array at its top. It reads as far as the path needs, so a literal that starts as either
    /// may be created whatever follows. The path has to be a literal the server takes: another is refused for itself (13607, 8116), or found only when the query runs. A SQLCMD variable in either is replaced before the server sees it.
    /// </summary>
    private static Refused? NotJson(FunctionCall call, ScalarExpression text, ScalarExpression? path)
    {
        if (Bare(text) is not StringLiteral { Collation: null } literal || SqlcmdVariableReference.IsIn(literal)
            || (path is not null && (Bare(path) is not StringLiteral { Collation: null } steps || SqlcmdVariableReference.IsIn(steps) || JsonPath.Parse(steps.Value, out _) is null)))
        {
            return null;
        }

        // JSON's own white space: a byte order mark, a no-break space and a form feed before the brace are refused.
        var read = literal.Value.TrimStart(' ', '\t', '\r', '\n');

        // What a varchar literal has outside ASCII is changed to the database's code page first, an em space to a space.
        if (read is ['{' or '[', ..] || (read is [> '\x7F', ..] && !literal.IsNational))
            return null;
        var start = read is [var first, ..] ? $"text that starts with {(first is > ' ' and <= '~' ? first.ToString() : string.Create(CultureInfo.InvariantCulture, $"U+{(int)first:X4}"))}" : "empty text";

        // A line break in the literal would break the warning's own line.
        var shown = literal.Value.Any(char.IsControl) ? $"{(Named(call, ScalarFunctions.JsonValue) ? "JSON_VALUE" : "JSON_QUERY")} of a literal" : FragmentText.OneLine(call);
        return new Refused($"{shown} reads {start}, which isn't JSON of an object or an array", "13609", "give it text that starts with `{` or `[`");
    }

    private static ScalarExpression Bare(ScalarExpression expression) => expression is ParenthesisExpression { Collation: null } inner ? Bare(inner.Expression) : expression;

    /// <summary>A refusal, and where it is checked if that is before the end of the call.</summary>
    private sealed record Refused(string What, string Error, string Remedy, int? Offset = null);
}

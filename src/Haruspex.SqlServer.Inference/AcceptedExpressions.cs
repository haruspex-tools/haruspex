using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether SQL Server surely accepts an expression as it creates the table, view or function that holds it. As
/// <see cref="SurelyCreatedTable"/> does with the rest of a table, it holds a list of forms seen to be accepted, and any other is a
/// doubt: literals, columns, operators over types they take, the usual comparisons and a few built-in functions
/// (<see cref="Functions"/>). What depends on where the expression stands is asked of its place. That what it names is there is <see cref="CreatedModules"/>'s question.
/// </summary>
/// <remarks>
/// The forms are observed one by one, and expressions made at random of them are accepted on a server (<c>RefusedTableObservationTests</c>, <c>RefusedQueryObservationTests</c>).
/// Where a value's type isn't known (<see cref="OperandTypes"/>), what takes it is a doubt. A scalar function of the project is a doubt too: whether the server
/// creates it depends on its whole body, which isn't read.
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="model">The project's model.</param>
/// <param name="binder">The binder of the text that holds the expression.</param>
/// <param name="scope">The scope it is read in.</param>
/// <param name="place">Where it stands.</param>
internal sealed class AcceptedExpressions(OperandTypes types, DatabaseModel model, Binder binder, QueryScope scope, IExpressionPlace place)
{
    private const int LongestLiteral = 4000;
    private const int MostDigits = 38;
    private const int MostNestedCases = 10;

    /// <summary>
    /// The most parts of an expression that may stand in each other. The server takes about a thousand, and a table with 300 <c>CAST</c>s in each other
    /// that it then can't read (observed).
    /// </summary>
    private const int MostNested = 200;

    private static readonly TypeFamily[] Plain =
        [TypeFamily.Bit, TypeFamily.Integer, TypeFamily.Decimal, TypeFamily.Money, TypeFamily.Approximate, TypeFamily.String, TypeFamily.Binary, TypeFamily.DateAndTime, TypeFamily.Uuid];

    /// <summary>The built-in functions whose calls are read, and whether the server takes a call with these arguments' types.</summary>
    private static readonly Dictionary<BuiltInFunction, Func<IReadOnlyList<OperandType>, bool>> Functions = new()
    {
        [ScalarFunctions.GetDate] = None,
        [ScalarFunctions.GetUtcDate] = None,
        [ScalarFunctions.SysDateTime] = None,
        [ScalarFunctions.SysUtcDateTime] = None,
        [ScalarFunctions.SysDateTimeOffset] = None,
        [ScalarFunctions.NewId] = None,
        [ScalarFunctions.SuserSname] = None,
        [ScalarFunctions.OriginalLogin] = None,
        [ScalarFunctions.HostName] = None,
        [ScalarFunctions.AppName] = None,
        [ScalarFunctions.IsNull] = a => a is [var value, var otherwise] && IsPlain(value) && IsPlain(otherwise) && ImplicitConversion.Refused(otherwise, value) is null,
        [ScalarFunctions.Len] = OneText,
        [ScalarFunctions.Upper] = OneText,
        [ScalarFunctions.Lower] = OneText,
        [ScalarFunctions.LTrim] = OneText,
        [ScalarFunctions.RTrim] = OneText,
        [ScalarFunctions.Reverse] = OneText,
        [ScalarFunctions.Left] = a => a is [var text, var length] && IsText(text) && IsInteger(length),
        [ScalarFunctions.Right] = a => a is [var text, var length] && IsText(text) && IsInteger(length),
        [ScalarFunctions.Substring] = a => a is [var text, var start, var length] && IsText(text) && IsInteger(start) && IsInteger(length),
        [ScalarFunctions.Replace] = a => a.Count == 3 && a.All(IsText),
        [ScalarFunctions.CharIndex] = a => a.Count == 2 && a.All(IsText),
        [ScalarFunctions.Concat] = a => a.Count is >= 2 and <= 254 && a.All(IsPlain),
        [ScalarFunctions.DataLength] = a => a is [var value] && IsPlain(value),
        [ScalarFunctions.Abs] = OneNumber,
        [ScalarFunctions.Floor] = OneNumber,
        [ScalarFunctions.Ceiling] = OneNumber,
        [ScalarFunctions.Round] = a => a is [var number, var digits] && IsNumber(number) && IsInteger(digits),
        [ScalarFunctions.Year] = OneDate,
        [ScalarFunctions.Month] = OneDate,
        [ScalarFunctions.Day] = OneDate,
        [ScalarFunctions.IsJson] = OneText,
    };

    /// <summary>The functions that give a number of characters, bytes or a place, or 1 or 0.</summary>
    private static readonly BuiltInFunction[] Counts = [ScalarFunctions.Len, ScalarFunctions.DataLength, ScalarFunctions.CharIndex, ScalarFunctions.IsJson];

    /// <summary>The functions whose last argument is a length, which is refused where it is worked out to be negative as the table is created (536).</summary>
    private static readonly BuiltInFunction[] CutText = [ScalarFunctions.Left, ScalarFunctions.Right, ScalarFunctions.Substring];

    /// <summary>The parts of a date a call may name. One the date has none of, an hour of a <c>date</c>, is refused only as a row is read.</summary>
    private static readonly string[] Parts = ["year", "quarter", "month", "week", "day", "hour", "minute", "second"];

    /// <summary>
    /// Whether no more than ten of <c>CASE</c>, <c>IIF</c>, <c>NULLIF</c> and <c>COALESCE</c>, which are one to the server, stand in each other (125), and
    /// what it says isn't so deep that the server may not compile it, or what reads it (191).
    /// </summary>
    public static bool NestsFewEnough(TSqlFragment expression)
    {
        var depth = new Depth();
        expression.Accept(depth);
        if (depth.Most > MostNested)
            return false;
        var cases = new Cases();
        expression.Accept(cases);
        return cases.Found.All(c => cases.Found.Count(o => o.StartOffset <= c.StartOffset && o.StartOffset + o.FragmentLength >= c.StartOffset + c.FragmentLength) <= MostNestedCases);
    }

    /// <summary>How many parts of an expression stand in each other, at most.</summary>
    private sealed class Depth : TSqlFragmentVisitor
    {
        private readonly Stack<int> ends = [];

        public int Most { get; private set; }

        public override void Visit(TSqlFragment fragment)
        {
            // Parts are visited from the outside in, so one that ends before this starts isn't around it.
            while (ends.TryPeek(out var end) && end <= fragment.StartOffset)
                ends.Pop();
            ends.Push(fragment.StartOffset + fragment.FragmentLength);
            Most = Math.Max(Most, ends.Count);
        }
    }

    private sealed class Cases : TSqlFragmentVisitor
    {
        public List<TSqlFragment> Found { get; } = [];

        public override void Visit(CaseExpression node) => Found.Add(node);

        public override void Visit(IIfCall node) => Found.Add(node);

        public override void Visit(NullIfExpression node) => Found.Add(node);

        public override void Visit(CoalesceExpression node) => Found.Add(node);
    }

    // ---- conditions --------------------------------------------------------------------------------------------------------

    /// <summary>Whether the server surely accepts a condition.</summary>
    /// <param name="condition">The condition.</param>
    public bool IsAccepted(BooleanExpression? condition) => condition switch
    {
        BooleanParenthesisExpression inner => IsAccepted(inner.Expression),
        BooleanNotExpression not => IsAccepted(not.Expression),
        BooleanBinaryExpression both => IsAccepted(both.FirstExpression) && IsAccepted(both.SecondExpression),
        BooleanIsNullExpression isNull => IsAccepted(isNull.Expression) && TypeOf(isNull.Expression) is { Type: not null },
        BooleanComparisonExpression compared => GroupOf(compared.ComparisonType) is { } op && Takes(op, compared.FirstExpression, compared.SecondExpression),
        BooleanTernaryExpression between => Takes(PairOperator.Order, between.FirstExpression, between.SecondExpression) && Takes(PairOperator.Order, between.FirstExpression, between.ThirdExpression),
        InPredicate { Subquery: null, Values: { Count: > 0 } values } listed => values.All(v => Takes(PairOperator.Equality, listed.Expression, v)),
        InPredicate { Subquery: { } subquery } listed => IsAccepted(listed.Expression) && place.IsAccepted(subquery, scope, ofOneColumn: true) && TypeOf(listed.Expression) is { } value
            && TypeOf(subquery) is { Type: not null } among && Take(PairOperator.Equality, value, among),
        ExistsPredicate { Subquery: { } subquery } => place.IsAccepted(subquery, scope, ofOneColumn: false),
        LikePredicate { OdbcEscape: false } like => Takes(PairOperator.Like, like.FirstExpression, like.SecondExpression) && like.EscapeExpression is null or StringLiteral { Value.Length: 1 },
        _ => false,
    };

    private static PairOperator? GroupOf(BooleanComparisonType type) => type switch
    {
        BooleanComparisonType.Equals or BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => PairOperator.Equality,
        BooleanComparisonType.GreaterThan or BooleanComparisonType.GreaterThanOrEqualTo or BooleanComparisonType.LessThan or BooleanComparisonType.LessThanOrEqualTo
            or BooleanComparisonType.NotGreaterThan or BooleanComparisonType.NotLessThan => PairOperator.Order,
        _ => null,
    };

    // ---- values ------------------------------------------------------------------------------------------------------------

    /// <summary>Whether the server surely accepts a value.</summary>
    /// <param name="expression">The value.</param>
    public bool IsAccepted(ScalarExpression? expression) => expression switch
    {
        PrimaryExpression { Collation: not null } => false,
        ParenthesisExpression inner => IsAccepted(inner.Expression),
        Literal literal => IsAccepted(literal),
        ColumnReferenceExpression { ColumnType: ColumnType.Regular } column =>
            place.MayRead(column, scope, binder.Resolve(column, scope)),
        VariableReference variable => Binder.Resolve(variable, scope.Names) is ParameterVariable && TypeOf(variable) is { } type && IsPlain(type),
        ScalarSubquery subquery => place.IsAccepted(subquery, scope, ofOneColumn: true),
        UnaryExpression { Expression: var operand } sign => IsAccepted(operand) && OperandPairs.Accepts(sign.UnaryExpressionType, TypeOf(operand)?.Type, model.CompatibilityLevel) && TypeOf(operand) is { Type: not null },
        BinaryExpression binary => IsAccepted(binary),
        CastCall cast => IsConverted(cast.Parameter, cast),
        TryCastCall cast => IsConverted(cast.Parameter, cast),
        ConvertCall { Style: null or IntegerLiteral } convert => IsConverted(convert.Parameter, convert),
        CoalesceExpression coalesce => coalesce.Expressions.Count >= 2 && Meet(coalesce.Expressions),
        NullIfExpression nullIf => Takes(PairOperator.Equality, nullIf.FirstExpression, nullIf.SecondExpression) && !IsNull(nullIf.FirstExpression),
        IIfCall iif => IsAccepted(iif.Predicate) && Meet([iif.ThenExpression, iif.ElseExpression]),
        SearchedCaseExpression searched => searched.WhenClauses.All(w => IsAccepted(w.WhenExpression)) && Meet([.. searched.WhenClauses.Select(w => w.ThenExpression), searched.ElseExpression]),
        SimpleCaseExpression simple => simple.WhenClauses.All(w => Takes(PairOperator.Equality, simple.InputExpression, w.WhenExpression)) && Meet([.. simple.WhenClauses.Select(w => w.ThenExpression), simple.ElseExpression]),
        LeftFunctionCall left => IsCalled(ScalarFunctions.Left, left.Parameters),
        RightFunctionCall right => IsCalled(ScalarFunctions.Right, right.Parameters),
        ParameterlessCall { ParameterlessCallType: ParameterlessCallType.CurrentTimestamp or ParameterlessCallType.CurrentUser or ParameterlessCallType.SystemUser or ParameterlessCallType.SessionUser or ParameterlessCallType.User } => true,

        // In brackets or quotes it is no built-in function's name (102, 4145, 128).
        FunctionCall { CallTarget: null, FunctionName.QuoteType: QuoteType.NotQuoted } call => place.IsAccepted(call, this) ?? (IsBare(call) && Typer.TypingOf(call)?.Function is { } function && (IsOfADate(function, call.Parameters) || IsCalled(function, call.Parameters))),
        _ => false,
    };

    private static bool IsAccepted(Literal literal) => literal switch
    {
        NullLiteral => true,
        IntegerLiteral or NumericLiteral => literal.Value.Count(char.IsAsciiDigit) <= MostDigits,
        RealLiteral => double.TryParse(literal.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value),
        StringLiteral or BinaryLiteral => literal.Value.Length <= LongestLiteral,
        _ => false,
    };

    private bool IsAccepted(BinaryExpression binary)
    {
        if (OperandTypes.SignsWithin(binary) || OperandTypes.HasBitNotBefore(binary) || OperandTypes.OperatorOf(binary.BinaryExpressionType) is not { } op || !IsAccepted(binary.FirstExpression) || !IsAccepted(binary.SecondExpression))
            return false;
        return TypeOf(OperandTypes.Unsigned(binary)) is { } left && TypeOf(binary.SecondExpression) is { } right && Take(op, left, right) && TypeOf(binary) is { Type: not null };
    }

    /// <summary>Whether <c>CAST</c> or <c>CONVERT</c> takes the value to a type of its own, one the chart lets it be converted to when asked.</summary>
    private bool IsConverted(ScalarExpression value, ScalarExpression conversion) =>
        IsAccepted(value) && TypeOf(value) is { } from && TypeOf(conversion) is { Type: { } to } target && IsPlain(target) && SurelyCreatedTable.HasValidArguments(to)
            && (from.Type is not { } type || (IsPlain(from) && ConversionChart.Of(type.Type, to.Type) != ConversionKind.Refused));

    private bool IsCalled(BuiltInFunction function, IList<ScalarExpression> arguments) =>
        (!CutText.Contains(function) || arguments is [.., IntegerLiteral or ColumnReferenceExpression]) && Functions.TryGetValue(function, out var takes) && arguments.All(IsAccepted) && arguments.Select(TypeOf).OfType<OperandType>().ToList() is var given && given.Count == arguments.Count
            && given.All(g => g.Type is not null) && takes(given);

    /// <summary>Whether the call is <c>DATEADD</c>, <c>DATEDIFF</c> or <c>DATEPART</c>, whose first argument names a part, of dates.</summary>
    private bool IsOfADate(BuiltInFunction function, IList<ScalarExpression> arguments)
    {
        if (arguments is not { Count: > 1 } || arguments[0] is not IdentifierLiteral { QuoteType: QuoteType.NotQuoted } part || !Parts.Contains(part.Value, StringComparer.OrdinalIgnoreCase))
            return false;
        List<ScalarExpression> rest = [.. arguments.Skip(1)];
        return rest.All(IsAccepted) && rest.Select(TypeOf).OfType<OperandType>().ToList() is var given && given.Count == rest.Count
            && ((function == ScalarFunctions.DatePart && given is [var only] && IsDate(only))
                || (function == ScalarFunctions.DateAdd && given is [var number, var date] && IsInteger(number) && IsDate(date))
                || (function == ScalarFunctions.DateDiff && given is [var from, var to] && IsDate(from) && IsDate(to)));
    }

    /// <summary>Whether values are of types the server combines to one, as a <c>CASE</c>'s results are, and not all NULL (4127, 8133).</summary>
    private bool Meet(IEnumerable<ScalarExpression?> values)
    {
        List<ScalarExpression> given = [.. values.OfType<ScalarExpression>()];
        return given.All(IsAccepted) && given.Select(TypeOf).ToList() is var known && known.All(t => t is { Type: null } || (t is not null && IsPlain(t)))
            && known.Any(t => t?.Type is not null) && ImplicitConversion.Refused(known) is null;
    }

    private bool Takes(PairOperator op, ScalarExpression left, ScalarExpression right) =>
        IsAccepted(left) && IsAccepted(right) && TypeOf(left) is { } l && TypeOf(right) is { } r && Take(op, l, r);

    private bool Take(PairOperator op, OperandType left, OperandType right) => OperandPairs.Accepts(op, left.Type, right.Type, model.CompatibilityLevel);

    /// <summary>Whether the server converts a value to a type where nothing asks it to.</summary>
    /// <param name="value">The value's type.</param>
    /// <param name="target">The type it is stored in.</param>
    public static bool Converts(OperandType? value, OperandType? target) => value is not null && target is { Type: not null } && ImplicitConversion.Refused(value, target) is null;

    /// <summary>A value's type, or null where it isn't known: <see cref="OperandTypes"/>', and that of a call that counts, which is an <c>int</c>, or a <c>bigint</c> over a <c>max</c> value.</summary>
    /// <param name="expression">The value.</param>
    public OperandType? TypeOf(ScalarExpression expression) => expression switch
    {
        ParenthesisExpression inner => TypeOf(inner.Expression),
        BinaryExpression binary when !OperandTypes.SignsWithin(binary) => OperandTypes.Result(binary.BinaryExpressionType, TypeOf(OperandTypes.Unsigned(binary)), TypeOf(binary.SecondExpression)),
        FunctionCall { CallTarget: null, Parameters.Count: > 0 } call when Typer.TypingOf(call)?.Function is { } function && Counts.Contains(function) =>
            call.Parameters.Select(TypeOf).ToList() is var given && given.All(g => g?.Type is not null)
                ? new OperandType(ScalarType.Of(function != ScalarFunctions.IsJson && given.Any(g => g?.Type is { IsMax: true }) ? BuiltInType.BigInt : BuiltInType.Int), false)
                : null,
        _ => types.Of(expression, scope, binder),
    };

    internal static bool IsNull(ScalarExpression? expression) => expression is NullLiteral || (expression is ParenthesisExpression inner && IsNull(inner.Expression));

    /// <summary>Whether a call has none of the clauses a call may have, such as <c>DISTINCT</c>, <c>OVER</c> or <c>IGNORE NULLS</c>.</summary>
    internal static bool IsBare(FunctionCall call) => CallClauses.Of(call) == Clause.None && call.OverClause is null && call.UniqueRowFilter == UniqueRowFilter.NotSpecified;

    // ---- types -------------------------------------------------------------------------------------------------------------

    private static bool None(IReadOnlyList<OperandType> arguments) => arguments.Count == 0;

    private static bool OneText(IReadOnlyList<OperandType> arguments) => arguments is [var text] && IsText(text);

    private static bool OneNumber(IReadOnlyList<OperandType> arguments) => arguments is [var number] && IsNumber(number);

    private static bool OneDate(IReadOnlyList<OperandType> arguments) => arguments is [var date] && IsDate(date);

    internal static bool IsDate(OperandType type) => type.Type is { IsDateOrTime: true } date && date.Type != BuiltInType.Time;

    internal static bool IsPlain(OperandType type) => type.Type is { } plain && Plain.Contains(plain.Family);

    internal static bool IsText(OperandType type) => type.Type is { IsString: true };

    internal static bool IsNumber(OperandType type) => type.Type is { IsNumber: true };

    internal static bool IsInteger(OperandType type) => type.Type is { IsInteger: true };
}

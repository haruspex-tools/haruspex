using System.Globalization;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The type of a CASE, IIF or COALESCE the server folds to one result when it derives the type. Folded, the expression is that
// result converted to the type over every result (TypeChain), and the server leaves the conversion out where it changes
// nothing, so the result keeps its own type. haruspex says which result is taken only where the constants that decide it are
// ones it evaluates exactly, says the server never folds where it observed that, and leaves the type unknown elsewhere when
// folding would change it. Observed at every compatibility level from 130 to 170, as written and under OPTION (RECOMPILE)
// (FoldingObservationTests.FoldedTypes in the differential tests); README.md in this folder, "What the server folds", explains
// the rules, and decision 0182 says why they are modelled.
internal sealed partial class Typer
{
    /// <summary>What constants decide of a condition when the server derives a type.</summary>
    private enum Decided
    {
        /// <summary>Never folded: it reads a column, a variable or a subquery the constants don't decide past.</summary>
        Never,

        /// <summary>The server may fold it, by rules haruspex doesn't evaluate.</summary>
        Maybe,

        /// <summary>Folded to TRUE.</summary>
        True,

        /// <summary>Folded to FALSE.</summary>
        False,

        /// <summary>Folded to UNKNOWN: a comparison with NULL.</summary>
        Unknown,
    }

    /// <summary>Whether the server folds a CASE, IIF or COALESCE to one result when it derives the type.</summary>
    private enum Folds
    {
        /// <summary>It never does: the type is over every result.</summary>
        Never,

        /// <summary>It does, to the result haruspex works out.</summary>
        Known,

        /// <summary>It may, to the result named or any after it.</summary>
        Maybe,
    }

    /// <summary>
    /// How a CASE, IIF or COALESCE folds: <see cref="Folds.Known"/> with the result taken, <see cref="Folds.Maybe"/> with the first
    /// result it may be folded to, and the condition or argument that decides it. A result's index counts a CASE's WHENs then
    /// its ELSE; one past the WHENs, where there is no ELSE, is the NULL no WHEN gives.
    /// </summary>
    private readonly record struct Folding(Folds Kind, int Result = 0, TSqlFragment? Deciding = null)
    {
        public static readonly Folding None = new(Folds.Never);
    }

    // ---- which result is taken --------------------------------------------------------------------------------------------

    /// <summary>
    /// How the server folds a CASE or IIF (<see cref="Decide"/> for each condition in turn): to the first result whose condition
    /// constants make TRUE, where every one before it they make FALSE or UNKNOWN; to the ELSE where they make all so. A condition
    /// never folded stops it, even after constant ones (observed:
    /// <c>A_case_folds_only_where_its_constants_decide_the_result_every_row_takes</c>: <c>CASE WHEN 1 = 0 THEN … WHEN k.id &gt; 0</c>
    /// is typed over every result). A simple CASE compares its input with each WHEN's value by <c>=</c>. Where the procedure was
    /// made with ANSI_NULLS off nothing is taken as decided, since no folding there was observed.
    /// </summary>
    private Folding CaseFolding(TSqlFragment at) => WithAnsiNulls(CaseFoldingAsWritten(at));

    private Folding CaseFoldingAsWritten(TSqlFragment at)
    {
        IReadOnlyList<BooleanExpression> conditions = at switch
        {
            SearchedCaseExpression searched => [.. searched.WhenClauses.Select(w => w.WhenExpression)],
            SimpleCaseExpression simple => [.. simple.WhenClauses.Select(w => (BooleanExpression)new BooleanComparisonExpression
            {
                ComparisonType = BooleanComparisonType.Equals,
                FirstExpression = simple.InputExpression,
                SecondExpression = w.WhenExpression,
            })],
            IIfCall iif => [iif.Predicate],
            _ => [],
        };
        if (conditions.Count == 0)
            return Folding.None;
        for (var i = 0; i < conditions.Count; i++)
        {
            switch (Decide(conditions[i]))
            {
                case Decided.True:
                    return new Folding(Folds.Known, i, conditions[i]);
                case Decided.Never:
                    return Folding.None;
                case Decided.Maybe:
                    return new Folding(Folds.Maybe, i, conditions[i]);
            }
        }

        return new Folding(Folds.Known, conditions.Count, conditions[^1]);
    }

    /// <summary>
    /// How the server folds <c>COALESCE</c> over <paramref name="arguments"/>: NULL constants first are passed over, and it is
    /// folded to the next argument where that is a literal other than NULL or the only one left; it is never folded where that
    /// argument is never constant, even when a later constant leaves the rest unread. Of NULL constants alone it is folded to the last,
    /// or, where a bare NULL ends the list (<paramref name="endsBare"/>, since <paramref name="arguments"/> leaves those out), has the
    /// type over them all (observed: <c>Coalesce_folds_to_its_first_constant_other_than_null_or_to_its_one_argument_left</c>,
    /// <c>Coalesce_of_only_null_has_the_type_of_its_last_argument_unless_that_is_bare</c>).
    /// </summary>
    private Folding CoalesceFolding(IReadOnlyList<ScalarExpression> arguments, bool endsBare) =>
        endsBare && arguments.All(IsNullConstant) ? Folding.None : WithAnsiNulls(CoalesceFoldingAsWritten(arguments, endsBare));

    private Folding CoalesceFoldingAsWritten(IReadOnlyList<ScalarExpression> arguments, bool endsBare = false)
    {
        var first = arguments.ToList().FindIndex(a => !IsNullConstant(a));
        if (first < 0)
            return new Folding(Folds.Known, arguments.Count - 1, arguments[^1]);
        var argument = arguments[first];
        if ((first == arguments.Count - 1 && !endsBare) || LiteralOf(argument) is ({ } and (IntegerLiteral or NumericLiteral or MoneyLiteral or StringLiteral or BinaryLiteral), _))
            return new Folding(Folds.Known, first, argument);
        return NeverFolded(argument) ? Folding.None : new Folding(Folds.Maybe, first, argument);
    }

    /// <summary>Under ANSI_NULLS off nothing is taken as decided: a result the constants pick may be folded to, or not.</summary>
    private Folding WithAnsiNulls(Folding folding) =>
        ansiNullsOff && folding.Kind == Folds.Known ? new Folding(Folds.Maybe, 0, folding.Deciding) : folding;

    /// <summary>
    /// What constants decide of <paramref name="condition"/> when the server derives a type, by three-valued logic over what
    /// haruspex evaluates exactly (<see cref="CompareConstants"/>): a comparison, <c>BETWEEN</c>, <c>IN</c> over a list and <c>IS NULL</c>,
    /// and <c>NOT</c>, <c>AND</c> and <c>OR</c> of those, where <c>AND</c> with FALSE and <c>OR</c> with TRUE are decided whatever
    /// the other side, if it is never folded or decided too (observed: <c>k.id &gt; 0 OR 1 = 1</c> is folded, and
    /// <c>k.id &gt; 0 AND 1 = 1</c> is not). Anything else is <see cref="Decided.Never"/> where it is never folded
    /// (<see cref="NeverFolded(BooleanExpression)"/>) and <see cref="Decided.Maybe"/> otherwise.
    /// </summary>
    private Decided Decide(BooleanExpression condition) => condition switch
    {
        BooleanParenthesisExpression parenthesis => Decide(parenthesis.Expression),
        BooleanNotExpression not => Opposite(Decide(not.Expression)),
        BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.And } and => BothHold(Decide(and.FirstExpression), Decide(and.SecondExpression)),
        BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.Or } or => EitherHolds(Decide(or.FirstExpression), Decide(or.SecondExpression)),
        BooleanComparisonExpression comparison => CompareConstants(comparison.ComparisonType, comparison.FirstExpression, comparison.SecondExpression),
        BooleanIsNullExpression isNull => isNull.IsNot ? Opposite(IsNullDecided(isNull.Expression)) : IsNullDecided(isNull.Expression),
        BooleanTernaryExpression { TernaryExpressionType: BooleanTernaryExpressionType.Between or BooleanTernaryExpressionType.NotBetween } between =>
            NegatedIf(
                between.TernaryExpressionType == BooleanTernaryExpressionType.NotBetween,
                BothHold(
                    CompareConstants(BooleanComparisonType.GreaterThanOrEqualTo, between.FirstExpression, between.SecondExpression),
                    CompareConstants(BooleanComparisonType.LessThanOrEqualTo, between.FirstExpression, between.ThirdExpression))),
        InPredicate { Subquery: null } inList =>
            NegatedIf(inList.NotDefined, inList.Values.Select(v => CompareConstants(BooleanComparisonType.Equals, inList.Expression, v)).Aggregate(Decided.False, EitherHolds)),
        _ => NeverFolded(condition) ? Decided.Never : Decided.Maybe,
    };

    private static Decided NegatedIf(bool negated, Decided decided) => negated ? Opposite(decided) : decided;

    private static Decided Opposite(Decided decided) => decided switch
    {
        Decided.True => Decided.False,
        Decided.False => Decided.True,
        _ => decided,
    };

    /// <summary>
    /// <c>x AND y</c>: FALSE where either is and the other is not <see cref="Decided.Maybe"/>; TRUE beside a condition never folded
    /// is that condition, never folded; UNKNOWN beside one is not observed, so it may be.
    /// </summary>
    private static Decided BothHold(Decided x, Decided y)
    {
        if ((x == Decided.False && y != Decided.Maybe) || (y == Decided.False && x != Decided.Maybe))
            return Decided.False;
        if (x == Decided.Maybe || y == Decided.Maybe)
            return Decided.Maybe;
        if (x == Decided.Never || y == Decided.Never)
            return (x == Decided.Never ? y : x) is Decided.True or Decided.Never ? Decided.Never : Decided.Maybe;
        return x == Decided.True && y == Decided.True ? Decided.True : Decided.Unknown;
    }

    /// <summary><c>x OR y</c>, as <see cref="BothHold"/> with TRUE and FALSE exchanged.</summary>
    private static Decided EitherHolds(Decided x, Decided y)
    {
        if ((x == Decided.True && y != Decided.Maybe) || (y == Decided.True && x != Decided.Maybe))
            return Decided.True;
        if (x == Decided.Maybe || y == Decided.Maybe)
            return Decided.Maybe;
        if (x == Decided.Never || y == Decided.Never)
            return (x == Decided.Never ? y : x) is Decided.False or Decided.Never ? Decided.Never : Decided.Maybe;
        return x == Decided.False && y == Decided.False ? Decided.False : Decided.Unknown;
    }

    /// <summary>
    /// A comparison the constants decide: UNKNOWN where one side is a NULL constant and the other a literal, a NULL constant or a
    /// table's column (observed: <c>k.id = NULL</c> is folded); and over two exact numbers (integer and decimal literals, and
    /// money literals of at most four places, signed), or two binary literals of one length, what it gives. Literals of other
    /// kinds, money of more places and binary of two lengths are not evaluated (observed: <c>$1.00001 = 1</c> and
    /// <c>0x01 = 0x0100</c> are not folded; a string comparison follows the database's collation).
    /// </summary>
    private Decided CompareConstants(BooleanComparisonType comparison, ScalarExpression first, ScalarExpression second)
    {
        if (IsNullConstant(first) || IsNullConstant(second))
        {
            var other = IsNullConstant(first) ? second : first;
            return IsNullConstant(other) || LiteralOf(other) is not null || Strip(other) is ColumnReferenceExpression { ColumnType: ColumnType.Regular }
                ? Decided.Unknown
                : Decided.Maybe;
        }

        int? order = null;
        if (ExactOf(first) is { } a && ExactOf(second) is { } b)
            order = a.CompareTo(b);
        else if (BytesOf(first) is { } x && BytesOf(second) is { } y && x.Length == y.Length)
            order = x.AsSpan().SequenceCompareTo(y);
        if (order is not { } o)
            return NotNullOperandNeverFolded(first, second) ? Decided.Never : Decided.Maybe;

        var holds = comparison switch
        {
            BooleanComparisonType.Equals => o == 0,
            BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => o != 0,
            BooleanComparisonType.LessThan => o < 0,
            BooleanComparisonType.GreaterThan => o > 0,
            BooleanComparisonType.LessThanOrEqualTo or BooleanComparisonType.NotGreaterThan => o <= 0,
            BooleanComparisonType.GreaterThanOrEqualTo or BooleanComparisonType.NotLessThan => o >= 0,
            _ => (bool?)null,
        };
        return holds switch
        {
            true => Decided.True,
            false => Decided.False,
            null => Decided.Maybe,
        };
    }

    /// <summary><c>x IS NULL</c>: TRUE of a NULL constant, FALSE of a literal other than NULL.</summary>
    private Decided IsNullDecided(ScalarExpression expression)
    {
        if (IsNullConstant(expression))
            return Decided.True;
        if (LiteralOf(expression) is ({ } literal, _) && literal is not NullLiteral)
            return Decided.False;
        return NeverFolded(expression) ? Decided.Never : Decided.Maybe;
    }

    /// <summary>
    /// Whether the server takes <paramref name="expression"/> as a NULL constant when it derives a type: the NULL literal; a cast
    /// or conversion of a NULL constant; a COALESCE of nothing else; a NULLIF whose first argument is one, whatever its second; a CASE
    /// or IIF that constants decide, where the result they pick is one or is absent; <c>ISNULL(NULL, NULL)</c>; and one added
    /// to another or to a literal, as a number (<see cref="IsNumber"/>) or where the callers' sessions are declared to have
    /// <c>CONCAT_NULL_YIELDS_NULL</c> on. <c>ISNULL</c> of a typed NULL, <c>CHOOSE</c>, a subquery, a CASE on a column and NULL added to a column are not, nor are most
    /// that read a type longer than 8,000 bytes, so false is "not known to be" wherever one is written or a column may bring it
    /// (observed: <c>Which_expressions_of_only_null_are_a_null_constant_at_every_level</c>,
    /// <c>A_null_of_a_max_type_is_no_null_constant</c>,
    /// <c>A_null_added_to_a_string_is_the_string_where_concat_null_yields_null_is_off_and_to_a_number_is_null</c>).
    /// </summary>
    private bool IsNullConstant(ScalarExpression expression) => summaries.Folding(ansiNullsOff).NullConstant(expression, IsNullConstantAsWritten);

    private bool IsNullConstantAsWritten(ScalarExpression expression)
    {
        // The large types are looked for last, since that reads everything the expression holds.
        if (!IsSmallNullConstant(expression))
            return false;
        var finder = new LargeTypeFinder();
        expression.Accept(finder);
        return !finder.Found;
    }

    private bool IsSmallNullConstant(ScalarExpression expression) =>
        summaries.Folding(ansiNullsOff).SmallNullConstant(expression, IsSmallNullConstantAsWritten);

    private bool IsSmallNullConstantAsWritten(ScalarExpression expression) => Strip(expression) switch
    {
        NullLiteral or ColumnReferenceExpression => IsNullOrNullColumn(expression),
        CastCall cast => IsSmallNullConstant(cast.Parameter),
        ConvertCall { Style: null } convert => IsSmallNullConstant(convert.Parameter),
        TryCastCall cast => IsSmallNullConstant(cast.Parameter),
        TryConvertCall { Style: null } convert => IsSmallNullConstant(convert.Parameter),
        CoalesceExpression coalesce => coalesce.Expressions.All(IsSmallNullConstant),
        NullIfExpression nullIf => IsSmallNullConstant(nullIf.FirstExpression),
        SearchedCaseExpression searched => PicksNull(searched, [.. searched.WhenClauses.Select(w => w.ThenExpression), searched.ElseExpression]),
        SimpleCaseExpression simple => PicksNull(simple, [.. simple.WhenClauses.Select(w => w.ThenExpression), simple.ElseExpression]),
        IIfCall iif => PicksNull(iif, [iif.ThenExpression, iif.ElseExpression]),
        BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } add when summaries.Session.ConcatNullYieldsNull == true || IsNumber(add) =>
            (IsSmallNullConstant(add.FirstExpression) && IsNullOrLiteral(add.SecondExpression))
            || (IsNullOrLiteral(add.FirstExpression) && IsSmallNullConstant(add.SecondExpression)),
        FunctionCall { CallTarget: null, Parameters: [var value, var replacement] } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsNull =>
            IsNullOrNullColumn(value) && IsNullOrNullColumn(replacement),
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="expression"/> is a number by what it is written with: a numeric literal, a cast to a number, or a sum with
    /// either, since a string or binary value added to a number is converted to one.
    /// </summary>
    private static bool IsNumber(ScalarExpression expression) => Strip(expression) switch
    {
        BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } add => IsNumber(add.FirstExpression) || IsNumber(add.SecondExpression),
        CastCall cast => IsNumberType(cast.DataType),
        TryCastCall cast => IsNumberType(cast.DataType),
        ConvertCall convert => IsNumberType(convert.DataType),
        TryConvertCall convert => IsNumberType(convert.DataType),
        var other => LiteralOf(other) is ({ } and (IntegerLiteral or NumericLiteral or RealLiteral or MoneyLiteral), _),
    };

    private static bool IsNumberType(DataTypeReference type) => type is SqlDataTypeReference
    {
        SqlDataTypeOption: SqlDataTypeOption.TinyInt or SqlDataTypeOption.SmallInt or SqlDataTypeOption.Int or SqlDataTypeOption.BigInt
            or SqlDataTypeOption.Decimal or SqlDataTypeOption.Numeric or SqlDataTypeOption.SmallMoney or SqlDataTypeOption.Money
            or SqlDataTypeOption.Real or SqlDataTypeOption.Float,
    };

    private bool IsNullOrLiteral(ScalarExpression expression) => LiteralOf(expression) is not null || IsSmallNullConstant(expression);

    /// <summary>
    /// Whether constants decide which of <paramref name="results"/> every row takes, and that is a NULL constant, as an absent ELSE is.
    /// The others must be NULL constants or literals too: a column's type may be a large one, which the CASE would take.
    /// </summary>
    private bool PicksNull(ScalarExpression at, List<ScalarExpression?> results) =>
        CaseFolding(at) is { Kind: Folds.Known, Result: var index }
        && (results.ElementAtOrDefault(index) is not { } picked || IsSmallNullConstant(picked))
        && results.All(r => r is null || IsNullOrLiteral(r));

    /// <summary>Whether a fragment names a type that may be longer than 8,000 bytes (max, xml, json, text, a user's own), or holds a literal that may be.</summary>
    private sealed class LargeTypeFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(DataTypeReference node) => Found |= node is not SqlDataTypeReference type || !IsSmall(type);

        private static bool IsSmall(SqlDataTypeReference type) => type.Parameters.All(p => p is not MaxLiteral) && type.SqlDataTypeOption
            is SqlDataTypeOption.Bit or SqlDataTypeOption.TinyInt or SqlDataTypeOption.SmallInt or SqlDataTypeOption.Int or SqlDataTypeOption.BigInt
            or SqlDataTypeOption.Decimal or SqlDataTypeOption.Numeric or SqlDataTypeOption.SmallMoney or SqlDataTypeOption.Money or SqlDataTypeOption.Real or SqlDataTypeOption.Float
            or SqlDataTypeOption.Date or SqlDataTypeOption.Time or SqlDataTypeOption.SmallDateTime or SqlDataTypeOption.DateTime or SqlDataTypeOption.DateTime2 or SqlDataTypeOption.DateTimeOffset
            or SqlDataTypeOption.Char or SqlDataTypeOption.VarChar or SqlDataTypeOption.NChar or SqlDataTypeOption.NVarChar
            or SqlDataTypeOption.Binary or SqlDataTypeOption.VarBinary or SqlDataTypeOption.UniqueIdentifier;

        public override void Visit(Literal node) => Found |= node.Value?.Length > 4000;
    }

    /// <summary>
    /// An integer or decimal literal of at most 38 digits, or a money literal of at most four places, signed, as an exact
    /// number; null for anything else.
    /// </summary>
    private static ExactDecimal? ExactOf(ScalarExpression expression)
    {
        if (LiteralOf(expression) is not ({ } literal, var negative))
            return null;
        var text = literal switch
        {
            IntegerLiteral or NumericLiteral => literal.Value,
            MoneyLiteral when literal.Value.StartsWith('$') => literal.Value[1..],
            _ => null,
        };
        if (text is null || !ExactDecimal.TryParse(text, out var number) || number.IntegerDigits + number.Scale > 38)
            return null;
        if (literal is MoneyLiteral && number.Scale > 4)
            return null;
        return negative ? number.Negate() : number;
    }

    /// <summary>The bytes of a binary literal, unsigned, of an even count of hexadecimal digits; null for anything else.</summary>
    private static byte[]? BytesOf(ScalarExpression expression)
    {
        if (LiteralOf(expression) is not (BinaryLiteral literal, false) || literal.Value.Length % 2 != 0)
            return null;
        var hex = literal.Value[2..];
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i]))
                return null;
        }

        return bytes;
    }

    // ---- what is never folded ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether the server never folds <paramref name="expression"/> to a constant when it derives a type: a column, a variable
    /// or a subquery, and any operator, cast or function over one, NULL beside it or not, an aggregate or a window function;
    /// ISNULL and NULLIF whose first argument is never folded, and a CASE, IIF or COALESCE never folded (observed:
    /// <c>A_case_folds_only_where_its_constants_decide_the_result_every_row_takes</c>, <c>k.id * 0</c>, <c>k.id + NULL</c>,
    /// <c>LEN(k.kind_name)</c>, <c>ISNULL(k.qty, 1)</c>, <c>NULLIF(k.id, NULL)</c>). CHOOSE is never folded only where its
    /// index isn't: it picks a value by a number, which may be a literal. A scalar function the server inlines is never folded
    /// only where what it returns isn't (<see cref="MayFoldInlined"/>). Wider than <see cref="NeverConstant(ScalarExpression)"/>,
    /// which an int's digits rest on.
    /// </summary>
    private bool NeverFolded(ScalarExpression expression) => summaries.Folding(ansiNullsOff).NeverFolded(expression, NeverFoldedAsWritten);

    private bool NeverFoldedAsWritten(ScalarExpression expression) => Strip(expression) switch
    {
        ColumnReferenceExpression { ColumnType: ColumnType.Regular } => !IsNullOrNullColumn(expression),
        ScalarSubquery => true,
        VariableReference variable => InlinedAs(variable) == InlinedVariable.NeverFolded,
        BinaryExpression binary => NeverFolded(binary.FirstExpression) || NeverFolded(binary.SecondExpression),
        UnaryExpression unary => NeverFolded(unary.Expression),
        CastCall cast => NeverFolded(cast.Parameter),
        ConvertCall convert => NeverFolded(convert.Parameter),
        TryCastCall cast => NeverFolded(cast.Parameter),
        TryConvertCall convert => NeverFolded(convert.Parameter),
        ParseCall parse => NeverFolded(parse.StringValue) || (parse.Culture is { } culture && NeverFolded(culture)),
        TryParseCall parse => NeverFolded(parse.StringValue) || (parse.Culture is { } culture && NeverFolded(culture)),
        AtTimeZoneCall atTimeZone => NeverFolded(atTimeZone.DateValue) || NeverFolded(atTimeZone.TimeZone),
        NullIfExpression nullIf => NeverFolded(nullIf.FirstExpression),
        CoalesceExpression coalesce => CoalesceFoldingAsWritten([.. coalesce.Expressions]).Kind == Folds.Never,
        SearchedCaseExpression or SimpleCaseExpression or IIfCall => CaseFoldingAsWritten(Strip(expression)).Kind == Folds.Never,
        LeftFunctionCall left => left.Parameters.Any(NeverFolded),
        RightFunctionCall right => right.Parameters.Any(NeverFolded),
        FunctionCall { OverClause: not null } => true,
        FunctionCall call when IsAggregate(call) || IsGraphPathAggregate(call) => true,
        FunctionCall { CallTarget: null } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.Choose =>
            call.Parameters.Count > 0 && NeverFolded(call.Parameters[0]),
        FunctionCall call => CalledWhileInlined(call) || (call.Parameters.Any(NeverFolded) && !MayFoldInlined(call)),
        _ => false,
    };

    /// <summary>
    /// Whether the server never folds <paramref name="condition"/> to TRUE or FALSE when it derives a type: a comparison, <c>IS
    /// NULL</c>, <c>IN</c> a list or <c>BETWEEN</c> over a value never folded (<see cref="NeverFolded(ScalarExpression)"/>) and
    /// others never folded or literals other than NULL; <c>LIKE</c>, <c>REGEXP_LIKE</c> and <c>IS [NOT] DISTINCT FROM</c> with any
    /// operand never folded, NULL beside it or not; any predicate over a subquery (<c>EXISTS</c>, <c>IN</c>, <c>ANY</c>, <c>ALL</c>),
    /// even of constants; a full-text predicate; and <c>NOT</c>, <c>AND</c> and <c>OR</c> of such conditions (observed:
    /// <c>A_predicate_over_a_column_a_variable_or_a_subquery_never_folds</c> and
    /// <c>Regexp_like_over_a_column_or_a_variable_never_folds</c>).
    /// </summary>
    private bool NeverFolded(BooleanExpression condition) => condition switch
    {
        BooleanParenthesisExpression parenthesis => NeverFolded(parenthesis.Expression),
        BooleanNotExpression not => NeverFolded(not.Expression),
        BooleanBinaryExpression binary => NeverFolded(binary.FirstExpression) && NeverFolded(binary.SecondExpression),
        BooleanComparisonExpression comparison => NotNullOperandNeverFolded(comparison.FirstExpression, comparison.SecondExpression),
        BooleanIsNullExpression isNull => NeverFolded(isNull.Expression),
        InPredicate { Subquery: not null } or SubqueryComparisonPredicate or ExistsPredicate => true,
        InPredicate inList => NeverFolded(inList.Expression) && inList.Values.All(NeverFoldedOrNotNullLiteral),
        LikePredicate like => NeverFolded(like.FirstExpression) || NeverFolded(like.SecondExpression)
            || (like.EscapeExpression is { } escape && NeverFolded(escape)),
        RegexpLikePredicate regexp => NeverFolded(regexp.Text) || NeverFolded(regexp.Pattern) || (regexp.Flags is { } flags && NeverFolded(flags)),
        DistinctPredicate distinct => NeverFolded(distinct.FirstExpression) || NeverFolded(distinct.SecondExpression),
        BooleanTernaryExpression between => NeverFolded(between.FirstExpression) && NeverFoldedOrNotNullLiteral(between.SecondExpression)
            && NeverFoldedOrNotNullLiteral(between.ThirdExpression),

        // Not observed: the test server has no full-text search. Its first operand is always a table's columns, never a
        // constant, so the type over every result, as for every CASE before folding was modelled, is the only one it can have.
        FullTextPredicate => true,
        _ => false,
    };

    private bool NotNullOperandNeverFolded(ScalarExpression first, ScalarExpression second) =>
        NeverFoldedOrNotNullLiteral(first) && NeverFoldedOrNotNullLiteral(second) && (NeverFolded(first) || NeverFolded(second));

    /// <summary>
    /// A value never folded, a literal other than NULL, or a CAST or CONVERT of one: an operand that can't make a comparison with a
    /// value never folded fold (observed: <c>@b &gt; CAST(1 AS bit)</c> is not folded).
    /// </summary>
    private bool NeverFoldedOrNotNullLiteral(ScalarExpression expression) =>
        NeverFolded(expression) || TimeWhileInlined(expression) || Strip(expression) switch
        {
            VariableReference variable => InlinedAs(variable) == InlinedVariable.NotNullLiteral,
            CastCall cast => NotNullLiteral(cast.Parameter),
            ConvertCall { Style: null } convert => NotNullLiteral(convert.Parameter),
            var other => NotNullLiteral(other),
        };

    // ---- which type it takes -------------------------------------------------------------------------------------------

    /// <summary>
    /// The type of a CASE, IIF or COALESCE over <paramref name="results"/> (each one's expression, and its value, null for the NULL
    /// literal), whose type over every result is <paramref name="combined"/>, as it folds: the type of the result taken
    /// (<see cref="KeptType"/>), or, where the server may fold, the one type every outcome gives, or null and why where they differ.
    /// </summary>
    private (ScalarType? Type, string? Why) FoldedType(Folding folding, List<(ScalarExpression Expression, Value? Value)> results, ScalarType combined, ReadScope scope)
    {
        if (folding.Kind == Folds.Never)
            return (combined, null);
        var certain = results.Where(r => r.Value is { } v && TypeOf(v) is { IsString: true }).All(r => PlainCollation(r.Expression, scope));
        IEnumerable<ScalarType> Taken(int index) =>
            index < results.Count && results[index].Value is { } value && TypeOf(value) is { } own ? KeptType(own, combined, certain) : [combined];

        var outcomes = folding.Kind == Folds.Known
            ? [.. Taken(folding.Result)]
            : Enumerable.Range(folding.Result, Math.Max(0, results.Count - folding.Result) + 1).SelectMany(Taken).Append(combined).Distinct().ToList();
        outcomes = [.. outcomes.Distinct()];
        if (outcomes.Count == 1)
            return (outcomes[0], null);
        var types = string.Join(" or ", outcomes.Select(t => t.Text));
        if (folding.Kind == Folds.Known)
            return (null, $"SQL Server folds it to {Text(results[folding.Result].Expression)}, which keeps its own type only where its collation is the other results' (observed), and haruspex doesn't follow collations through expressions: it is {types}.");
        var deciding = folding.Deciding!; // Never null: a Folding that may fold names the condition or argument that decides it.
        return (null, $"its type depends on whether SQL Server folds {Text(deciding)} to a constant when it derives the type, which haruspex doesn't work out: it is {types}.");
    }

    /// <summary>
    /// The type of a result <paramref name="own"/> the server folds to, where the type over every result is
    /// <paramref name="combined"/>: its own where converting it changes nothing, the combined type otherwise. Nothing changes from
    /// a string or binary value (fixed or varying) to a varying type of its kind (national or not), not max, at least as long, nor
    /// from a decimal to one of the same precision and scale, named either way (observed:
    /// <c>A_folded_string_or_binary_keeps_its_own_length_beside_a_longer_varying_one_of_its_kind</c>,
    /// <c>A_folded_fixed_length_string_or_binary_keeps_its_type_beside_a_varying_one</c>,
    /// <c>A_folded_decimal_keeps_its_own_name_beside_a_numeric_of_the_same_digits</c>); padding, national text, max, a collation,
    /// other digits or another type do (<c>A_folded_result_takes_the_type_over_every_result_where_converting_it_changes_the_value</c>).
    /// A string whose collation may differ from the other results' (<paramref name="collationCertain"/> false) may be either.
    /// </summary>
    private static IEnumerable<ScalarType> KeptType(ScalarType own, ScalarType combined, bool collationCertain)
    {
        if (own == combined)
            return [combined];
        if (own.IsDecimal && combined.IsDecimal && own.Precision == combined.Precision && own.Scale == combined.Scale)
            return [own];
        var lengthOnly = combined.IsVarying && !combined.IsMax && !own.IsMax && own.Length <= combined.Length;
        if (lengthOnly && own.IsBinary && combined.IsBinary)
            return [own];
        if (lengthOnly && own.IsString && combined.IsString && own.IsNational == combined.IsNational)
            return collationCertain ? [own] : [own, combined];
        return [combined];
    }

    /// <summary>
    /// Whether every string <paramref name="expression"/> reads is of the database's default collation, as the server derives
    /// it: no <c>COLLATE</c>, and every column a permanent table's declared without one. A variable, a parameter and a literal
    /// take the database's default. One that holds a query isn't known to be: its names and its stars are read in that query's own scope
    /// (observed: <c>parameter_inner_name</c> and the forms after it in JsonTextCutObservationTests).
    /// </summary>
    private bool PlainCollation(ScalarExpression expression, ReadScope scope)
    {
        var finder = new CollationFinder(ofResult: false);
        expression.Accept(finder);
        return !finder.Collated && !finder.HoldsQuery && finder.Columns.All(c => binder.Resolve(c, scope.Bound) is TableColumn column && IsPlain(column));
    }

    /// <summary>Whether a column is a permanent table's, declared without a collation, and so of the database's. A computed one's is its expression's.</summary>
    private static bool IsPlain(TableColumn column) => column.Column is { Collation: null, IsComputed: false } && !column.Table.Name.Name.StartsWith('#');

    /// <summary>Every column reference in an expression, whether any part of it is under <c>COLLATE</c>, and whether it holds a query.</summary>
    /// <param name="ofResult">
    /// Whether to read only what may give the expression its collation. What a <c>CASE</c> or an <c>IIF</c> tests gives none (observed:
    /// A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow), and a subquery is put in <see cref="Subqueries"/>, unread.
    /// </param>
    private sealed class CollationFinder(bool ofResult) : TSqlFragmentVisitor
    {
        /// <summary>The outermost subqueries that may give the expression its collation.</summary>
        public List<ScalarSubquery> Subqueries { get; } = [];

        public List<ColumnReferenceExpression> Columns { get; } = [];

        /// <summary>Every collation a <c>COLLATE</c> names.</summary>
        public List<string> Collations { get; } = [];

        public bool Collated => Collations.Count > 0;

        public bool HoldsQuery { get; private set; }

        /// <summary>The parts of a date among <see cref="Columns"/> (<c>month</c>), which are written as a column is.</summary>
        public List<ColumnReferenceExpression> DateParts { get; } = [];

        public override void Visit(FunctionCall node)
        {
            if (node.Parameters is [ColumnReferenceExpression part, ..] && BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Scalar) is { } function && TakePart.Contains(function))
                DateParts.Add(part);
        }

        public override void Visit(ColumnReferenceExpression node) => Columns.Add(node);

        public override void Visit(QueryExpression node) => HoldsQuery = true;

        public override void ExplicitVisit(ScalarSubquery node)
        {
            if (!ofResult)
            {
                base.ExplicitVisit(node);
                return;
            }

            Visit((PrimaryExpression)node);
            Subqueries.Add(node);
        }

        public override void ExplicitVisit(SearchedCaseExpression node) => Results(node, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(SimpleCaseExpression node) => Results(node, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(IIfCall node) => Results(node, () => base.ExplicitVisit(node));

        /// <summary>Visits the results of a <c>CASE</c> or an <c>IIF</c>, or with <paramref name="whole"/> all of it.</summary>
        private void Results(PrimaryExpression node, Action whole)
        {
            if (!ofResult)
            {
                whole();
                return;
            }

            Visit(node);
            foreach (var result in OperandCollations.ResultsOf(node))
                result?.Accept(this);
        }

        public override void Visit(PrimaryExpression node)
        {
            if (node.Collation is { } collation)
                Collations.Add(collation.Value);
        }
    }
}

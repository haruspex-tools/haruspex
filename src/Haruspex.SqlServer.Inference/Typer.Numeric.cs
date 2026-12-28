using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// AVG, the statistical aggregates and the numeric functions, RAND among them. Decimal arithmetic itself is in ScalarType.cs. README.md
// in this folder ("Decimal arithmetic", "Numeric functions") gives the rules and the observations they rest on
// (NumericObservationTests in the differential tests).
internal sealed partial class Typer
{
    /// <summary>
    /// The reason a value outside a math function's domain gives NULL: none when the callers' sessions make it an error, as for
    /// an overflow (<see cref="SessionOptions.OverflowIsAnError"/>, observed for SQRT of a negative).
    /// </summary>
    private EquatableArray<IrNullReason> Domain(TSqlFragment at) =>
        summaries.Session.OverflowIsAnError ? [] : [new IrNullReason(IrNullRule.DomainError, At(at).ToString())];

    // ---- AVG and the statistical aggregates ---------------------------------------------------------------------------

    /// <summary>
    /// The type AVG gives a value of this type, with a window too: int for an integer narrower than bigint, bigint,
    /// decimal(38, max(s, 6)) of the argument's name, money, float; null for a bit, which is an error (observed:
    /// Avg_is_typed_by_its_argument_with_or_without_a_window).
    /// </summary>
    private static ScalarType? AvgType(ScalarType of) => of switch
    {
        { IsInteger: true } when of.Type == BuiltInType.BigInt => ScalarType.Of(BuiltInType.BigInt),
        { IsInteger: true } => ScalarType.Of(BuiltInType.Int),
        { IsDecimal: true } d => new ScalarType(d.Type, Precision: 38, Scale: Math.Max(d.Scale, 6)),
        { IsMoney: true } => ScalarType.Of(BuiltInType.Money),
        { IsApproximate: true } => ScalarType.Of(BuiltInType.Float),
        _ => null,
    };

    /// <summary>
    /// Whether AVG or SUM of a value of this type may overflow: both sum in the argument's widened type (two ints overflow AVG's
    /// int; observed: Avg_is_null_over_no_rows_and_overflows_as_sum_does), except a decimal of at most 19 digits, by the argument
    /// <see cref="Sum"/> gives. AVG's scale of at least 6 leaves 32 integer digits, which hold a 19-digit decimal's average; a
    /// decimal of 38 digits overflows it (observed).
    /// </summary>
    private static bool SumMayOverflow(ScalarType of) => of is not { IsDecimal: true, Precision: <= 19 };

    /// <summary>
    /// <c>AVG(x)</c> and <c>STDEV</c>, <c>STDEVP</c>, <c>VAR</c>, <c>VARP</c> as aggregates: NULL over no rows without GROUP BY
    /// (<c>empty-aggregate</c>) and when every value is (the argument's reasons), as SUM is; the sample forms also over a single
    /// value (<c>too-few-values</c>, with GROUP BY too). HAVING comparing one proves it, as for any aggregate. The statistics are
    /// float, and overflow only over a float, whose squares can pass float's range; an exact type's or a real's cannot
    /// (observed: The_statistical_aggregates_overflow_only_over_float).
    /// </summary>
    private Value Average(FunctionCall call, ReadScope scope, BuiltInFunction function)
    {
        var name = function.Name;
        var argument = Expression(call.Parameters[0], scope.InAggregate());
        if (argument.Shape is UnknownShape)
            return argument;
        if (argument.IsLiveJson || TypeOf(argument) is not { } of || Statistic(function == AggregateFunctions.Avg, of) is not var (type, overflows))
            return NotModelled(call, $"{name.ToUpperInvariant()} of a value of this type is not modelled.");
        if (ProvedAggregate(call, scope))
            return Typed(type, [], call);

        EquatableArray<IrNullReason> because = [.. argument.NullableBecause, .. Aggregate(call, scope)];
        if (function == AggregateFunctions.Stdev || function == AggregateFunctions.Var)
            because = NullReasons.Join(because, [new IrNullReason(IrNullRule.TooFewValues, At(call).ToString())]);
        return Typed(type, NullReasons.Join(because, [.. overflows ? Overflow(call) : [], .. AverageRounds(function == AggregateFunctions.Avg, of) ? PrecisionLoss(call) : []]), call);
    }

    /// <summary>
    /// Whether AVG of a value of this type rounds, so that NUMERIC_ROUNDABORT sees it: over any decimal, exact or not, one
    /// value or many, whatever its places, with a window too; over money or an integer, never (observed:
    /// A_loss_of_precision_is_null_when_numeric_roundabort_is_on_and_ansi_warnings_and_arithabort_are_off). The statistics
    /// are float.
    /// </summary>
    private static bool AverageRounds(bool average, ScalarType of) => average && of.IsDecimal;

    /// <summary>The type of AVG or a statistic of a value of this type, and whether it may overflow; null when not a number.</summary>
    private static (ScalarType Type, bool Overflows)? Statistic(bool average, ScalarType of)
    {
        if (average)
            return AvgType(of) is { } type ? (type, SumMayOverflow(of)) : null;
        return of.IsNumber ? (ScalarType.Of(BuiltInType.Float), of.Type == BuiltInType.Float) : null;
    }

    // ---- numeric functions --------------------------------------------------------------------------------------------

    /// <summary>
    /// The type ROUND, ABS, SIGN, FLOOR, CEILING and POWER give an argument of this type, where the decimal is the argument's own
    /// and each function then changes it: tinyint and smallint give int, int and bigint themselves, money and smallmoney money,
    /// float, real and bit float (observed: Round_floor_ceiling_abs_and_sign_are_typed_by_their_argument,
    /// Power_is_typed_by_its_first_argument_and_the_others_are_float).
    /// </summary>
    private static ScalarType? FunctionType(ScalarType of) => of switch
    {
        { IsInteger: true } when of.Type == BuiltInType.BigInt => ScalarType.Of(BuiltInType.BigInt),
        { IsInteger: true } => ScalarType.Of(BuiltInType.Int),
        { IsDecimal: true } => of,
        { IsMoney: true } => ScalarType.Of(BuiltInType.Money),
        { IsApproximate: true } or { IsBit: true } => ScalarType.Of(BuiltInType.Float),
        _ => null,
    };

    /// <summary>The value of a whole-number literal, through parentheses and signs; null for anything else.</summary>
    private static int? WholeOf(ScalarExpression expression) =>
        LiteralOf(expression) is ({ } literal and IntegerLiteral, var negative) && int.TryParse(literal.Value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? negative ? -n : n
            : null;

    /// <summary>A numeric function's argument: its value, and its type when it is a number or a bit.</summary>
    private (Value Value, ScalarType? Type) NumberArgument(ScalarExpression expression, ReadScope scope)
    {
        var value = Expression(expression, scope);
        return (value, value.Shape is UnknownShape || value.IsLiveJson ? null : TypeOf(value) is { } t && (t.IsNumber || t.IsBit) ? t : null);
    }

    /// <summary>
    /// A numeric function's call once its arguments are read: its first argument's type, the type the function gives a value of
    /// it, and the reasons it may be NULL so far.
    /// </summary>
    private sealed record NumberCall(FunctionCall Call, ScalarType Type, ScalarType Result, EquatableArray<IrNullReason> Because);

    /// <summary>
    /// <c>ROUND</c>, <c>FLOOR</c>, <c>CEILING</c>, <c>ABS</c>, <c>SIGN</c>, <c>POWER</c>, <c>SQUARE</c>, <c>EXP</c>, <c>SQRT</c>,
    /// <c>LOG</c> and <c>LOG10</c>: their arguments read alike, then typed by <paramref name="typing"/>. Each argument after the
    /// first makes the result NULL when it is, except ROUND's third (observed: a NULL third argument rounds), so
    /// <paramref name="onlyTheSecondCounts"/>. A NULL first argument, or a NULL length of ROUND's, is a float to each (<see cref="FloatOfNull"/>).
    /// </summary>
    private Value Numeric(FunctionCall call, ReadScope scope, Func<NumberCall, Value> typing, bool onlyTheSecondCounts = false)
    {
        var p = call.Parameters;
        var (value, type) = NumberArgument(p[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (type is null || FunctionType(type) is not { } result)
            return NotModelled(call, "an argument of this type is not modelled.");

        var (others, unknown) = Arguments(p.Skip(1), scope);
        if (unknown is not null)
            return unknown;
        if (others.Select((o, i) => o.IsLiveJson ? null : TypeOf(o)).Any(t => t is not ({ IsNumber: true } or { IsBit: true })))
            return NotModelled(call, "an argument of this type is not modelled.");
        var counted = onlyTheSecondCounts ? others.Take(1) : others;
        if (IsNullLiteral(p[0]) || (onlyTheSecondCounts && IsNullLiteral(p[1])))
            return Typed(ScalarType.Of(BuiltInType.Float), NullReasons.Join(value.NullableBecause, Reasons(counted)), call);
        return typing(new NumberCall(call, type, result, NullReasons.Join(value.NullableBecause, Reasons(counted))));
    }

    private EquatableArray<IrNullReason> With(NumberCall n, bool overflows, bool domain = false) =>
        NullReasons.Join(n.Because, [.. overflows ? Overflow(n.Call) : [], .. domain ? Domain(n.Call) : []]);

    private Value Round(NumberCall n) => Typed(n.Result, With(n, RoundMayOverflow(n.Type, n.Call.Parameters)), n.Call);

    // FLOOR and CEILING keep a decimal's precision with no places, which always holds the result (CEILING of decimal(2,2) is 1);
    // money at its extremes does not.
    private Value FloorOrCeiling(NumberCall n) =>
        Typed(n.Result.IsDecimal ? n.Result with { Scale = 0 } : n.Result, With(n, n.Type.Type == BuiltInType.Money), n.Call);

    // ABS of the least int, bigint or money overflows; tinyint and smallint become int, and a decimal is symmetric.
    private Value Abs(NumberCall n) => Typed(n.Result, With(n, n.Type.Type.IsAnyOf(BuiltInType.Int, BuiltInType.BigInt, BuiltInType.Money)), n.Call);

    /// <summary>
    /// The compatibility level from which <c>SIGN</c> of a <c>decimal(38,38)</c> reads every place. Below it the server first
    /// rounds the argument to the result's type, <c>decimal(38,37)</c>, a place fewer, so with NUMERIC_ROUNDABORT on it is an
    /// error, or NULL where ANSI_WARNINGS and ARITHABORT are both off, whatever the value (observed:
    /// <c>Sign_of_a_decimal_of_38_places_rounds_it_below_level_130</c>).
    /// </summary>
    private const int SignReadsEveryPlaceLevel = 130;

    // SIGN gives -1, 0 or 1: a decimal of places only gains an integer digit to hold 1, within 38, where it loses a place.
    private Value Sign(NumberCall n)
    {
        if (!n.Result.IsDecimal || n.Result.Precision != n.Result.Scale)
            return Typed(n.Result, n.Because, n.Call);
        var result = n.Result with { Precision = Math.Min(n.Result.Precision + 1, 38), Scale = Math.Min(n.Result.Scale, 37) };
        var rounds = result.Scale < n.Result.Scale && model.CompatibilityLevel is not >= SignReadsEveryPlaceLevel;
        return Typed(result, NullReasons.Join(n.Because, rounds ? PrecisionLoss(n.Call) : []), n.Call);
    }

    // SQUARE of an exact type or a real is far within float's range (10^76 at most); of a float it can pass it.
    private Value Square(NumberCall n) => Typed(ScalarType.Of(BuiltInType.Float), With(n, n.Type.IsApproximate && n.Type.Type == BuiltInType.Float), n.Call);

    // EXP passes float's range past e^709: an argument below 709 cannot, a tinyint, a bit or a decimal of at most two integer digits.
    private Value Exp(NumberCall n) =>
        Typed(ScalarType.Of(BuiltInType.Float), With(n, !(n.Type.Type.IsAnyOf(BuiltInType.TinyInt, BuiltInType.Bit) || (n.Type.IsDecimal && n.Type.Precision - n.Type.Scale <= 2))), n.Call);

    // SQRT of a negative is outside its domain, which a tinyint or a bit cannot be; LOG and LOG10 of 0 can be.
    private Value Sqrt(NumberCall n) => Typed(ScalarType.Of(BuiltInType.Float), With(n, false, !n.Type.Type.IsAnyOf(BuiltInType.TinyInt, BuiltInType.Bit)), n.Call);

    private Value Log(NumberCall n) => Typed(ScalarType.Of(BuiltInType.Float), With(n, false, domain: true), n.Call);

    // SIN, COS, TAN and ATAN give a float of any number. ASIN and ACOS outside -1 to 1, COT of 0 and ATN2 of 0 and 0 are outside
    // their domain, which a bit can't be for ASIN and ACOS, though it can for COT (0); COT of a float near 0 may pass float's range (observed:
    // The_trigonometric_functions_and_pi_are_float_and_null_only_outside_their_domain_under_the_callers_options).
    private Value Trigonometric(NumberCall n, bool domain, bool overflow = false, bool bitInDomain = false) =>
        Typed(ScalarType.Of(BuiltInType.Float), With(n, overflow && n.Type.Type == BuiltInType.Float, domain && !(bitInDomain && n.Type.IsBit)), n.Call);

    // DEGREES and RADIANS keep an integer's type, int below bigint, and give a float of a float, a real or a bit; DEGREES of an
    // int, a bigint or a float may overflow (observed: Degrees_and_radians_keep_an_integers_type_or_a_floats_and_degrees_may_overflow).
    // A decimal or numeric of scale s gives its own type of precision 38 and scale s or 18, whichever is more, and money and
    // smallmoney give money (observed: Degrees_and_radians_of_a_decimal_widen_it_to_38_digits_and_of_money_give_money_and_either_may_overflow).
    // The value is computed through float and rounded to the result's places, which no option makes an error, NUMERIC_ROUNDABORT
    // included, so only overflow can make it NULL: see AngleMayOverflow.
    private Value Angle(NumberCall n, bool degrees)
    {
        if (n.Type.IsDecimal)
        {
            var widened = n.Type with { Precision = 38, Scale = Math.Max(n.Type.Scale, 18) };
            return Typed(widened, With(n, AngleMayOverflow(n.Type, widened, degrees)), n.Call);
        }

        if (n.Type.IsMoney)
            return Typed(ScalarType.Of(BuiltInType.Money), With(n, degrees && n.Type.Type == BuiltInType.Money), n.Call);
        var result = n.Type.IsApproximate || n.Type.IsBit ? ScalarType.Of(BuiltInType.Float)
            : n.Type.Type == BuiltInType.BigInt ? ScalarType.Of(BuiltInType.BigInt) : ScalarType.Of(BuiltInType.Int);
        return Typed(result, With(n, degrees && n.Type.Type.IsAnyOf(BuiltInType.Int, BuiltInType.BigInt, BuiltInType.Float)), n.Call);
    }

    /// <summary>
    /// Whether DEGREES or RADIANS of a decimal may overflow the type it widens to: DEGREES multiplies by about 57.3, which can need
    /// two integer digits more than the argument has, and RADIANS divides by it, which needs at least one fewer; the widened scale
    /// leaves the result 38 less its scale. So DEGREES overflows decimal(19,0) and not decimal(18,0), RADIANS decimal(22,0) and
    /// not decimal(21,0) (observed). Money's end overflows under DEGREES; smallmoney's doesn't reach money's.
    /// </summary>
    private static bool AngleMayOverflow(ScalarType argument, ScalarType widened, bool degrees)
    {
        var integerDigits = argument.Precision - argument.Scale;
        var room = widened.Precision - widened.Scale;
        return degrees ? room < integerDigits + 2 : room < integerDigits - 1;
    }

    /// <summary>
    /// Whether <c>ROUND(x, n [, f])</c> may overflow: it truncates when f is a literal other than 0, which cannot; otherwise it
    /// may carry into a digit x's type lacks (ROUND(9.5, 0) is 10.0, observed:
    /// Round_overflows_when_it_carries_into_a_digit_its_type_lacks_unless_it_truncates), unless n is a literal leaving every
    /// place x has, or x becomes a wider type (tinyint and smallint int, real and bit float, smallmoney money), or x is money
    /// rounded to 2 places.
    /// </summary>
    private static bool RoundMayOverflow(ScalarType type, IList<ScalarExpression> p)
    {
        if (p.Count == 3 && WholeOf(p[2]) is { } truncate && truncate != 0)
            return false;
        var places = WholeOf(p[1]);
        return type switch
        {
            _ when type.Type.IsAnyOf(BuiltInType.TinyInt, BuiltInType.SmallInt, BuiltInType.Real, BuiltInType.Bit, BuiltInType.SmallMoney) => false,
            { IsDecimal: true } d => !(places >= d.Scale),
            // money's ends are ±922337203685477.58xx with .5807 and .5808 below .585, so rounding to 2 places never carries past
            // them; to 3, 1 or 0 places it can (observed).
            _ when type.Type == BuiltInType.Money => places is not (>= 4 or 2),
            _ => !(places >= 0),
        };
    }

    /// <summary>
    /// <c>POWER(x, y)</c>, x's type (a decimal as decimal(38, s)), computed in float: it may overflow its type, divide by zero (0
    /// to a negative power) or be outside its domain (a negative to a fractional power), each NULL under the caller's options
    /// (observed: Power_computes_in_float_and_overflows_or_divides_by_zero_as_its_type_allows). A whole literal exponent n of at
    /// least 0 leaves only the overflow, which cannot happen when x's integer digits n times over stay below what the type holds:
    /// 38 less the scale for a decimal, 10 digits for int, 19 for bigint (strictly, since float rounds the value); a bit's 0 or 1
    /// never does.
    /// </summary>
    private Value Power(NumberCall power)
    {
        var (call, type, result, because) = power;
        var typed = result.IsDecimal ? result with { Precision = 38 } : result;
        if (WholeOf(call.Parameters[1]) is not { } n)
            return Typed(typed, NullReasons.Join(because, [.. Overflow(call), .. Domain(call)]), call);
        if (n < 0)
            return Typed(typed, NullReasons.Join(because, Overflow(call)), call);
        var fits = type switch
        {
            { IsDecimal: true } d => (d.Precision - d.Scale) * n < 38 - d.Scale,
            { IsInteger: true } => type.IntegerDigits * n < result.IntegerDigits,
            { IsBit: true } => true,
            _ => false,
        };
        return Typed(typed, fits ? because : NullReasons.Join(because, Overflow(call)), call);
    }

    /// <summary>
    /// <c>RAND([seed])</c>: float, NULL only when the seed is. The seed is converted to int, so one that may be past int's range
    /// overflows: an error by default, NULL under the caller's options (observed:
    /// Rand_is_a_float_null_only_for_a_null_seed_or_one_that_overflows_int). A seed that doesn't convert to
    /// int implicitly the server refuses. Its values are from 0 and below 1, which is not claimed: an IR bound below 1 is exact,
    /// but FOR JSON writes a float with 16 significant digits, which may round a value below 1 up to it, and an inclusive 1 is
    /// not what the engine states. It reads more than its arguments (<see cref="FunctionTyping.ReadsOnlyItsArguments"/>), and the
    /// server computes it once for each call in a query (Rand_is_computed_once_for_each_call_in_a_query_not_for_each_row), so it
    /// is never a value computed again after a filter (<see cref="Evaluations"/>).
    /// </summary>
    private Value Rand(FunctionCall call, ReadScope scope)
    {
        var floating = ScalarType.Of(BuiltInType.Float);
        if (call.Parameters.Count == 0)
            return Typed(floating, [], call);
        var seed = Expression(call.Parameters[0], scope);
        if (seed.Shape is UnknownShape)
            return seed;
        if (TypeOf(seed) is not { } type || ConversionChart.Of(type.Type, BuiltInType.Int) != ConversionKind.Implicit)
            return NotModelled(call, "a seed that does not convert to int implicitly is not modelled, and SQL Server refuses a date.");
        return Typed(floating, type.IsBit || FitsInt(seed, call.Parameters[0]) ? seed.NullableBecause : NullReasons.Join(seed.NullableBecause, Overflow(call)), call);
    }
}

using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The common expressions. Types come from ScalarType.cs; README.md in this folder ("Expressions") gives the rules
// and the observations they rest on (ExpressionObservationTests in the differential tests).
internal sealed partial class Typer
{
    // ---- literals -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A string literal: varchar or nvarchar of its length, at least 1, or max past 8000 bytes, never null (observed:
    /// A_literals_type_is_its_own_digits_or_characters, A_string_literal_past_8000_bytes_is_of_max), and its own value, a one-item
    /// set (decision 0229). A varchar literal's length counts bytes of the database's code page, which the project does not show, so
    /// one with a character beyond ASCII is not typed. An ASCII one is as long in every code page, so a COLLATE changes no type
    /// (decision 0300), and what it leaves known of the value is for <see cref="Collated"/> to say.
    /// </summary>
    private Value FromString(StringLiteral literal) =>
        LiteralType(literal) is { } type
            ? OwnValue(new Value(SqlTypes.ToConvertedShape(type, At(literal)), []) { Pieces = [new LiteralPiece(literal.Value, literal.IsNational, At(literal))] }, new IrValue(literal.Value, IsString: true), literal)
            : Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The literal {Text(literal)} is not ASCII, so its length in bytes depends on the code page.", At(literal)));

    /// <summary>
    /// A string literal holding a SQLCMD variable, <c>'$(Region)'</c>: unknown, since a deployment puts the variable's value in its
    /// place as text before the server parses it. The value may be empty or of any length, and one with a quotation mark ends the
    /// string, so not even the type is the written text's (decision 0046; SqlcmdVariableObservationTests). A script's own
    /// <c>:setvar</c> has been applied by then, so what is left is a variable whose value only the deployment knows.
    /// </summary>
    private Value Replaced(StringLiteral literal, string variable) =>
        Value.Unknown(Unsupported(
            IrUnknownReason.SqlcmdVariable,
            $"The literal {Text(literal)} holds the SQLCMD variable {variable}, which a deployment replaces with its value, so its length, value and type are not the text's.",
            At(literal)));

    private static ScalarType? LiteralType(StringLiteral literal)
    {
        if (!literal.IsNational && literal.Value.Any(c => c > '\u007f'))
            return null;
        var type = literal.IsNational ? BuiltInType.NVarChar : BuiltInType.VarChar;
        return new ScalarType(type, literal.Value.Length > type.MostLength ? -1 : Math.Max(1, literal.Value.Length));
    }

    /// <summary>
    /// A decimal literal, <c>2.50</c>: numeric whose scale is its digits after the point, trailing zeros too, and whose
    /// precision adds the digits before it, less leading zeros (observed: A_literals_type_is_its_own_digits_or_characters); its
    /// own value, <paramref name="negative"/> when a sign before it negates it.
    /// </summary>
    private Value FromNumeric(NumericLiteral literal, bool negative = false)
    {
        var text = literal.Value;
        var point = text.IndexOf('.', StringComparison.Ordinal);
        var whole = (point < 0 ? text : text[..point]).TrimStart('0');
        var scale = point < 0 ? 0 : text.Length - point - 1;
        var precision = Math.Max(1, whole.Length + scale);
        if (precision > 38)
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The literal {literal.Value} has more than 38 digits.", At(literal)));
        return OwnValue(new Value(SqlTypes.ToConvertedShape(new ScalarType(BuiltInType.Numeric, Precision: precision, Scale: scale), At(literal)), []), NumberValue(literal.Value, negative), literal);
    }

    /// <summary>
    /// A literal's value with its own value as a one-item exact set, from the literal (decision 0229): what the server returns for
    /// it, until an expression converts or changes it, which then says what its set becomes (<see cref="ConvertedSet"/>).
    /// </summary>
    private Value OwnValue(Value value, IrValue? item, Literal literal) =>
        item is null ? value : WithSet(value, new IrValueSet([item], IrValueMatch.Exact, [new IrFactSource(IrFactSourceKind.Expression, At(literal).ToString())]));

    /// <summary>An exact number written as <paramref name="text"/>, negated when <paramref name="negative"/>, as a set's item; null if it isn't one.</summary>
    private static IrValue? NumberValue(string text, bool negative) =>
        ExactDecimal.TryParse(text, out var number) ? new IrValue((negative ? number.Negate() : number).ToString(), IsString: false) : null;

    /// <summary>
    /// A binary literal, <c>0x0A1B</c>: varbinary of its bytes, two hex digits each, an odd digit padded to a byte with a
    /// leading zero; <c>0x</c>, which holds none, is varbinary(1), and past 8000 bytes it is varbinary(max) (observed:
    /// A_binary_literal_is_varbinary_of_its_bytes). Never null.
    /// </summary>
    private Value FromBinary(BinaryLiteral literal)
    {
        var bytes = (literal.Value.Length - "0x".Length + 1) / 2;
        var length = bytes > 8000 ? -1 : Math.Max(1, bytes);
        return new Value(SqlTypes.ToConvertedShape(new ScalarType(BuiltInType.VarBinary, length), At(literal)), []);
    }

    /// <summary>The scalar type of a value, when it is a built-in scalar.</summary>
    private static ScalarType? TypeOf(Value value)
    {
        if (value.IsLiveJson)
            return null;
        return value.Shape switch
        {
            ScalarShape { BuiltIn: var type } => type,

            // A column's JSON is a string of the column's type; JSON built here is nvarchar(max).
            JsonTextShape { Text: { } text } => text.BuiltIn,
            JsonTextShape { IsTypeKnown: true } => new ScalarType(BuiltInType.NVarChar, -1),
            _ => null,
        };
    }

    /// <summary>
    /// A value as an operand of a type rule: its type, and the integer digits the server counts for it. An integer literal
    /// counts its own, and so does an int the server treats as a constant (<see cref="Value.Digits"/>): its fewest when
    /// <paramref name="least"/>, else its most. Anything else its type's.
    /// </summary>
    /// <param name="value">The operand's value.</param>
    /// <param name="expression">The expression it came from.</param>
    /// <param name="least">Whether to count the fewest digits the value may have, rather than the most.</param>
    /// <param name="query">Whether it is a set operation's query as it stands, rather than inside an expression.</param>
    /// <param name="arithmetic">Whether it is an operand of arithmetic, where NULLIF of two literals is folded.</param>
    private Operand? OperandOf(Value value, ScalarExpression expression, bool least = false, bool query = false, bool arithmetic = false)
    {
        if (TypeOf(value) is not { } type)
            return null;
        if (IntegerLiteralOf(expression) is var (literal, negative))
            return new Operand(type, IntDigits.CountOf(literal.Value, negative));

        // Inside an expression the server counts a column's type's digits even when it is a derived table's literal; only as a
        // set operation's query, as it stands, does a column count its literal's digits. NULLIF of two literals is folded too, but one that is
        // a tinyint or a smallint counts its literal's digits in arithmetic only, and its type's anywhere else (observed:
        // Nullif_of_two_literals_is_folded_and_outside_arithmetic_a_tinyint_counts_its_types_digits,
        // A_derived_tables_literal_counts_its_own_digits_only_as_a_set_operations_query).
        if (arithmetic && FoldedNullIfDigits(expression) is { } folded)
            return new Operand(type, folded);
        if (arithmetic && IsShortInteger(type) && IsNullCastToOneType(expression))
            return new Operand(type, 1);
        if (!query && IsOfAColumn(expression))
            return Operand.OfType(type);

        // Nor is a variable or a subquery ever folded, alone or not (observed: Only_expressions_over_literals_are_folded_when_a_type_is_derived).
        if (IsVariableOrSubquery(expression))
            return Operand.OfType(type);
        if (type.Type == BuiltInType.Int && (least ? value.Digits.Least : value.Digits.Most) is var d and < 10)
            return new Operand(type, d);
        return Operand.OfType(type);
    }

    /// <summary>Whether the server may count an int's digits as a literal's or as its type's, depending on what it folds.</summary>
    private static bool Uncertain(Value value) => value.Shape is ScalarShape { BuiltIn.Type: var type } && type == BuiltInType.Int && !value.IsLiveJson && value.Digits.IsUncertain;

    /// <summary>
    /// An integer literal, through parentheses and signs, with whether a minus sign is the sign before it. Only one sign is ever
    /// counted: a literal signed more than once is unknown wherever it is typed (<see cref="Unary"/>), before its digits are
    /// asked for.
    /// </summary>
    private static (IntegerLiteral Literal, bool Negative)? IntegerLiteralOf(ScalarExpression expression) => Strip(expression) switch
    {
        IntegerLiteral literal => (literal, false),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative or UnaryExpressionType.Positive } unary =>
            IntegerLiteralOf(unary.Expression) is var (literal, _) ? (literal, unary.UnaryExpressionType == UnaryExpressionType.Negative) : null,
        _ => null,
    };

    /// <summary>
    /// A literal, through parentheses, with whether it is negated; null for anything else, and for a literal holding a SQLCMD
    /// variable, whose text is not its value (<see cref="Replaced"/>), or under <c>COLLATE</c>. Every rule that reads a literal's text (a value set, a
    /// JSON document, a conversion that fits) finds it here, so none of them reads the written text of one.
    /// </summary>
    internal static (Literal Literal, bool Negative)? LiteralOf(ScalarExpression expression)
    {
        var negative = false;
        var e = Strip(expression);
        while (e is UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative or UnaryExpressionType.Positive } unary)
        {
            negative ^= unary.UnaryExpressionType == UnaryExpressionType.Negative;
            e = Strip(unary.Expression);
        }

        // A literal under COLLATE is not read as one, whichever collation it names: what is known of its value is what Collated
        // gives. As for Strip, no wrong claim would reach this today (one that isn't ASCII and isn't N'' is unknown).
        return e is Literal { Collation: null } literal && !SqlcmdVariableReference.IsIn(literal) ? (literal, negative) : null;
    }

    /// <summary>A value the server computes, of this type: never folded to a constant, so it counts its type's digits.</summary>
    private Value Typed(ScalarType type, EquatableArray<IrNullReason> because, TSqlFragment at) =>
        Typed(type, because, At(at));

    /// <summary>A value the server makes of this type or converts to it from another type or length, which pads it to a fixed length.</summary>
    private Value TypedPadded(ScalarType type, EquatableArray<IrNullReason> because, TSqlFragment at) =>
        Value.Computed(SqlTypes.ToConvertedShape(type, At(at)), because);

    /// <summary>
    /// The reason an overflow or a division by zero at <paramref name="at"/> gives NULL: none when the callers' sessions make
    /// it an error (<see cref="SessionOptions.OverflowIsAnError"/>), which fails the call and so describes nothing the IR does.
    /// </summary>
    private EquatableArray<IrNullReason> Overflow(TSqlFragment at) => Overflow(summaries.Session, At(at));

    /// <inheritdoc cref="Overflow(TSqlFragment)"/>
    private static EquatableArray<IrNullReason> Overflow(SessionOptions session, SourceLocation at) =>
        session.OverflowIsAnError ? [] : [new IrNullReason(IrNullRule.ArithmeticOverflow, at.ToString())];

    /// <summary>
    /// The reason a decimal rounded to fewer places at <paramref name="at"/> gives NULL: none when the callers' sessions make the
    /// rounding silent or an error (<see cref="SessionOptions.RoundingMayBeNull"/>). Under TRY_CAST and TRY_CONVERT, an
    /// <paramref name="attempt"/>, only NUMERIC_ROUNDABORT declared off removes it.
    /// </summary>
    private EquatableArray<IrNullReason> PrecisionLoss(TSqlFragment at, bool attempt = false) => PrecisionLoss(summaries.Session, At(at), attempt);

    /// <inheritdoc cref="PrecisionLoss(TSqlFragment, bool)"/>
    private static EquatableArray<IrNullReason> PrecisionLoss(SessionOptions session, SourceLocation at, bool attempt = false) =>
        session.RoundingMayBeNull(attempt) ? [new IrNullReason(IrNullRule.PrecisionLoss, at.ToString())] : [];

    /// <summary>
    /// Whether converting <paramref name="value"/>, read from <paramref name="expression"/> when there is one, to
    /// <paramref name="to"/> may round it to fewer places: a string literal by the places it is written with, anything else by
    /// its type (<see cref="Conversions.Rounds(ScalarType, ScalarType)"/>). A value whose type is not known may, into a decimal.
    /// </summary>
    private static bool Rounds(Value value, ScalarExpression? expression, ScalarType to) =>
        (expression is not null && LiteralOf(expression) is ({ } literal, _) ? Conversions.Rounds(literal, to) : null)
        ?? (TypeOf(value) is { } from ? Conversions.Rounds(from, to) : to.IsDecimal);

    /// <summary>
    /// Why converting <paramref name="value"/>, read from <paramref name="expression"/> when there is one, to
    /// <paramref name="to"/> at <paramref name="at"/> may give NULL besides the value's own reasons: an overflow unless it
    /// <paramref name="fits"/> (under TRY_CAST and TRY_CONVERT, an <paramref name="attempt"/>, a failed conversion instead), and a
    /// rounding to fewer places when it may round (<see cref="Rounds"/>), each as the callers' session makes it NULL. Every
    /// conversion inference reads gives its reasons here: CAST and CONVERT, an assignment or argument, the common type of a
    /// chain, ISNULL's second argument, LAG's default.
    /// </summary>
    private static EquatableArray<IrNullReason> ConversionReasons(
        SessionOptions session, Value value, ScalarExpression? expression, ScalarType to, bool fits, SourceLocation at, bool attempt = false) =>
    [
        .. fits ? [] : attempt ? [new IrNullReason(IrNullRule.FailedConversion, at.ToString())] : Overflow(session, at),
        .. Rounds(value, expression, to) ? PrecisionLoss(session, at, attempt) : [],
    ];

    private Value NotModelled(TSqlFragment expression, string why) =>
        Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"{Text(expression)}: {why}", At(expression)));

    // ---- combining types --------------------------------------------------------------------------------------------

    /// <summary>
    /// The type values of different types take when they meet in one column: a set operation's, COALESCE's, a CASE's, IIF's or
    /// CHOOSE's, by the server's type rule for a chain (<see cref="TypeChain.Of"/>), a fold from left to right. It is not the
    /// knowledge join (<see cref="Value.Join"/>), which says what is known of a value that may come from either side.
    /// </summary>
    /// <param name="Type">The type, or null when it is not known.</param>
    /// <param name="Converted">For each value, the reasons converting it may give NULL: an overflow, NULL under a caller's
    /// ANSI_WARNINGS and ARITHABORT off (observed: A_conversion_that_overflows_is_an_error_by_default_and_null_under_the_callers_options),
    /// unless it cannot (<see cref="Conversions.NeverNull"/>, or a literal that fits); and a rounding to the type's fewer places,
    /// NULL under NUMERIC_ROUNDABORT on as well (<see cref="Rounds"/>; observed for COALESCE, CASE, IIF, CHOOSE and UNION ALL).
    /// Empty when neither can happen.</param>
    /// <param name="Why">When the type is not known, why, naming the types so a user knows what to change.</param>
    private sealed record ChainType(ScalarType? Type, EquatableArray<EquatableArray<IrNullReason>> Converted, string? Why);

    /// <param name="values">Each value, the expression it came from (for a literal's digits and value), and where an overflow
    /// converting it would happen.</param>
    /// <param name="query">Whether they are a set operation's queries, each as it stands rather than inside an expression (<see cref="OperandOf"/>).</param>
    /// <param name="step">For a set operation's queries, what its last step combines (<see cref="StepOf"/>); null where that is these values.</param>
    private ChainType Chained(IReadOnlyList<(Value Value, ScalarExpression Expression, SourceLocation At)> values, bool query = false, StepOperands? step = null)
    {
        var operands = values.Select(v => OperandOf(v.Value, v.Expression, query: query)).ToList();
        var types = operands.Select(o => o?.Type).ToList();
        static string Name(Value value, ScalarType? type) => type?.Text ?? value.Shape switch
        {
            ScalarShape { Type.Sql: { } sql } => sql,
            _ when value.IsLiveJson => "JSON",
            _ => "a value of another kind",
        };

        static string Names(IEnumerable<string> names)
        {
            var distinct = names.Distinct(StringComparer.Ordinal).ToList();
            return distinct.Count == 1 ? distinct[0] : string.Join(", ", distinct.SkipLast(1)) + " and " + distinct[^1];
        }

        // A set operation's column and a star's have no expression, so no text to name them by.
        static string Folding(ScalarExpression expression, SourceLocation at) => expression.ScriptTokenStream is null ? $"the column {Text(at)}" : Text(expression);

        if (types.Any(t => t is null))
            return new ChainType(null, [], $"combining {Names(values.Select((v, i) => Name(v.Value, types[i])))} is not modelled yet.");
        var known = operands.OfType<Operand>().ToList();
        if (TypeChain.Clash(known) is var (first, second, kind))
            return new ChainType(null, [], $"SQL Server refuses to combine {first.Text} and {second.Text}: there is no implicit conversion between them ({(kind == ConversionKind.Explicit ? "257" : "206, an operand type clash")}).");
        if (TypeChain.Of(step is null ? known : [.. step.Most]) is not { } type)
            return new ChainType(null, [], $"combining {Names(known.Select(o => o.Type.Text))} is not modelled yet.");

        // An int the server may or may not fold to a literal counts between that literal's digits and 10; when that changes the
        // type, which values come back is not known (observed: An_int_constant_counts_its_own_digits_beside_a_decimal). When it
        // changes only the precision, this type holds every value, but what combines it with another decimal would keep too few of that one's places.
        var uncertain = values.Where((v, i) => step?.Uncertain[i] ?? Uncertain(v.Value)).ToList();
        // Never null: each value's operand was found above, and one by its fewest digits is found with it (OperandOf).
        List<Operand> Fewest() => step is null ? [.. values.Select(v => OperandOf(v.Value, v.Expression, least: true, query: query)!)] : [.. step.Fewest];
        if (uncertain.Count > 0 && TypeChain.Of(Fewest()) != type)
            return new ChainType(null, [], $"its type depends on whether SQL Server folds {Names(uncertain.Select(v => Folding(v.Expression, v.At)))} to a constant, whose digits it would count.");

        var converted = values.Select((v, i) =>
        {
            var fits = (LiteralOf(v.Expression) is ({ } literal, var negative) ? Conversions.Fits(literal, type, negative) : null)
                ?? Conversions.NeverNull(known[i], type);
            return ConversionReasons(summaries.Session, v.Value, v.Expression, type, fits, v.At);
        }).ToList();
        return new ChainType(type, [.. converted], null);
    }

    // ---- COALESCE and ISNULL ----------------------------------------------------------------------------------------

    /// <summary>
    /// <c>COALESCE(a, b, …)</c>: the type of highest precedence (<see cref="TypeChain.Of"/>, <see cref="Chained"/>), to which every argument
    /// converts without an overflow. It is <c>CASE WHEN a IS NOT NULL THEN a …</c>, so it is never null when an argument is
    /// never null, except that an argument before it that is a subquery or a call is read twice and may be NULL the second
    /// time (observed: Coalesce_reads_a_subquery_twice_so_it_can_be_null_where_isnull_cannot), which is <c>read-twice</c>: a value
    /// tested NULL is passed over, so only the second read can make it NULL. No seed reaches it, so it has a rule of its own.
    /// An argument that reads a column the server may compute again is read twice the same way, which is <c>computed-again</c>,
    /// naming the call (observed: <c>Coalesce_of_a_column_a_marked_clr_function_computes_can_be_null</c>); both are what
    /// <see cref="EvaluationsOf"/> says. An argument with an <c>ISNULL</c> over a row an <c>INSTEAD OF</c> trigger took keeps
    /// <c>proposed-row</c> too: from level 160 the server takes the <c>ISNULL</c> as never NULL when it tests the argument, then drops
    /// it and gives the NULL (observed: Isnull_over_a_column_never_null_is_null_in_the_row_proposed_where_that_column_is). A NULL
    /// literal adds nothing but its place.
    /// </summary>
    private Value Coalesce(CoalesceExpression coalesce, ReadScope scope)
    {
        var arguments = coalesce.Expressions.Where(e => !IsNullLiteral(e)).ToList();
        if (arguments.Count == 0)
            return NotModelled(coalesce, "COALESCE of NULL only is an error.");
        var values = arguments.Select(a => Expression(a, scope)).ToList();
        return MarkedAsResults(CoalesceUnmarked(coalesce, arguments, values, scope), [.. arguments.Zip(values, (a, v) => (a, (Value?)v))], At(coalesce), scope);
    }

    /// <summary>The value of a COALESCE of <paramref name="arguments"/>, the NULL literals left out, before <see cref="MarkedAsResults"/>.</summary>
    private Value CoalesceUnmarked(CoalesceExpression coalesce, List<ScalarExpression> arguments, List<Value> values, ReadScope scope)
    {
        if (values.FirstOrDefault(v => v.Shape is UnknownShape) is { } unknown)
            return unknown;
        var first = values.FindIndex(v => v.NullableBecause.Count == 0);
        var because = first < 0
            ? values.Select(v => v.NullableBecause).Aggregate(NullReasons.Join)
            : values.Take(first).Select((v, i) => EvaluationsOf(arguments[i], scope) switch
                {
                    { MayDiffer: true } => (EquatableArray<IrNullReason>)[new IrNullReason(IrNullRule.ReadTwice, At(arguments[i]).ToString())],
                    { Again: { } again } => [again.Reason],
                    _ when HoldsIsNull(arguments[i]) => [.. v.NullableBecause.Where(n => n.Rule == IrNullRule.ProposedRow)],
                    _ => [],
                })
                .Aggregate((EquatableArray<IrNullReason>)[], NullReasons.Join);
        if (values.Any(IsJson) || ReferenceEquals(coalesce, scope.FoldingMoot))
        {
            var json = CoalesceJson(coalesce, arguments, values, because, scope);
            if (values.Any(IsJson) || json.Shape is JsonTextShape)
                return json;
        }

        // A value converted to the common type may overflow it, or be rounded to its fewer places, NULL under the caller's
        // options, whichever argument it is (observed: A_conversion_that_overflows_is_an_error_by_default_and_null_under_the_callers_options,
        // and for COALESCE in PrecisionLossObservationTests).
        var at = At(coalesce);
        var combined = Chained([.. values.Select((v, i) => (v, arguments[i], at))]);
        if (combined.Type is not { } over)
            return NotModelled(coalesce, combined.Why!); // Never null: a chain without a type says why (Chained).

        // Folded to one argument, it may keep that argument's own type (FoldedType), and only that argument is ever its value.
        var folding = CoalesceFolding(arguments, endsBare: IsNullLiteral(coalesce.Expressions[^1]));
        var folded = FoldedType(folding, [.. arguments.Select((a, i) => (a, (Value?)values[i]))], over, scope);
        if (folded.Type is not { } type)
            return NotModelled(coalesce, folded.Why!); // Never null: an unknown folded type says why (FoldedType).
        var reasons = folding is { Kind: Folds.Known, Result: var taken }
            ? NullReasons.Join(values[taken].NullableBecause, type == over ? combined.Converted[taken] : [])
            : combined.Converted.Aggregate(because, NullReasons.Join);

        // COALESCE(NULL, 1) is folded to 1 and counts its digits (observed: An_int_constant_counts_its_own_digits_beside_a_decimal);
        // one whose first argument is never constant is never folded (Only_expressions_over_literals_are_folded_when_a_type_is_derived).
        // Its value is one of its arguments', converted, or folded, that argument's (decision 0229).
        var typed = Typed(type, reasons, coalesce) with
        {
            Digits = type.Type != BuiltInType.Int ? IntDigits.OfType
                : folding is { Kind: Folds.Known, Result: var one } ? (TypeOf(values[one])?.Type == BuiltInType.Int ? values[one].Digits : IntDigits.OfType)
                : folding.Kind == Folds.Maybe || !NeverConstant(arguments[0]) ? IntDigits.Foldable(values.Select(v => v.Digits)) : IntDigits.OfType,
            Pieces = EitherPieces(arguments, values, type),
        };
        return WithJoined(typed, folding is { Kind: Folds.Known, Result: var only } ? [values[only]] : values, values, type, at);
    }

    /// <summary>Whether an <c>ISNULL</c> is called anywhere in <paramref name="expression"/>.</summary>
    private static bool HoldsIsNull(ScalarExpression expression)
    {
        var finder = new IsNullFinder();
        expression.Accept(finder);
        return finder.Found;
    }

    private sealed class IsNullFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(FunctionCall node) =>
            Found |= node.CallTarget is null && BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsNull;
    }

    /// <summary>
    /// <c>ISNULL(a, b)</c>: a's type, to which b is converted, a longer string cut short (observed:
    /// Isnull_converts_its_second_argument_to_the_firsts_type_cutting_a_string_short); b's type when a is the NULL literal. It is
    /// never null when a is never null; nor when b is never null and converts to a's type without an
    /// overflow or a rounding to fewer places, either of which would make it NULL under a caller's session options (observed
    /// for ISNULL(@ti, 1000), and in PrecisionLossObservationTests), but where a is of a row an INSTEAD OF trigger took, or may be NULL and may be
    /// computed again: the server leaves the ISNULL out where something keeps a from being NULL, and then computes a again (observed:
    /// Isnull_over_a_marked_clr_functions_value_can_be_null_where_something_tests_it). A value never
    /// null is a itself, with its facts; otherwise only a's type's facts hold, since b may be outside a's CHECK set, but for its
    /// value set: a's and b's converted to a's type (<see cref="JoinedSets"/>).
    /// </summary>
    private Value IsNull(FunctionCall call, ReadScope scope)
    {
        var (a, b) = (call.Parameters[0], call.Parameters[1]);
        if (IsNullLiteral(a))
            return IsNullLiteral(b) ? NotModelled(call, "ISNULL of NULL and NULL is not typed.") : Expression(b, scope) with { Digits = IntDigits.OfType };
        var first = Expression(a, scope);
        Value? read = null;
        var value = MarkedAsIsNull(IsNullUnmarked(call, first, Second, scope), call, first, Second, scope);

        // Whether anything tests it or not: what tests a value can't all be listed (decision 0150).
        if (value.Shape is UnknownShape || first.NullableBecause.Count == 0)
            return value;
        if (EvaluationsOf(a, scope).Again is { } again)
            value = value.WithNullableBecause(NullReasons.Join(value.NullableBecause, [again.Reason]));

        // Either argument's value may be the one that comes out. One computed again is seen to where the ISNULL is a column (Projected).
        return IsReadTwice(first) || (read is { } second && IsReadTwice(second)) ? WithNoSet(value) : value;

        // Read once, and only where a rule asks for it.
        Value Second() => read ??= Expression(b, scope);
    }

    /// <summary>The value of an ISNULL whose first argument gives <paramref name="first"/>, and whose second gives <paramref name="read"/>, before <see cref="MarkedAsIsNull"/>.</summary>
    private Value IsNullUnmarked(FunctionCall call, Value first, Func<Value> read, ReadScope scope)
    {
        var (a, b) = (call.Parameters[0], call.Parameters[1]);
        if (first.Shape is UnknownShape)
            return first;

        // b is converted to a's type implicitly, which the server refuses for some pairs (257, 206) whether or not a can be NULL
        // (observed in CatalogueSweepGridTests; the chart is ConversionChart).
        var second = IsNullLiteral(b) || IsJson(first) ? null : read();
        if (TypeOf(first) is { } firstType && second is not null && TypeOf(second) is { } secondType
            && ConversionChart.Of(secondType.Type, firstType.Type) != ConversionKind.Implicit)
        {
            return NotModelled(call, $"SQL Server refuses it: {secondType.Text} doesn't convert implicitly to {firstType.Text}.");
        }

        // ISNULL is never folded, so an int counts its type's digits even when a is a literal (observed:
        // Only_expressions_over_literals_are_folded_when_a_type_is_derived).
        if (first.NullableBecause.Count == 0)
            return first with { Digits = IntDigits.OfType, Pieces = first.Pieces };
        if (IsJson(first))
            return IsNullLiteral(b) ? first : IsNullJson(call, a, first, b, read(), scope);
        if (TypeOf(first) is not { } type)
            return NotModelled(call, "ISNULL of a value of this type is not modelled yet.");
        if (second is null)
            return WithJoined(Typed(type, first.NullableBecause, call), [first], [first], type, At(call));
        if (second.Shape is UnknownShape)
            return second;
        var fits = (LiteralOf(b) is ({ } literal, var negative) ? Conversions.Fits(literal, type, negative) : null)
            ?? (OperandOf(second, b) is { } from && (Conversions.Converts(from, type) || Conversions.FailsRatherThanNull(from, type)));
        // An overflow converting the second, or a rounding to a's fewer places, is NULL, or an error that fails the call when
        // the callers' sessions make it one (or silent, for the rounding); then ISNULL of a second never null is never null.
        var converting = ConversionReasons(summaries.Session, second, b, type, fits, At(call));

        // A column declared NOT NULL is null in a row the table never stored, and there the server, which goes by the declaration, drops the
        // ISNULL (observed: Isnull_over_a_column_never_null_is_null_in_the_row_proposed_where_that_column_is). It keeps one over most
        // expressions of such a column, which a reason doesn't tell apart, so any first argument with that reason keeps it.
        var either = second.NullableBecause.Count == 0 && converting.Count == 0
            ? Typed(type, [.. first.NullableBecause.Where(n => n.Rule == IrNullRule.ProposedRow)], call)
            : Typed(type, NullReasons.Join(NullReasons.Join(first.NullableBecause, second.NullableBecause), converting), call);
        // Its value is a's or b's converted to a's type, cut short or padded (decision 0229).
        return WithJoined(either with { Digits = either.Digits, Pieces = EitherPieces([a, b], [first, second], type) }, [first, second], [first, second], type, At(call));
    }

    // ---- CAST and CONVERT -------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>CAST(x AS t)</c>, <c>CONVERT(t, x [, style])</c>, and their <c>TRY_</c> forms: of type t whatever the style (observed:
    /// Cast_and_convert_are_of_the_target_type_whatever_the_style), null when x is; and, unless every value of x's type
    /// converts to t without an overflow (<see cref="Conversions.Converts"/>), NULL under a caller's ANSI_WARNINGS and ARITHABORT
    /// off (<c>arithmetic-overflow</c>), or for TRY_ whenever the conversion may fail (<c>failed-conversion</c>, observed:
    /// Try_cast_and_try_convert_are_null_when_the_conversion_fails). A decimal rounded to fewer places is NULL under
    /// NUMERIC_ROUNDABORT on (<c>precision-loss</c>, <see cref="Rounds"/>), with ANSI_WARNINGS and ARITHABORT off, or for TRY_
    /// whatever they are (observed: Under_try_cast_a_loss_of_precision_is_null_whenever_numeric_roundabort_is_on). A string
    /// type without a length is 30 long here, where a declaration's is 1 (observed:
    /// A_string_type_without_a_length_is_30_long_in_a_cast_and_1_in_a_declaration), and so is a binary one (observed:
    /// A_binary_type_without_a_length_is_30_bytes_long_in_a_conversion). A conversion to x's own type changes
    /// nothing, so the value keeps its facts. The format a style gives is not claimed, but a style that is NULL makes the
    /// result NULL, whatever is converted, even an int into an int, so the style's reasons are the result's and the NULL
    /// literal's is <c>null-literal</c> (observed: A_null_style_makes_convert_and_try_convert_null_whatever_they_convert). JSON
    /// built here converts by rules of its own (<see cref="JsonCast"/>, <see cref="FromLiveJson"/>).
    /// </summary>
    private Value Cast(DataTypeReference target, ScalarExpression operand, TSqlFragment call, ReadScope scope, ScalarExpression? style = null, bool attempt = false)
    {
        var converted = Conversion(target, operand, call, scope, styled: style is not null, attempt);
        if (style is null || converted.Shape is UnknownShape)
            return converted;
        var styling = Expression(style, scope);
        return styling.Shape is UnknownShape ? styling : converted.WithNullableBecause(NullReasons.Join(converted.NullableBecause, styling.NullableBecause));
    }

    /// <summary>The conversion <see cref="Cast"/> describes, before a style's reasons are joined to it.</summary>
    private Value Conversion(DataTypeReference target, ScalarExpression operand, TSqlFragment call, ReadScope scope, bool styled, bool attempt)
    {
        var type = SyntaxReader.Type(target);
        if (SqlTypes.OwnNamesake(model, type) is { } own)
            return NotModelled(call, own);
        var resolved = SchemaRules.ResolveType(model, type)?.Scalar;
        if (resolved?.Type == BuiltInType.Json && !IsNullLiteral(operand))
            return JsonCast(operand, call, scope);
        if (resolved?.Type == BuiltInType.Vector)
            return ToVector(resolved, operand, call, scope, attempt);
        var to = SqlTypes.Modelled(resolved);
        if (to is { IsString: true } or { IsBinary: true } && type is { Kind: SqlTypeKind.BuiltIn, Arguments.Count: 0 })
            to = to with { Length = BuiltInType.LengthInConversion };
        var shape = to is null ? null : SqlTypes.ToConvertedShape(to, At(call));
        if (to is null || shape is null or UnknownShape)
            return NotModelled(call, "a conversion to this type is not modelled yet.");

        // The NULL literal converts to any type, and is NULL there (CAST(NULL AS date) is a common way to type a NULL).
        // As an int it counts 1 integer digit beside a decimal, as a literal would (observed:
        // An_int_constant_counts_its_own_digits_beside_a_decimal: CAST(NULL AS int) beside decimal(38,38) is decimal(38,37)). With a
        // style, even NULL, it is never folded and counts its type's (observed: A_null_converted_with_a_style_counts_its_types_digits).
        if (IsNullLiteral(operand))
            return new Value(shape, [new IrNullReason(IrNullRule.NullLiteral, At(operand).ToString())]) { Digits = to.Type == BuiltInType.Int && !styled ? IntDigits.Literal(1) : IntDigits.OfType };

        // A string's length changes nothing of these types, and may of any other: a string, a binary, xml or a variant.
        var anyLength = to.IsNumber || to.IsBit || to.IsDateOrTime || to.Type == BuiltInType.UniqueIdentifier;
        var value = anyLength ? AnyLength(operand, scope) : Expression(operand, scope);
        if (value.Shape is UnknownShape)
            return value;
        if (DimensionsOf(value) is not null)
            return FromVector(value, to, shape, call, attempt);
        if (value.IsLiveJson)
            return FromLiveJson(value, operand, to, shape, call, scope, styled, attempt);

        var from = OperandOf(value, operand);

        // A conversion the chart refuses is an error when the procedure is created (529), so it describes nothing that runs
        // (observed in CatalogueSweepGridTests; the chart is ConversionChart).
        if (from is not null && ConversionChart.Of(from.Type.Type, to.Type) == ConversionKind.Refused)
            return NotModelled(call, $"SQL Server refuses to convert {from.Type.Text} to {to.Text}.");
        // Into a binary type a style says only how text is read as hex, and text that isn't is an error (8114), never NULL, but under
        // TRY_CONVERT (observed: Text_read_as_hex_into_binary_is_an_error_when_it_is_not_hex_and_null_under_try_convert).
        var fits = (!styled && LiteralOf(operand) is ({ } literal, var negative) ? Conversions.Fits(literal, to, negative) : null)
            ?? (from is not null && (Conversions.Converts(from, to, styled && (attempt || !to.IsBinary)) || (!attempt && Conversions.FailsRatherThanNull(from, to))));
        // A NULL cast to int and cast again stays that constant; CAST(1 AS int) counts an int's 10 digits (same observation).
        if (fits && from?.Type.Text == to.Text && !styled)
        {
            // What is folded to NULL here, or was in a column's own query, is that constant too, and which it is isn't always known here.
            var mayBeNull = value.Digits.Least == 1 && value.NullableBecause.Count > 0;
            return mayBeNull && value.Digits.Most == 1 && IsNullCast(operand) ? value : value with { Digits = mayBeNull ? IntDigits.Unknown : IntDigits.OfType, Pieces = value.Pieces };
        }

        // The server may leave out a conversion to the value's own type, so a short value may stay so.
        if (TypeOf(value) == to && MayBeShort(value))
            shape = SqlTypes.AtMostItsLength(shape);
        return Value.Computed(shape, NullReasons.Join(value.NullableBecause, ConversionReasons(summaries.Session, value, operand, to, fits, At(call), attempt)))
            with
        { Digits = IntDigits.OfType, Pieces = ConvertedPieces(value, to, shape, call) };
    }

    /// <summary>The NULL literal, cast or converted without a style, however many times.</summary>
    private bool IsNullCast(ScalarExpression expression) => Strip(expression) switch
    {
        NullLiteral or ColumnReferenceExpression => IsNullOrNullColumn(expression),
        CastCall cast => IsNullCast(cast.Parameter),
        ConvertCall { Style: null } convert => IsNullCast(convert.Parameter),
        TryCastCall cast => IsNullCast(cast.Parameter),
        TryConvertCall { Style: null } convert => IsNullCast(convert.Parameter),
        _ => false,
    };

    // ---- strings --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What a value adds to a string built by CONCAT: a string its length (bytes for varchar, characters for nvarchar), an int
    /// 12 and a bit 1 (observed); a binary value its bytes, read as varchar (observed:
    /// Concat_reads_a_binary_value_as_varchar_of_its_bytes); null for anything else, whose length is not modelled.
    /// </summary>
    private static (ScalarType Type, int Length)? Piece(Value value) => TypeOf(value) switch
    {
        { IsString: true } s => (s, s.Length),
        { IsBinary: true } b => (new ScalarType(BuiltInType.VarChar, b.Length), b.Length),
        { } i when i.Type == BuiltInType.Int => (i, 12),
        { IsBit: true } b => (b, 1),
        _ => null,
    };

    private static readonly ScalarType NoText = new(BuiltInType.VarChar, 0);

    /// <summary>
    /// How many characters CONCAT counts for what is the NULL literal to the server: one for a column that is only NULL, and none for a
    /// <c>NULL</c> written or an operator or function of NULLs. Null for a <c>CASE</c>, <c>IIF</c>, <c>COALESCE</c> or <c>NULLIF</c>, of which it counts one for some (observed:
    /// <c>A_column_that_is_only_null_is_typed_as_the_null_literal_is</c>).
    /// </summary>
    private static int? LengthOfNull(ScalarExpression expression) => Strip(expression) switch
    {
        ColumnReferenceExpression => 1,
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive } unary => LengthOfNull(unary.Expression),
        CaseExpression or IIfCall or CoalesceExpression or NullIfExpression => null,
        _ => 0,
    };

    /// <summary>
    /// <c>CONCAT(a, b, …)</c> and <c>CONCAT_WS(sep, a, b, …)</c>: never null, whatever is (a NULL counts as empty); nvarchar if
    /// any argument is, the separator included; as long as the arguments together, plus the separator between each two; max if
    /// any is, otherwise cut at 8000 bytes, 4000 characters for nvarchar (observed:
    /// Concat_is_as_long_as_its_arguments_together_up_to_8000_bytes_and_never_null).
    /// </summary>
    private Value Concat(FunctionCall call, ReadScope scope, bool separated)
    {
        var arguments = call.Parameters.ToList();
        if (arguments.Count < (separated ? 3 : 2))
            return NotModelled(call, "too few arguments.");
        // An argument already unknown makes the whole unknown for its own reason, so the note says why (a column not found, a
        // SQLCMD variable) rather than that a length isn't modelled. Live JSON whose shape is unknown, a json column's, is a value
        // of known kind, not an unknown one, and SQL Server refuses CONCAT of json (Msg 257), so it stays not modelled.
        var values = arguments.Select(a => IsNullLiteral(a) ? null : Expression(a, scope)).ToList();
        if (arguments.Any(a => IsNullLiteral(a) && LengthOfNull(a) is null))
            return NotModelled(call, "whether a choice of a column that is only NULL counts as a character is not modelled.");
        if (values.FirstOrDefault(v => v is { IsLiveJson: false, Shape: UnknownShape }) is { } unknown)
            return unknown;
        var pieces = values.Select((v, i) => v is not null && LiveText(v, arguments[i]) is { } live ? (live, -1) : v is null ? (NoText, LengthOfNull(arguments[i]) ?? 0) : Piece(v)).ToList();
        if (pieces.Any(p => p is null))
            return NotModelled(call, "an argument whose length as a string is not modelled yet.");

        // Beside nvarchar the server reads a binary value's bytes as UTF-16, two to a character (observed in the same test).
        if (values.Any(v => v is not null && TypeOf(v) is { IsBinary: true }) && pieces.Any(p => p is { Type.IsNational: true }))
            return NotModelled(call, "a binary value beside nvarchar, whose bytes it reads as characters, is not modelled yet.");

        var known = pieces.OfType<(ScalarType Type, int Length)>().ToList();
        var parts = separated ? [.. known.Skip(1)] : known;
        var separator = separated ? known[0].Length * (parts.Count - 1) : 0;
        var max = known.Any(p => p.Type.IsMax);
        var national = known.Any(p => p.Type.IsNational);
        var length = parts.Sum(p => p.Length) + separator;
        // A string of nothing is one long to the server (observed: A_column_that_is_only_null_is_typed_as_the_null_literal_is).
        var type = ScalarType.CharacterString(national, varying: true, max ? -1 : Math.Max(1, length));
        var concatenated = Typed(type, [], call);
        return concatenated with { Digits = concatenated.Digits, Pieces = ConcatPieces(arguments, values, separated, max, !max && length > type.Type.MostLength) };
    }

    /// <summary>
    /// String <c>a + b</c>: as CONCAT for its type, but fixed-length when both operands are (char, or nchar if either is:
    /// observed, Fixed_length_strings_plus_is_fixed_length), and null when either operand is. With
    /// CONCAT_NULL_YIELDS_NULL off, which only a session can set and is deprecated, NULL + 'x' is 'x'
    /// (With_concat_null_yields_null_off_a_string_plus_null_is_the_string), so only when both are: when the callers' sessions
    /// are declared to set it off, an operand never null makes the sum never null. Not known, the claim of either is null holds
    /// under both settings, since off is only less often null.
    /// </summary>
    /// <remarks>
    /// Two binary values join as two strings of one byte a character do: binary when both are, else varbinary, as long as both up to
    /// 8000 bytes, max if either is, and NULL by the same rule (observed:
    /// Binary_plus_is_as_long_as_both_up_to_8000_bytes_and_fixed_only_when_both_are).
    /// </remarks>
    private Value Plus(BinaryExpression plus, Value left, Value right, ScalarType l, ScalarType r)
    {
        var type = l.IsBinary
            ? Bitwise.Joined(l, r)
            : ScalarType.CharacterString(l.IsNational || r.IsNational, varying: l.IsVarying || r.IsVarying, l.IsMax || r.IsMax ? -1 : l.Length + r.Length);
        var sum = Typed(
            type,
            summaries.Session.ConcatenatingNullKeepsTheString && (left.NullableBecause.Count == 0 || right.NullableBecause.Count == 0)
                ? []
                : NullReasons.Join(left.NullableBecause, right.NullableBecause),
            plus);

        // The operands' own lengths are added, and nothing pads the sum: one of a short operand is as short.
        if (type.IsFixedLength)
            sum = SumOfLengths(sum, left, right, l, r, type, At(plus));
        if (l.IsBinary)
            return sum;

        // JSON assembled as text (Typer.JsonAssembled.cs): a NULL operand makes the sum NULL, unless the callers' sessions may
        // set CONCAT_NULL_YIELDS_NULL off, under which it counts as empty. An operand that is itself a sum already has its own
        // operands' empty alternatives: off, it is NULL only when they all are, and on, its NULL makes this sum NULL too.
        var nullIsEmpty = summaries.Session.ConcatNullYieldsNull != true;
        return sum with
        {
            Digits = sum.Digits,
            Pieces = Joined(
                [
                    (OrEmpty(PiecesOf(left, plus.FirstExpression), left, nullIsEmpty && !IsSum(plus.FirstExpression)), plus.FirstExpression),
                    (OrEmpty(PiecesOf(right, plus.SecondExpression), right, nullIsEmpty && !IsSum(plus.SecondExpression)), plus.SecondExpression),
                ],
                type.IsMax,
                mayBeCut: !type.IsMax && l.Length + r.Length > type.Type.MostLength),
        };
    }

    /// <summary>
    /// The sum of two values of fixed lengths, of its type alone (<paramref name="sum"/>), with the length that follows from theirs: its type's where each is padded, but for two
    /// <c>nchar</c> values each short by the last code unit, whose sum is as short as both (observed: A_fixed_length_value_is_as_long_as_the_value_it_comes_from_and_no_claim_says_more).
    /// </summary>
    private static Value SumOfLengths(Value sum, Value left, Value right, ScalarType l, ScalarType r, ScalarType type, SourceLocation at)
    {
        if (MayBeShort(left) || MayBeShort(right) || l.Length + r.Length != type.Length)
            return sum;
        var padded = Padded(sum, type, at);
        if (!type.IsNational || Fewest(left, l) + Fewest(right, r) >= type.Length - 1 || padded.Shape is not ScalarShape { Type.Facets: { MinLength: { } least } facets } scalar)
            return padded;
        return padded with { Shape = scalar.WithFacets(facets with { MinLength = least with { Value = Fewest(left, l) + Fewest(right, r) } }), Digits = sum.Digits, Pieces = sum.Pieces };

        static int Fewest(Value value, ScalarType type) => value.Shape is ScalarShape { Type.Facets.Length.IsFixed: true } ? type.Length : type.Length - 1;
    }

    // ---- arithmetic ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>a + b</c>, <c>a - b</c>, <c>a * b</c>, <c>a / b</c>, <c>a % b</c>: string + (<see cref="Plus"/>), or numbers and dates
    /// typed by <see cref="Arithmetic.TypeOf"/>, null when an operand is, and NULL under a caller's ANSI_WARNINGS and
    /// ARITHABORT off when it may overflow or divide by zero (<see cref="Arithmetic.MayOverflow"/>, which reads a literal
    /// divisor), or under NUMERIC_ROUNDABORT on too when it may lose precision (<see cref="Arithmetic.Rounds"/>). A string with
    /// a number is not modelled yet.
    /// </summary>
    private Value Binary(BinaryExpression binary, ReadScope scope)
    {
        var op = binary.BinaryExpressionType switch
        {
            BinaryExpressionType.Add => '+',
            BinaryExpressionType.Subtract => '-',
            BinaryExpressionType.Multiply => '*',
            BinaryExpressionType.Divide => '/',
            BinaryExpressionType.Modulo => '%',
            _ => '?',
        };
        if (op == '?')
            return BitwiseBinary(binary, scope);

        // T-SQL's unary minus and plus bind more loosely than *, / and %, so -a * b is -(a * b) on the server, where the parser
        // gives (-a) * b; and a sign inside a chain takes in what follows, a * -b * c being a * -(b * c). The type of the product
        // is the server's grouping's (observed: A_sign_before_a_product_negates_the_product).
        if (op is '*' or '/' or '%')
        {
            if (OperandTypes.Signs(binary.FirstExpression).FirstOrDefault() is { } sign)
                return SignedProduct(binary, sign, op, scope);
            if (OperandTypes.HasBitNotBefore(binary))
                return NotModelled(binary, "a ~ before a sign takes in the whole chain of *, / and % after it on the server, which is not modelled.");
            if (binary.FirstExpression is BinaryExpression before && OperandTypes.IsProduct(before) && OperandTypes.Signs(before.SecondExpression).Any())
                return NotModelled(binary, "a sign inside a chain of *, / and % takes in the rest of the chain on the server, which is not modelled.");
        }

        return Operation(binary, binary.FirstExpression, binary.SecondExpression, op, scope);
    }

    /// <summary>
    /// <c>-a * b</c>, <c>-a / b</c> or <c>-a % b</c> as the server groups it, <c>-(a * b)</c>: the product of <c>a</c> and
    /// <c>b</c>, negated (<see cref="Negated"/>). A sign that negates nothing, <c>+</c>, leaves the product as it is. A <c>~</c> before
    /// the sign is of the signed product (observed: <c>A_bit_not_before_a_sign_is_of_the_product</c>).
    /// </summary>
    private Value SignedProduct(BinaryExpression binary, UnaryExpression sign, char op, ReadScope scope)
    {
        if (sign is { UnaryExpressionType: UnaryExpressionType.BitwiseNot, Expression: UnaryExpression inner })
            return BitwiseNot(SignedProduct(binary, inner, op, scope), binary);
        if (Strip(sign.Expression) is UnaryExpression)
            return NotModelled(binary, "a value signed more than once before a product is not modelled.");
        var product = Operation(binary, sign.Expression, binary.SecondExpression, op, scope);
        return sign.UnaryExpressionType == UnaryExpressionType.Positive || product.Shape is UnknownShape ? product : Negated(product, binary);
    }

    /// <summary>
    /// <c>first op second</c>, typed at <paramref name="binary"/>: string + (<see cref="Plus"/>), or numbers and dates typed by
    /// <see cref="Arithmetic.TypeOf"/>.
    /// </summary>
    private Value Operation(BinaryExpression binary, ScalarExpression first, ScalarExpression second, char op, ReadScope scope)
    {
        if (IsNullLiteral(first) || IsNullLiteral(second))
            return BesideNull(binary, first, second, scope, (type, given) => type.IsString || type.IsBinary ? op == '+' ? WithOne(type) : null : Arithmetic.TypeOf(op, given, given));
        var left = Expression(first, Through(binary, first, scope));
        var right = Expression(second, Through(binary, second, scope));
        if (left.Shape is UnknownShape)
            return left;
        if (right.Shape is UnknownShape)
            return right;
        // Live JSON built as text is nvarchar(max) beside a string (Typer.JsonAssembled.cs).
        if (op == '+' && LiveText(left, first) is var lj && LiveText(right, second) is var rj && (lj is not null || rj is not null)
            && (lj ?? TypeOf(left)) is { IsString: true } lt && (rj ?? TypeOf(right)) is { IsString: true } rt)
        {
            return Plus(binary, left, right, lt, rt);
        }
        // NULLIF over a literal whose fold isn't worked out here may count its literal's digits or its type's (observed:
        // Nullif_of_two_literals_is_folded_and_outside_arithmetic_a_tinyint_counts_its_types_digits).
        if (NullIfMayFold(first) || NullIfMayFold(second) || MayCountANull(left, first) || MayCountANull(right, second))
            return NotModelled(binary, "its type depends on whether SQL Server folds an operand to a constant, whose digits it would count.");
        if (OperandOf(left, first, arithmetic: true) is not { } l || OperandOf(right, second, arithmetic: true) is not { } r)
            return NotModelled(binary, "an operand of this type is not modelled yet.");
        if (op == '+' && ((l.Type.IsString && r.Type.IsString) || (l.Type.IsBinary && r.Type.IsBinary)))
            return Plus(binary, left, right, l.Type, r.Type);
        if (Arithmetic.TypeOf(op, l, r) is not { } type)
            return NotModelled(binary, "arithmetic on these types is not modelled yet.");

        // An int the server may fold to a literal counts that literal's digits (observed:
        // An_int_constant_counts_its_own_digits_beside_a_decimal); when its fewest digits give another type, not modelled.
        var mayOverflow = Arithmetic.MayOverflow(op, l, r, NumberOf(second));
        var rounds = Arithmetic.Rounds(op, l, r);
        if (Uncertain(left) || Uncertain(right))
        {
            // Never null: both operands were found above, and one by its fewest digits is found with it (OperandOf).
            var (lf, rf) = (OperandOf(left, first, least: true, arithmetic: true)!, OperandOf(right, second, least: true, arithmetic: true)!);
            if (Arithmetic.TypeOf(op, lf, rf) is not { } fewest || fewest != type)
                return NotModelled(binary, "its type depends on whether SQL Server folds an operand to a constant, whose digits it would count.");
            mayOverflow |= Arithmetic.MayOverflow(op, lf, rf, NumberOf(second));
            rounds |= Arithmetic.Rounds(op, lf, rf);
        }

        var because = NullReasons.Join(left.NullableBecause, right.NullableBecause);
        return Typed(type, NullReasons.Join(because, [.. mayOverflow ? Overflow(binary) : [], .. rounds ? PrecisionLoss(binary) : []]), binary);
    }

    /// <summary>The value of an integer or decimal literal, through parentheses and signs; null for anything else.</summary>
    private static decimal? NumberOf(ScalarExpression expression) =>
        LiteralOf(expression) is ({ } literal and (IntegerLiteral or NumericLiteral), var negative)
        && decimal.TryParse(literal.Value, System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? negative ? -value : value
            : null;

    /// <summary>
    /// <c>-a</c> and <c>+a</c>: a's type, but a tinyint negated is a smallint (observed:
    /// Arithmetic_over_float_real_money_and_dates_follows_data_type_precedence). Negating an int, smallint, bigint, money or
    /// smallmoney overflows at its least value; a literal, a decimal, a float, a real, a tinyint and <c>+</c> cannot.
    /// </summary>
    private Value Unary(UnaryExpression unary, ReadScope scope)
    {
        if (unary.UnaryExpressionType == UnaryExpressionType.BitwiseNot)
            return BitwiseNot(Expression(unary.Expression, scope), unary);
        // A literal signed twice, -(-2147483648), is numeric(38,0) on the server, whichever way the parser splits the signs
        // (observed, A_literals_type_is_its_own_digits_or_characters), and is not modelled.
        if (Strip(unary.Expression) is UnaryExpression && LiteralOf(unary) is not null)
            return NotModelled(unary, "a literal signed more than once is not modelled.");

        // A negated literal is the literal's type, and cannot overflow; but negated, 2147483648 is int's least value, an int
        // (observed: A_literals_type_is_its_own_digits_or_characters).
        if (LiteralOf(unary) is ({ } literal, true) && literal is IntegerLiteral or NumericLiteral or RealLiteral or MoneyLiteral)
        {
            // The parser gives -2147483648 as one signed literal; negating that again is numeric(38,0) on the server
            // (observed, same test), not the literal's type, and is not modelled.
            if (literal.Value.StartsWith('-') || literal.Value.StartsWith('+'))
                return NotModelled(unary, "negating a signed literal is not modelled.");
            // The parser gives 2147483648 as a numeric literal, being beyond int. An int literal negated counts the digits the
            // server counts for it, which are not always its own (IntDigits.CountOf).
            return literal.Value.TrimStart('0') == "2147483648" ? Typed(ScalarType.Of(BuiltInType.Int), [], unary)
                : literal is IntegerLiteral integer ? Integer(integer, negative: true)
                : literal is NumericLiteral numeric ? FromNumeric(numeric, negative: true)
                : Expression(literal, scope);
        }

        // A plus sign gives any value back as it is: JSON is still JSON, and nests as it does without one (observed:
        // A_plus_sign_before_json_changes_nothing).
        var operand = Expression(unary.Expression, scope);
        if (operand.Shape is UnknownShape || unary.UnaryExpressionType == UnaryExpressionType.Positive)
            return operand;
        return Negated(operand, unary);
    }

    /// <summary>
    /// <paramref name="operand"/> negated, at <paramref name="at"/>: its type, but a tinyint negated is a smallint, and an integer
    /// or money may overflow at its least value.
    /// </summary>
    private Value Negated(Value operand, ScalarExpression at) => TypeOf(operand) switch
    {
        ({ IsDecimal: true } or { IsApproximate: true }) and var exact => Typed(exact, operand.NullableBecause, at),
        { } tiny when tiny.Type == BuiltInType.TinyInt => Typed(ScalarType.Of(BuiltInType.SmallInt), operand.NullableBecause, at),
        ({ IsInteger: true } or { IsMoney: true }) and var integer => Typed(integer, NullReasons.Join(operand.NullableBecause, Overflow(at)), at),
        _ => NotModelled(at, "negating a value of this type is not modelled yet."),
    };

    // ---- SUM --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>SUM(x)</c>: int for an integer narrower than bigint, bigint, decimal(38, s), money, float (observed:
    /// Sum_widens_its_argument). NULL over no rows without GROUP BY, and when every value is NULL. It can overflow, which is
    /// NULL under a caller's ANSI_WARNINGS and ARITHABORT off (observed for int), except a decimal of at most 19 digits: fewer
    /// than 2^63 values below 10^(p - s) each sum to less than 10^(p - s + 19) ≤ 10^(38 - s), and no query reads 2^63 rows
    /// (a billion a second would take 292 years). HAVING comparing it proves it, as for any aggregate.
    /// </summary>
    private Value Sum(FunctionCall call, ReadScope scope)
    {
        var argument = Expression(call.Parameters[0], scope.InAggregate());
        if (argument.Shape is UnknownShape)
            return argument;
        var type = TypeOf(argument) is { } of ? SumType(of) : null;
        if (type is null)
            return NotModelled(call, "SUM of a value of this type is not modelled yet.");

        var from = TypeOf(argument);
        EquatableArray<IrNullReason> because = [.. argument.NullableBecause, .. Aggregate(call, scope)];
        return Typed(type, AfterItsTest(call, scope, from is { IsDecimal: true, Precision: <= 19 } ? because : NullReasons.Join(because, Overflow(call))), call);
    }

    /// <summary>The type SUM gives a value of this type, over a window too (observed: Sum_widens_its_argument).</summary>
    private static ScalarType? SumType(ScalarType of) => of switch
    {
        { IsInteger: true } when of.Type == BuiltInType.BigInt => ScalarType.Of(BuiltInType.BigInt),
        { IsInteger: true } => ScalarType.Of(BuiltInType.Int),
        { IsDecimal: true } d => new ScalarType(d.Type, Precision: 38, Scale: d.Scale),
        { IsMoney: true } => ScalarType.Of(BuiltInType.Money),
        { IsApproximate: true } => ScalarType.Of(BuiltInType.Float),
        _ => null,
    };

    // ---- assignment ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A value converted to a declared type, as an assignment to a variable or an argument to its parameter converts it: NULL
    /// too under a caller's ANSI_WARNINGS and ARITHABORT off when it may overflow (observed for CAST, which is the same
    /// conversion), unless <paramref name="fits"/> says a literal fits; and when it may be rounded to fewer places, under
    /// NUMERIC_ROUNDABORT on as well (observed: A_loss_of_precision_is_null_when_numeric_roundabort_is_on_and_ansi_warnings_and_arithabort_are_off,
    /// for SET, SELECT, a declaration's value, FETCH INTO, UPDATE and an inline function's argument).
    /// </summary>
    /// <param name="expression">The expression the value was read from, when there is one, for a string literal's places.</param>
    /// <param name="fits">Whether the value is a literal known to fit the type, so that it cannot overflow.</param>
    internal static EquatableArray<IrNullReason> Converting(Value value, Shape declared, SourceLocation at, SessionOptions session, ScalarExpression? expression = null, bool fits = false)
    {
        if (value.Shape is UnknownShape || value.IsLiveJson || declared is not ScalarShape { BuiltIn: { } to })
            return value.NullableBecause;
        var converts = fits || (TypeOf(value) is { } from && (Conversions.Converts(Operand.OfType(from), to) || Conversions.FailsRatherThanNull(Operand.OfType(from), to)));
        return NullReasons.Join(value.NullableBecause, ConversionReasons(session, value, expression, to, converts, at));
    }
}

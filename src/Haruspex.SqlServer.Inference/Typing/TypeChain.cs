using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference.Typing;

/// <summary>
/// The server's type rule for a chain of values that meet in one column: a set operation's, <c>COALESCE</c>'s, a
/// <c>CASE</c>'s, <c>IIF</c>'s and <c>CHOOSE</c>'s. README.md in the project ("Combining types") gives the rule and the
/// observations it rests on.
/// </summary>
internal static class TypeChain
{
    /// <summary>
    /// The server's type rule for a chain: the type a column takes whose values are of these types, as a set operation,
    /// <c>COALESCE</c>, <c>CASE</c>, <c>IIF</c> and <c>CHOOSE</c> all type it (one rule; observed over every ordered pair of a grid, SetTypeGridTests, and in
    /// SetTypeObservationTests), or null when SQL Server refuses them (<see cref="Clash"/>) or the rule isn't known (<see cref="Pair"/>). It is a fold, left to right, of
    /// <see cref="Pair"/> (observed: A_chain_is_typed_left_to_right_so_money_absorbs_an_integer_before_a_decimal): bigint, then
    /// money, then decimal(5,2) is decimal(19,4), money having taken the bigint in; bigint, decimal(5,2), money is
    /// decimal(23,4). The date and time types are the exception: their fractional digits are the most over every value
    /// (observed: A_chain_takes_the_most_fractional_digits_of_every_date_and_time). Whether each value converts to the result
    /// without an overflow is the caller's question (<see cref="Conversions.Converts"/>).
    /// <para>
    /// It is not a join. A join is associative and commutative, and the fold is neither: money between bigint and decimal(5,2)
    /// changes the result. So it is never used to say what is known where paths meet (<see cref="Value.Join"/>), and nothing
    /// regroups or reorders a chain's types before folding them.
    /// </para>
    /// </summary>
    /// <remarks>
    /// A binary value combines with binary values alone, and a rowversion with values of its type alone: beside a value of another kind the
    /// server takes that kind's type by rules not observed for every pair (a varbinary beside an nvarchar(3) is nvarchar of its
    /// bytes), so such a chain is not modelled, and neither is one holding an image.
    /// </remarks>
    public static ScalarType? Of(IReadOnlyList<Operand> types) => Clash(types) is null && Modelled(types) ? Fold(types) : null;

    /// <summary>
    /// The chain's last step (<see cref="Of"/>) as the operand of another, which counts the digits its own operands do; null where there is
    /// none, or which type is higher isn't known.
    /// </summary>
    public static Operand? Combined(IReadOnlyList<Operand> operands) =>
        operands.Count == 0 ? null : operands.Skip(1).Aggregate((Operand?)operands[0], (x, y) => x is null ? null : Pair(x, y));

    /// <summary>
    /// Whether the chain's kinds are ones the rule is observed for: any but binary, rowversion and image; binary values alone; or
    /// values of rowversion alone.
    /// </summary>
    private static bool Modelled(IReadOnlyList<Operand> operands)
    {
        static bool Bytes(ScalarType t) => t.Family is TypeFamily.Binary or TypeFamily.RowVersion || t.Type == BuiltInType.Image;
        if (!operands.Any(o => Bytes(o.Type)))
            return true;
        return operands.All(o => o.Type.IsBinary) || operands.All(o => o.Type.Family == TypeFamily.RowVersion);
    }

    private static ScalarType? Fold(IReadOnlyList<Operand> operands)
    {
        if (operands.Count == 0)
            return null;
        var types = operands.Select(o => o.Type).ToList();

        // The chain's result is a type: the digits its operands counted were the operands', and stay with them.
        if (Combined(operands) is not { Type: var folded })
            return null;
        if (folded.Type.IsAnyOf(BuiltInType.DateTimeOffset, BuiltInType.DateTime2))
            return folded with { Precision = types.Max(t => t.FractionalSeconds) };
        if (folded.Type == BuiltInType.Time)
            return folded with { Precision = types.Where(t => t.Type == BuiltInType.Time).Max(t => t.Precision) };
        return folded;
    }

    /// <summary>
    /// Two types combined, as SQL Server does at each step of a chain: the one of higher precedence (<see cref="BuiltInType.Precedence"/>),
    /// whatever the range, with
    /// <list type="bullet">
    /// <item>two integers the wider, counting the more digits (an integer literal its own);</item>
    /// <item>an integer and money or smallmoney that money type, its digits only (15 or 6): the integer's are gone;</item>
    /// <item>a decimal and an exact number a decimal holding both's integer digits and the larger scale, past 38 digits the
    /// scale cut to 38 less those digits with no floor, named as the first decimal; bit beside it adds nothing;</item>
    /// <item>two strings national if either is, varying if either is, the longer (cut at 4000 for national), max if either is;</item>
    /// <item>two binary values the same way: varbinary if either is, the longer, max if either is (observed:
    /// Binary_values_combine_as_strings_do_varying_if_either_is_as_long_as_the_longer_max_if_either_is).</item>
    /// </list>
    /// A pair SQL Server would refuse still gives the higher one: a chain is refused only when a value cannot become the
    /// final type (<see cref="Clash"/>; observed: A_chain_is_refused_only_when_a_value_cannot_become_its_type). Null where which is higher
    /// isn't known (<see cref="BuiltInType.RanksAtLeast"/>): json, vector or a CLR type beside any type but itself. Beside itself it is
    /// that type (observed: Two_values_of_one_type_of_no_precedence_are_of_that_type).
    /// </summary>
    /// <remarks>
    /// Each case names the digits its result counts as the next step's operand: two integers the more of both's, an integer
    /// beside a bit its own, anything else its type's (<see cref="Operand.OfType"/>).
    /// </remarks>
    private static Operand? Pair(Operand x, Operand y)
    {
        var (a, b) = (x.Type, y.Type);
        static bool Exact(ScalarType t) => t.IsInteger || t.IsDecimal || t.IsMoney;
        if ((a.IsDecimal || b.IsDecimal) && Exact(a) && Exact(b))
        {
            var (pa, sa) = x.AsDecimal();
            var (pb, sb) = y.AsDecimal();
            var integer = Math.Max(pa - sa, pb - sb);
            var scale = Math.Min(Math.Max(sa, sb), 38 - integer);
            return Operand.OfType(new ScalarType(a.IsDecimal ? a.Type : b.Type, Precision: integer + scale, Scale: scale));
        }

        if (a.IsInteger && b.IsInteger)
        {
            var wider = a.Type.RanksAtLeast(b.Type) is true ? a : b; // Every integer has a precedence.
            var digits = Math.Max(x.AsDecimal().Precision, y.AsDecimal().Precision);
            return new Operand(wider, digits == wider.IntegerDigits ? null : digits);
        }

        if (a.IsBinary && b.IsBinary)
            return Operand.OfType(ScalarType.ByteString(a.IsVarying || b.IsVarying, a.IsMax || b.IsMax ? -1 : Math.Max(a.Length, b.Length)));

        if (a.IsString && b.IsString)
        {
            var varying = a.IsVarying || b.IsVarying;
            return Operand.OfType(ScalarType.CharacterString(a.IsNational || b.IsNational, varying, a.IsMax || b.IsMax ? -1 : Math.Max(a.Length, b.Length)));
        }

        // bit beside an integer adds nothing: an integer literal keeps its digits (observed over the grid's triples).
        if (a.Type.RanksAtLeast(b.Type) is not { } first)
            return null;
        var top = first ? x : y;
        return top.Type.IsDecimal || top.Type.IsInteger ? top : Operand.OfType(top.Type);
    }

    /// <summary>
    /// A value SQL Server refuses to convert to the type the chain folds to, and a value of that type (or the type itself), in
    /// the order they come; null when every value converts (observed:
    /// Types_without_an_implicit_conversion_are_refused_with_an_operand_type_clash, and every pair in SetTypeGridTests; for a
    /// chain, A_chain_is_refused_only_when_a_value_cannot_become_its_type: 1, a date, a datetime is datetime, though 1 and a
    /// date alone are refused). Null too where the type the chain folds to isn't known. A value is refused when the conversion chart (<see cref="ConversionChart"/>) doesn't convert
    /// it to the chain's type implicitly: uniqueidentifier with anything but a string; date, time, datetime2 and
    /// datetimeoffset with a number or bit; date with time.
    /// </summary>
    /// <returns>The two types in the order they come, and how the first that can't be converted does convert: only when asked to (257), or not at all (206).</returns>
    public static (ScalarType First, ScalarType Second, ConversionKind Kind)? Clash(IReadOnlyList<Operand> operands)
    {
        var types = operands.Select(o => o.Type).ToList();
        if (Fold(operands) is not { } final)
            return null;
        var own = types.FindIndex(t => t.Type == final.Type);
        for (var i = 0; i < types.Count; i++)
        {
            // Each value is converted to the chain's type implicitly, which the conversion chart says the server allows or not.
            var kind = ConversionChart.Of(types[i].Type, final.Type);
            if (kind == ConversionKind.Implicit)
                continue;
            if (own < 0)
                return (types[i], final, kind);
            return own < i ? (types[own], types[i], kind) : (types[i], types[own], kind);
        }

        return null;
    }
}

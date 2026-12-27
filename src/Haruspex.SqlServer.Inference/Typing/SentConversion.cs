using System.Text;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference.Typing;

/// <summary>
/// What becomes of a value sent through a column <c>WITH RESULT SETS</c> declares: whether the call is refused, or some value is cut
/// short or fails it. For warnings alone. <see cref="Conversions"/> says which conversions surely keep every value, so a pair it
/// doesn't list may still never fail, and here such a pair is one that was observed. Every pair of the types inference models is
/// checked against the server, with no rows, with a NULL and with values at each type's edges, at the lowest and the highest
/// compatibility levels (<c>ResultSetGridTests</c>).
/// </summary>
internal static class SentConversion
{
    /// <summary>The most characters a money, a smallmoney, a float or a real takes as text: <c>-922337203685477.58</c>, <c>-214748.36</c>, <c>-1.79769e+308</c>.</summary>
    private static readonly Dictionary<BuiltInType, int> LongestText = new()
    {
        [BuiltInType.Money] = 19,
        [BuiltInType.SmallMoney] = 10,
        [BuiltInType.Float] = 13,
        [BuiltInType.Real] = 13,
    };

    /// <summary>
    /// Whether the call fails with 11538, rows or none: where the server doesn't make the conversion without a <c>CAST</c>. A
    /// vector is sent as the <c>varbinary</c> it is stored in, 8 bytes and 4 for each number, so it takes that one length.
    /// </summary>
    public static bool IsRefused(ScalarType from, ScalarType to)
    {
        if (from.Type == BuiltInType.Vector && to.Type == BuiltInType.VarBinary && to.Length == 8 + (4 * from.Precision))
            return false;
        return ImplicitConversion.KindOf(from, to.Type) != ConversionKind.Implicit;
    }

    /// <summary>
    /// Whether the longest string or binary value of <paramref name="from"/> is cut short, by the lengths declared: two bytes make
    /// one character of a national string. One whose characters take more bytes in the declared column's collation may be cut too
    /// (<see cref="BytesThatCut"/>).
    /// </summary>
    public static bool Cuts(ScalarType from, ScalarType to)
    {
        if (from.Type == BuiltInType.Image)
            return to.IsBinary && !to.IsMax;
        if (!(from.IsString || from.IsBinary) || !(to.IsString || to.IsBinary) || to.IsMax)
            return false;
        return from.IsMax || from.Length > (from.IsBinary && to.IsNational ? 2 * to.Length : to.Length);
    }

    /// <summary>
    /// The most bytes the declared column's collation takes for what one unit of length holds in the callee's, a UTF-16 unit or a
    /// byte, where a string no longer than the declared column by the lengths alone may then be cut short; null where none may, or
    /// where a collation that decides it isn't known.
    /// </summary>
    /// <param name="from">What the callee sends.</param>
    /// <param name="to">What the declared column holds.</param>
    public static int? BytesThatCut(SentType from, SentType to)
    {
        if (!from.Type.IsString || !to.Type.IsString || to.Type.IsNational || to.Type.IsMax)
            return null;
        var bytes = BytesFor(from.Type.IsNational, from.Widths.InVarChar, to.Widths.InVarChar);
        if (bytes == 1 || from.Type.Length * bytes <= to.Type.Length)
            return null;

        // An ASCII character is one byte in every code page.
        int Longest(string text) => bytes == 3 ? Encoding.UTF8.GetByteCount(text) : text.Sum(c => char.IsAscii(c) ? 1 : bytes);
        return from.Values is { } values && values.All(v => Longest(v) <= to.Type.Length) ? null : bytes;
    }

    /// <summary>
    /// The most bytes one unit takes, by the width of a character in each collation (<see cref="CharacterWidths.InVarChar"/>: 1
    /// for a single-byte code page, 2 for a double-byte one, 8 for UTF-8, null for one not known), over every character (observed:
    /// Each_code_page_takes_as_many_bytes_for_a_character_as_haruspex_allows). Between two double-byte pages it is said to be 1,
    /// though a few characters of one take a byte there and two in another: the width doesn't say which page it is.
    /// </summary>
    private static int BytesFor(bool national, int? from, int? to) => (national, from, to) switch
    {
        (true, _, 8) or (false, 1 or 2, 8) => 3,
        (true, _, 2) or (false, 1, 2) => 2,
        _ => 1,
    };

    /// <summary>
    /// The error some value fails the call with, unless it is written <c>*</c> in its place; null where every value fits. It is 8114,
    /// but for bytes of <c>max</c>: a type that takes any 8,000 of them refuses more with 8152.
    /// </summary>
    public static int? NotFitting(ScalarType from, ScalarType to)
    {
        if (!MayNotFit(from, to))
            return null;
        return from.IsBinary && from.IsMax && !to.IsDecimal && to.Type.Family != TypeFamily.DateAndTime ? 8152 : 8114;
    }

    private static bool MayNotFit(ScalarType from, ScalarType to)
    {
        if (Conversions.Converts(Operand.OfType(from), to) || ((from.IsString || from.IsBinary) && (to.IsString || to.IsBinary)))
            return false;
        if (LongestText.TryGetValue(from.Type, out var longest) && to.IsString)
            return !to.IsMax && to.Length < longest;
        return !NeverFails(from, to.Type) && to.Type != BuiltInType.Xml;
    }

    /// <summary>The pairs, neither of them a string into a string nor listed in <see cref="Conversions"/>, that no value fails.</summary>
    private static bool NeverFails(ScalarType from, BuiltInType to) =>
        to == BuiltInType.Image || from.Type == BuiltInType.Image
        || (to == BuiltInType.Time && from.Type.Family == TypeFamily.DateAndTime)
        || (to == BuiltInType.DateTime2 && from.Type == BuiltInType.DateTimeOffset)
        || (from.Type.Family == TypeFamily.Approximate && (to == BuiltInType.Bit || to.Family == TypeFamily.Binary))
        || (from.IsMoney && to == BuiltInType.BigInt)
        || (from.Type == BuiltInType.SmallMoney && to == BuiltInType.Int)
        // A number of days either side of 1900, or bytes read as one of ticks: too few to leave the type's range.
        || (to == BuiltInType.DateTime && ((from.IsDecimal && from.Precision - from.Scale <= 4) || (from.IsBinary && !from.IsMax && from.Length <= 3)))
        || (to == BuiltInType.SmallDateTime && from.IsBinary && !from.IsMax && from.Length == 1)
        || (to == BuiltInType.TinyInt && from.IsDecimal && from.Precision == from.Scale);
}

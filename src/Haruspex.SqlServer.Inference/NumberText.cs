using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The characters a number converted to text may be written in: digits, and what its type adds to them (observed:
/// A_number_converted_to_text_is_written_so, A_number_that_does_not_fit_or_is_padded_is_written_so). A conversion that may write
/// anything else, such as an exponent or a separator, makes no <see cref="NumberPiece"/>. Why:
/// docs/decisions/0286-a-number-in-a-url-may-be-a-fixed-path-s-digits.md.
/// </summary>
/// <param name="Signed">Whether it may begin with a minus sign, which stands nowhere else in it.</param>
/// <param name="Point">Whether a decimal point is among its digits, which it never begins with.</param>
/// <param name="MostLength">The most characters it has, spaces after it not counted.</param>
/// <param name="Star">Whether it may be exactly <c>*</c> instead, as an integer too long for its <c>varchar</c> is.</param>
/// <param name="Padded">Whether spaces follow it up to its type's length, as in a <c>char</c> or an <c>nchar</c>.</param>
internal sealed record NumberText(bool Signed, bool Point, int MostLength, bool Star = false, bool Padded = false)
{
    /// <summary>
    /// The most characters any number is written in: a <c>decimal(38,38)</c> below zero, with its sign, <c>0.</c> and 38 digits.
    /// </summary>
    public const int Longest = 41;

    /// <summary>What a number of type <paramref name="from"/> is written in.</summary>
    /// <param name="from">An integer, a decimal, <c>money</c> or a <c>bit</c>.</param>
    /// <param name="to">The string type it is converted to.</param>
    public static NumberText Of(ScalarType from, ScalarType to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        // The integers written as * where they don't fit, with the length that always holds them. Any other number fails instead.
        int? whole = from.Type == BuiltInType.TinyInt ? 3 : from.Type == BuiltInType.SmallInt ? 6 : from.Type == BuiltInType.Int ? 11 : null;
        return new NumberText(
            Signed: !from.IsBit && from.Type != BuiltInType.TinyInt,
            Point: from.IsMoney || (from.IsDecimal && from.Scale > 0),
            MostLength: to.IsMax ? Longest : Math.Min(to.Length, Longest),
            Star: !to.IsNational && !to.IsMax && whole > to.Length,
            Padded: !to.IsVarying && !to.IsMax);
    }
}

using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// How much of a string's length SQL Server allows for one character, by the string's collation: bytes of a <c>varchar</c>,
/// UTF-16 units of an <c>nvarchar</c>. <c>LEFT(s, 5)</c> is five characters, so it is as long as five of the widest (observed:
/// A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow). Each is null where the collation isn't known, never
/// one guessed.
/// </summary>
/// <param name="InVarChar">The most bytes of a <c>char</c> or <c>varchar</c>: 1, 2 or 8.</param>
/// <param name="InNVarChar">The most units of an <c>nchar</c> or <c>nvarchar</c>: 1, 2 or 4.</param>
public sealed record CharacterWidths(int? InVarChar, int? InNVarChar)
{
    /// <summary>The widths of a collation that isn't known.</summary>
    public static CharacterWidths Unknown { get; } = new(null, null);

    /// <summary>
    /// The widths under a collation: 8 bytes under <c>_UTF8</c>, twice what a character takes, 2 of a double-byte code page and
    /// 1 of any other; 4 units under a collation of version 140 that reads supplementary characters, 2 under an <c>_SC</c> one
    /// and 1 under any other.
    /// </summary>
    /// <param name="collation">Its name; null, or one no collation has, gives <see cref="Unknown"/>.</param>
    public static CharacterWidths Of(string? collation)
    {
        if (collation is null || !CollationCatalogue.IsKnown(collation))
            return Unknown;
        int? bytes = SchemaRules.EncodingOf(collation) switch
        {
            TextEncoding.SingleByte => 1,
            TextEncoding.DoubleByte => 2,
            TextEncoding.Utf8 => 8,
            _ => null,
        };
        var units = !CollationCatalogue.ReadsSupplementaryCharacters(collation) ? 1 : collation.Split('_').Contains("140") ? 4 : 2;
        return new CharacterWidths(bytes, units);
    }

    /// <summary>What is known of a string that either of two collations may be the collation of: each width both
    /// give.</summary>
    /// <param name="other">The other's widths.</param>
    public CharacterWidths Meet(CharacterWidths other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new CharacterWidths(InVarChar == other.InVarChar ? InVarChar : null, InNVarChar == other.InNVarChar ? InNVarChar : null);
    }

    /// <summary>The widths a character of a string may have: the one known, or every one there is.</summary>
    /// <param name="national">Whether the string is an <c>nchar</c> or <c>nvarchar</c>.</param>
    public IReadOnlyList<int> Possible(bool national) => (national ? InNVarChar : InVarChar) is { } known ? [known] : national ? [1, 2, 4] : [1, 2, 8];
}

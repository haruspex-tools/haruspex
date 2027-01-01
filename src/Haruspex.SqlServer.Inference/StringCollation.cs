namespace Haruspex.SqlServer.Inference;

/// <summary>The collation an expression's value has when SQL Server creates the module that holds it (<see cref="OperandCollations"/>).</summary>
/// <param name="Strength">How firmly it holds to it.</param>
/// <param name="Name">The collation; null unless it is a column's or a <c>COLLATE</c>'s.</param>
/// <param name="National">Whether the string is national; null where that isn't known.</param>
/// <param name="OfDatabase">Whether it is the database's, taken because nothing else names one.</param>
/// <param name="WasNational">Whether it was cast from a string that may be national, over which <c>_UTF8</c> may have been left out of the collation.</param>
internal sealed record StringCollation(CollationStrength Strength, string? Name = null, bool? National = null, bool OfDatabase = false, bool WasNational = false)
{
    /// <summary>What a value that is no string has.</summary>
    public static StringCollation NoString { get; } = new(CollationStrength.NoString);

    /// <summary>
    /// For what is no string, whether a string that isn't national must have a collation to be converted to its type (456), as for <c>int</c>, or needn't, as for <c>date</c>; null where that wasn't
    /// observed.
    /// </summary>
    public bool? NeedsCollation { get; init; }

    /// <summary>Whether it is a <c>text</c> or an <c>ntext</c>, which decides the error where the server combines it with a string of another collation.</summary>
    public LongText Long { get; init; }

    /// <summary>The two that conflicted where a string without a collation was made; null for any other.</summary>
    public (StringCollation One, StringCollation Other)? MadeOf { get; init; }

    /// <summary>What a literal or a variable has.</summary>
    /// <param name="national">Whether it is national; null where that isn't known.</param>
    public static StringCollation Default(bool? national) => new(CollationStrength.Default, National: national);

    /// <summary>
    /// Whether the two are of different collations; null where haruspex can't tell. Two that differ in <c>_UTF8</c> alone may be taken for one
    /// if any string they meet with is national, or either was cast from one (observed: <c>RefusedCollationObservationTests</c>).
    /// </summary>
    /// <param name="other">Another, with a collation too.</param>
    /// <param name="national">Whether any of the strings that meet is national; null where that isn't known.</param>
    public bool? DiffersFrom(StringCollation other, bool? national)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase))
            return false;
        return string.Equals(WithoutUtf8(Name), WithoutUtf8(other.Name), StringComparison.OrdinalIgnoreCase) && (national != false || WasNational || other.WasNational) ? null : true;
    }

    private static string? WithoutUtf8(string? name) => name?.EndsWith("_UTF8", StringComparison.OrdinalIgnoreCase) == true ? name[..^"_UTF8".Length] : name;
}

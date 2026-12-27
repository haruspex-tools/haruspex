namespace Haruspex.Ir;

/// <summary>What a <c>char</c> or <c>varchar</c> keeps of the characters it kept, where its collation becomes another.</summary>
/// <remarks>
/// The code page of each collation is <paramref name="CodePageOf"/>'s to say: SQL Server's list of collations is the front end's, and the IR has no
/// copy of it. With none given, nothing is known of two collations that aren't the same.
/// </remarks>
/// <param name="CodePageOf">The code page of a collation's name; null for a name that is no collation's.</param>
internal readonly record struct IrCodePages(Func<string, int?>? CodePageOf)
{
    private const int Utf8 = 65001;

    /// <summary>Whether every character is kept, of text of any length (<paramref name="unlimited"/>) or of one the type limits; null where it isn't known.</summary>
    /// <remarks>
    /// UTF-8 holds every character, and counts a limited length in bytes, so a character past ASCII takes more of it than it took.
    /// Observed: docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md.
    /// </remarks>
    public bool? Keeps(string? was, string? now, bool unlimited)
    {
        if (was is null || now is null)
            return null;
        if (string.Equals(was, now, StringComparison.OrdinalIgnoreCase))
            return true;
        return (CodePageOf?.Invoke(was), CodePageOf?.Invoke(now)) switch
        {
            (null, _) or (_, null) => null,
            var (before, after) => before == after || (after == Utf8 && unlimited),
        };
    }

    /// <summary>
    /// Whether Unicode text that came through a <c>varchar</c> of the collation <paramref name="was"/> is kept whole by one of the collation <paramref name="now"/>, of as many
    /// characters where its type limits the length (not <paramref name="unlimited"/>). A limited length counts bytes, so the code page must also be one of a byte for each character.
    /// </summary>
    public bool KeepsWhatCameThrough(string? was, string? now, bool unlimited) =>
        Keeps(was, now, unlimited) == true && (unlimited || (now is not null && CodePageOf?.Invoke(now) is not (null or Utf8 or 932 or 936 or 949 or 950)));

    /// <summary>Whether a collation holds its text as UTF-8.</summary>
    public bool IsUtf8(string? collation) => collation is not null && CodePageOf?.Invoke(collation) == Utf8;
}

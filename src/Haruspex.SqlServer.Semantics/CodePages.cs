using System.Collections.Concurrent;
using System.Text;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which text a collation's code page holds: the one rule for a string that becomes <c>varchar</c>, whether a value of JSON or a
/// literal without <c>N</c>.
/// </summary>
/// <remarks>
/// A character the code page lacks becomes another: a best fit (<c>Ω</c> as <c>O</c> under 1252) or <c>?</c>. Observed for every
/// character of the Basic Multilingual Plane in each code page SQL Server has: one is kept exactly when it survives .NET's encoding
/// of the code page with no fallback (<c>CodePageObservationTests</c>;
/// docs/decisions/0145-varchar-json-is-read-through-its-code-page.md).
/// </remarks>
public static class CodePages
{
    private static readonly ConcurrentDictionary<int, Encoding> Encodings = new();

    /// <summary>
    /// Whether text of a collation <paramref name="collation"/> gives <paramref name="text"/> back unchanged: every character is
    /// one its code page holds. Of a collation not known (null, or no name SQL Server has), only ASCII.
    /// </summary>
    public static bool Holds(string? collation, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        switch (collation is null ? null : CollationCatalogue.CodePage(collation))
        {
            case null or CollationCatalogue.UnicodeOnly:
                return Ascii.IsValid(text);
            case CollationCatalogue.Utf8:
                return WellFormed(text);
            case { } codePage:
                if (Ascii.IsValid(text))
                    return true;
                var encoding = Encodings.GetOrAdd(codePage, cp => CodePagesEncodingProvider.Instance.GetEncoding(cp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                    ?? throw new InvalidOperationException($"No encoding of code page {cp}."));
                try
                {
                    return encoding.GetString(encoding.GetBytes(text)) == text;
                }
                catch (EncoderFallbackException)
                {
                    return false;
                }
        }
    }

    /// <summary>Whether two collations keep <c>varchar</c> text in one code page, both known.</summary>
    public static bool AreOne(string? a, string? b) =>
        a is not null && b is not null && CollationCatalogue.CodePage(a) is { } page && page != CollationCatalogue.UnicodeOnly && page == CollationCatalogue.CodePage(b);

    /// <summary>Whether every surrogate in <paramref name="text"/> is one of a pair: a lone one comes back from UTF-8 as U+FFFD.</summary>
    private static bool WellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                i++;
            else if (char.IsSurrogate(text[i]))
                return false;
        }

        return true;
    }
}

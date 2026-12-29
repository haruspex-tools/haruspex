using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Haruspex.DifferentialTests.Validation;

/// <summary>
/// Reads JSON as a JavaScript client's <c>JSON.parse</c> does where it holds half of a UTF-16 surrogate pair alone, itself or as an escape
/// (<c>\ud83d</c>). SQL Server sends both, and System.Text.Json refuses both: the first with an <see cref="ArgumentException"/>, the second when the
/// string is read (observed: <c>A_document_that_holds_half_a_surrogate_pair_is_sent_and_checked</c>).
/// </summary>
/// <remarks>
/// Each half is read as U+FFFD, one UTF-16 code unit and one code point as the half is, so every length is checked as it was sent. No value set of the IR holds a
/// half, and none it holds has U+FFFD in its place.
/// </remarks>
internal static class JsonText
{
    private const char Replacement = (char)0xFFFD;

    /// <summary>Parses <paramref name="text"/>. Text that isn't JSON is a <see cref="JsonException"/>, whatever it holds.</summary>
    public static JsonDocument Parse(string text) => JsonDocument.Parse(WithoutHalves(text));

    /// <summary><paramref name="text"/> with U+FFFD for each half of a surrogate pair that stands alone, and every other character as it was.</summary>
    public static string WithoutHalves(string text)
    {
        var read = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            var (unit, length) = UnitAt(text, i);
            if (char.IsHighSurrogate(unit) && UnitAt(text, i + length) is var (next, nextLength) && char.IsLowSurrogate(next) && length == nextLength)
                length += nextLength;
            else if (char.IsSurrogate(unit))
                unit = Replacement;

            if (unit == Replacement)
                read.Append(Replacement);
            else
                read.Append(text, i, length);
            i += length;
        }

        return read.ToString();
    }

    /// <summary>The UTF-16 code unit written at a place, and how many characters it takes: an escape's six or two, or one. NUL at the end.</summary>
    private static (char Unit, int Length) UnitAt(string text, int at)
    {
        if (at >= text.Length)
            return ('\0', 0);
        if (text[at] != '\\' || at + 1 == text.Length)
            return (text[at], 1);
        return text[at + 1] == 'u' && at + 6 <= text.Length && ushort.TryParse(text.AsSpan(at + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit)
            ? ((char)unit, 6)
            : ('\\', 2);
    }
}

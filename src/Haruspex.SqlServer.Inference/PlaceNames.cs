using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The places in a calling body that a call's arguments name, each given a number, so that the same argument written in two places is one argument and the function's body is read once for both
/// (<see cref="ViewSummaries.Function"/>). What the reading says of a number is put back as each call's own place.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only places in the calling body are numbered</b>, and those that are numbers already, from the call this one is read for. The function's body can't name a place in its caller, so it can't make one that is
/// equal to a number's: whatever it compares comes out as it would with the places themselves. A place anywhere else stays, since the body might meet it by another way too.
/// </para>
/// <para>
/// A number is written as a file no source has, between two characters that aren't text, so that 1 can't be read as the start of 10; and all are put back in one pass, so that two that change places aren't confused.
/// </para>
/// </remarks>
internal sealed partial class PlaceNames
{
    private const char Mark = '\uFDD0';

    private readonly SourceSpan reader;
    private readonly List<SourceLocation> places = [];
    private readonly Dictionary<SourceLocation, SourceLocation> numbers = [];
    private bool ambiguous;

    private PlaceNames(SourceSpan reader)
    {
        this.reader = reader;
        Back = new Places(BackPlace, BackText, BackText);
    }

    /// <summary>Puts the call's own places back in what its reading gave.</summary>
    public Places Back { get; }

    /// <summary>
    /// The arguments with their places numbered, and the numbers; null where a message in one may name a place in the calling body, which can't be told from its text for sure, so that the call is read as it is.
    /// </summary>
    /// <param name="arguments">What the call's arguments hold.</param>
    /// <param name="reader">The calling body.</param>
    /// <param name="met">Is given each field of a JSON object the arguments hold, with its places numbered.</param>
    public static (EquatableMap<LocalName, Value> Arguments, PlaceNames Names)? Of(EquatableMap<LocalName, Value> arguments, SourceSpan reader, Action<FieldShape> met)
    {
        var names = new PlaceNames(reader);
        var numbered = new Places(names.Number, names.NumberedPlace, names.NumberedText, met).Of(arguments);
        return names.ambiguous ? null : (numbered, names);
    }

    private SourceLocation Number(SourceLocation at)
    {
        if (at.File is not [Mark, ..] && !reader.Holds(at))
            return at;
        if (!numbers.TryGetValue(at, out var number))
        {
            places.Add(at);
            numbers[at] = number = new SourceLocation($"{Mark}{places.Count.ToString(CultureInfo.InvariantCulture)}{Mark}", 1, 1);
        }

        return number;
    }

    /// <summary>A place written as text, which is one place or, for a reason that names a parameter, no place.</summary>
    private string NumberedPlace(string text) => SourceLocation.TryParse(text, out var at) && Number(at) is var number && number != at ? number.ToString() : text;

    private string NumberedText(string text)
    {
        ambiguous |= text.Contains(reader.File + ":", StringComparison.Ordinal);
        return text.Contains(Mark, StringComparison.Ordinal) ? Numbered().Replace(text, m => SourceLocation.TryParse(m.Value, out var at) ? Number(at).ToString() : m.Value) : text;
    }

    private SourceLocation BackPlace(SourceLocation at) => IndexOf(at.File) is { } index ? places[index] : at;

    private string BackText(string text) =>
        text.Contains(Mark, StringComparison.Ordinal) ? Numbered().Replace(text, m => IndexOf(m.Groups[1].Value) is { } index ? places[index].ToString() : m.Value) : text;

    private int? IndexOf(string file) =>
        file is [Mark, .. var number, Mark] && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= places.Count ? n - 1 : null;

    [GeneratedRegex("(\uFDD0[0-9]+\uFDD0):1:1", RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();
}

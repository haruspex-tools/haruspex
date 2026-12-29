namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The capturing groups of a literal regular-expression pattern, as SQL Server's engine reads them, in the syntax it reads: how
/// many there are and whether each always takes part in a match, which decide how many items <c>REGEXP_MATCHES</c>'
/// <c>substring_matches</c> holds and which may be null. docs/built-in-functions.md, "Regular expressions", explains it.
/// </summary>
/// <remarks>
/// <para>
/// Only the forms observed are read (FunctionObservationTests.SubstringMatches.cs): <c>(</c> and <c>(?P&lt;name&gt;</c> open a
/// group, <c>(?:</c>, <c>(?flags)</c> and <c>(?flags:</c> don't; a backslash escapes the character after it; a bracketed class,
/// with <c>]</c> first, <c>^</c> and <c>[:name:]</c> inside it, holds no group. Anything else (<c>\Q…\E</c>, another <c>(?</c>
/// form, a <c>[</c> inside a class that isn't <c>[:</c>, brackets that don't balance) is not read: a pattern the server refuses
/// gives no rows, and one read otherwise would claim groups it doesn't have.
/// </para>
/// <para>
/// A group always takes part when neither it nor any group around it may match nothing by its quantifier (<c>?</c>, <c>*</c>,
/// <c>{0,…}</c>, lazy or not; a <c>{</c> of any other form is taken to allow none, which claims less), and no alternative
/// (<c>|</c>) is beside it or beside any group around it, since another alternative may be the one that matches. <c>+</c> and
/// <c>{n,…}</c> from 1 keep it taking part. Observed:
/// Substring_matches_gives_null_only_for_a_group_that_may_take_no_part.
/// </para>
/// </remarks>
internal static class RegexpGroups
{
    /// <summary>The flags <c>(?flags)</c> and <c>(?flags:…)</c> may hold.</summary>
    private const string Flags = "imsU-";

    /// <summary>The number of capturing groups in <paramref name="pattern"/>, or null when it is not read.</summary>
    public static int? Count(string pattern) => Read(pattern)?.Count;

    /// <summary>
    /// For each capturing group of <paramref name="pattern"/>, in the order they open, whether it always takes part in a match; null
    /// when the pattern is not read.
    /// </summary>
    public static IReadOnlyList<bool>? Read(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var whole = new Part(null);
        var current = whole;

        // Each capturing group, as the part it sits in and its own part, which says whether it may match nothing.
        var groups = new List<(Part In, Part Own)>();
        var i = 0;
        while (i < pattern.Length)
        {
            switch (pattern[i])
            {
                case '\\':
                    if (i + 1 >= pattern.Length || pattern[i + 1] is 'Q' or 'E')
                        return null;
                    i += 2;
                    continue;
                case '[':
                    if (ClassEnd(pattern, i) is not { } end)
                        return null;
                    i = end;
                    continue;
                case '|':
                    current.HasAlternative = true;
                    break;
                case ')':
                    if (current.Outer is not { } outer)
                        return null;
                    current.MayMatchNothing = MayRepeatNone(pattern, i + 1);
                    current = outer;
                    break;
                case '(':
                    var part = new Part(current);
                    if (i + 1 < pattern.Length && pattern[i + 1] == '?' && !pattern.AsSpan(i + 2).StartsWith("P<", StringComparison.Ordinal))
                    {
                        var j = i + 2;
                        while (j < pattern.Length && Flags.Contains(pattern[j], StringComparison.Ordinal))
                            j++;
                        if (j >= pattern.Length || pattern[j] is not (':' or ')'))
                            return null;
                    }
                    else
                    {
                        groups.Add((current, part));
                    }

                    current = part;
                    break;
            }

            i++;
        }

        if (current != whole)
            return null;

        // A group's own alternatives don't make it optional, only those beside it and around it.
        return [.. groups.Select(g => !g.Own.MayMatchNothing && g.In.Always())];
    }

    /// <summary>Whether the quantifier at <paramref name="at"/>, if any, allows the part before it to match nothing.</summary>
    private static bool MayRepeatNone(string pattern, int at) =>
        at < pattern.Length && pattern[at] switch
        {
            '?' or '*' => true,
            '{' => !(at + 1 < pattern.Length && pattern[at + 1] is >= '1' and <= '9'),
            _ => false,
        };

    /// <summary>Where the class that opens at <paramref name="open"/> ends, the character after its <c>]</c>; null when not read.</summary>
    private static int? ClassEnd(string pattern, int open)
    {
        var i = open + 1;
        if (i < pattern.Length && pattern[i] == '^')
            i++;

        // A ] first is a member, not the end.
        if (i < pattern.Length && pattern[i] == ']')
            i++;
        while (i < pattern.Length)
        {
            switch (pattern[i])
            {
                case ']':
                    return i + 1;
                case '\\':
                    if (i + 1 >= pattern.Length || pattern[i + 1] is 'Q' or 'E')
                        return null;
                    i += 2;
                    continue;
                case '[':
                    var close = i + 1 < pattern.Length && pattern[i + 1] == ':' ? pattern.IndexOf(":]", i + 2, StringComparison.Ordinal) : -1;
                    if (close < 0)
                        return null;
                    i = close + 2;
                    continue;
            }

            i++;
        }

        return null;
    }

    /// <summary>A parenthesised part of the pattern, or the whole of it: whether an alternative is in it, and whether it may match nothing.</summary>
    private sealed class Part(Part? outer)
    {
        public Part? Outer { get; } = outer;

        public bool HasAlternative { get; set; }

        public bool MayMatchNothing { get; set; }

        /// <summary>Whether a group directly in this part always takes part: no alternative here or around, nothing around it optional.</summary>
        public bool Always() => !HasAlternative && (Outer is null || (!MayMatchNothing && Outer.Always()));
    }
}

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// How many capturing groups a literal regular-expression pattern has, as SQL Server's engine counts them, in the syntax it reads: what
/// decides how many items <c>REGEXP_MATCHES</c>' <c>substring_matches</c> holds. README.md, "Regular expressions", explains it.
/// </summary>
/// <remarks>
/// Only the forms observed are read (FunctionObservationTests.SubstringMatches.cs): <c>(</c> and <c>(?P&lt;name&gt;</c> open a
/// group, <c>(?:</c>, <c>(?flags)</c> and <c>(?flags:</c> don't; a backslash escapes the character after it; a bracketed class,
/// with <c>]</c> first, <c>^</c> and <c>[:name:]</c> inside it, holds no group. Anything else (<c>\Q…\E</c>, another <c>(?</c>
/// form, a <c>[</c> inside a class that isn't <c>[:</c>, brackets that don't balance) is not counted: a pattern the server
/// refuses gives no rows, and one read otherwise would claim a count it doesn't have.
/// </remarks>
internal static class RegexpGroups
{
    /// <summary>The flags <c>(?flags)</c> and <c>(?flags:…)</c> may hold.</summary>
    private const string Flags = "imsU-";

    /// <summary>The number of capturing groups in <paramref name="pattern"/>, or null when it is not surely counted.</summary>
    public static int? Count(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var (groups, depth, i) = (0, 0, 0);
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
                case ')':
                    if (--depth < 0)
                        return null;
                    break;
                case '(':
                    depth++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '?')
                    {
                        if (pattern.AsSpan(i + 2).StartsWith("P<", StringComparison.Ordinal))
                        {
                            groups++;
                        }
                        else
                        {
                            var j = i + 2;
                            while (j < pattern.Length && Flags.Contains(pattern[j], StringComparison.Ordinal))
                                j++;
                            if (j >= pattern.Length || pattern[j] is not (':' or ')'))
                                return null;
                        }
                    }
                    else
                    {
                        groups++;
                    }

                    break;
            }

            i++;
        }

        return depth == 0 ? groups : null;
    }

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
}

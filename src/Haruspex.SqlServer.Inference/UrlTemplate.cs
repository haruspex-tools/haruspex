namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The URL an endpoint is declared for (<c>endpoints[].url</c>), and whether a URL a call sends is one of those it stands for. The
/// scheme and the host compare without case, as the server reads them (observed: The_scheme_and_the_host_are_read_without_case);
/// everything after them compares exactly, the query and a fragment included, which the server sends as written (observed:
/// The_path_the_query_and_a_fragment_are_sent_as_written). A <c>{name}</c> stands for text that is never empty and never holds
/// <c>/</c>, <c>?</c>, <c>#</c>, <c>&amp;</c> or <c>=</c>: a segment of the path, or a value of the query; and is never <c>.</c> or
/// <c>..</c>, a dot segment, which the server removes from a path before sending it (observed:
/// Dot_segments_are_removed_from_the_path_before_it_is_sent), so that <c>/plans/.</c> reaches <c>/plans/</c>. Why:
/// docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md.
/// </summary>
internal sealed class UrlTemplate
{
    /// <summary>The characters a <c>{name}</c> never stands for, which end a segment of the path or a value of the query.</summary>
    private const string Ends = "/?#&=";

    /// <summary>The template's parts: a character it holds, or null for a <c>{name}</c>. Its scheme and host are upper case, so that they compare without case.</summary>
    private readonly char?[] parts;

    /// <summary>What may follow the parts.</summary>
    private readonly After after;

    private UrlTemplate(string text, char?[] parts, After after)
    {
        Text = text;
        this.parts = parts;
        this.after = after;
    }

    private enum After
    {
        Nothing,

        /// <summary>Any query, as one may follow an OpenAPI operation's path, which never holds one.</summary>
        AnyQuery,

        /// <summary>Any query or fragment.</summary>
        QueryOrFragment,

        /// <summary>Any text.</summary>
        AnyText,
    }

    /// <summary>The URL as the declaration writes it.</summary>
    public string Text { get; }

    /// <summary>
    /// The template <paramref name="url"/> writes; null when it isn't one, with why: it must be an absolute <c>https</c> URL, its host
    /// written out, each <c>{</c> closed by a <c>}</c> around a name, and no two names side by side, which would leave where one ends
    /// unsaid. With <paramref name="anyQuery"/>, a URL that holds no query stands also for itself followed by <c>?</c> and any
    /// query: the URL of an operation of an OpenAPI document, whose query parameters are the operation's
    /// (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
    /// </summary>
    public static UrlTemplate? Parse(string url, out string problem, bool anyQuery = false)
    {
        ArgumentNullException.ThrowIfNull(url);
        problem = "";
        const string Scheme = "https://";
        if (!url.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) || url.Length == Scheme.Length || Ends.Contains(url[Scheme.Length], StringComparison.Ordinal))
        {
            problem = $"'{url}' is not an https URL with its host: SQL Server calls only https endpoints (31610).";
            return null;
        }

        var host = HostEnd(url);
        if (url.AsSpan(0, host).ContainsAny('{', '}'))
        {
            problem = $"'{url}' has a {{name}} in its host, which only its path or query may have.";
            return null;
        }

        var parts = Host(url, host);
        for (var i = host; i < url.Length; i++)
        {
            switch (url[i])
            {
                case '{':
                    var close = url.IndexOf('}', i);
                    var name = close < 0 ? "" : url[(i + 1)..close];
                    if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                    {
                        problem = $"'{url}' has a '{{' that doesn't close around a name of letters, digits and underscores.";
                        return null;
                    }

                    if (parts.Count > 0 && parts[^1] is null)
                    {
                        problem = $"'{url}' has two {{names}} side by side, so where one ends is not said.";
                        return null;
                    }

                    parts.Add(null);
                    i = close;
                    break;
                case '}':
                    problem = $"'{url}' has a '}}' without its '{{'.";
                    return null;
                default:
                    parts.Add(url[i]);
                    break;
            }
        }

        return new UrlTemplate(url, [.. parts], anyQuery && url.IndexOf('?', host) < 0 ? After.AnyQuery : After.Nothing);
    }

    /// <summary>
    /// A template that matches every URL <paramref name="url"/> may stand for, the URL of an operation whose path isn't one OpenAPI
    /// gives (docs/decisions/0278-an-operation-that-can-t-be-read-answers-for-its-url.md): names side by side are one name; a query or a fragment ends the
    /// path, and any may follow it; and from a brace that isn't one of a pair on, the text may be any, or not there with the <c>/</c> before it. What stands before a <c>}</c> without its
    /// <c>{</c> may be the name, back to the last <c>/</c> or the last whole name, so the text may be any from there.
    /// </summary>
    /// <param name="url">The service's URL, which has no brace, and the path.</param>
    public static UrlTemplate Any(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var host = HostEnd(url);
        var parts = Host(url, host);
        for (var i = host; i < url.Length; i++)
        {
            switch (url[i])
            {
                case '?' or '#' when !Unopened(i):
                    return new UrlTemplate(url, [.. parts], After.QueryOrFragment);
                case '{' when url.IndexOfAny(['{', '}', '/', '?', '#'], i + 1) is var close and >= 0 && url[close] == '}':
                    if (parts[^1] is not null)
                        parts.Add(null);
                    i = close;
                    break;
                case '{':
                    return new UrlTemplate(url, [.. parts], After.AnyText);
                case '}' or '?' or '#':
                    var name = parts.FindLastIndex(p => p is null or '/') + 1;
                    return new UrlTemplate(url, [.. parts[..name]], After.AnyText);
                default:
                    parts.Add(url[i]);
                    break;
            }
        }

        return new UrlTemplate(url, [.. parts], After.QueryOrFragment);

        // Whether the text from a position on is inside a name that lacks its {, which may hold a ? or a #.
        bool Unopened(int from) => url.IndexOfAny(['{', '}'], from) is var brace and >= 0 && url[brace] == '}';
    }

    /// <summary>A template that matches <paramref name="service"/>, a service's URL, and every URL under it.</summary>
    public static UrlTemplate Under(string service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var host = HostEnd(service);
        return new UrlTemplate(service, [.. Host(service, host), .. service[host..].Select(c => (char?)c), '/'], After.AnyText);
    }

    /// <summary>The parts of the scheme and host, the first <paramref name="end"/> characters of <paramref name="url"/>, in upper case, since neither's case counts.</summary>
    private static List<char?> Host(string url, int end) => [.. url[..end].ToUpperInvariant().Select(c => (char?)c)];

    /// <summary>
    /// Whether every URL <paramref name="sent"/> may be is one this template stands for: its text matched exactly, and each number
    /// in it inside a <c>{name}</c>, whose digits are not known.
    /// </summary>
    public bool Matches(SentText sent) => Matches(sent, may: false);

    /// <summary>
    /// Whether any URL <paramref name="sent"/> may be is one this template stands for: as <see cref="Matches(SentText)"/>, or with a
    /// number's characters among the template's own text, or shared between that and a <c>{name}</c>. It may say so of a number its
    /// type can't be, such as <c>007</c>, and never says no of one it can.
    /// </summary>
    public bool MayMatch(SentText sent) => Matches(sent, may: true);

    private bool Matches(SentText sent, bool may)
    {
        ArgumentNullException.ThrowIfNull(sent);

        // The sent text, a character or a whole number at each position; its scheme and host, written in literal text, upper case.
        var text = new List<(char Character, NumberText? Number)>();
        foreach (var part in sent.Parts)
        {
            if (part is SentText.Literal literal)
                text.AddRange(literal.Text.Select(c => (c, (NumberText?)null)));
            else if (part is SentText.Number number)
                text.Add(('\0', number.Written));
        }

        var prefix = string.Concat(text.TakeWhile(c => c.Number is null).Select(c => c.Character));
        var host = HostEnd(prefix);
        if (host == prefix.Length && prefix.Length < text.Count)
            return false; // A number in the host, which no template surely matches, so that none is taken whatever another may match.
        for (var i = 0; i < host; i++)
            text[i] = (char.ToUpperInvariant(prefix[i]), null);

        var memo = new Dictionary<(int, int, bool), bool>();
        return From(0, 0, begun: false);

        // Whether the template from part t matches the text from position s; begun, after a part of the number there, which may end or go on.
        bool From(int t, int s, bool begun)
        {
            if (memo.TryGetValue((t, s, begun), out var known))
                return known;
            return memo[(t, s, begun)] = (begun && From(t, s + 1, begun: false)) || Next(t, s, begun);
        }

        bool Next(int t, int s, bool begun)
        {
            if (t == parts.Length)
                return after == After.AnyText || (!begun && Ended(s));
            if (after == After.AnyText && t == parts.Length - 1 && parts[t] == '/' && !begun && Ended(s))
                return true;
            if (parts[t] is { } c)
            {
                if (s == text.Count)
                    return false;
                if (text[s].Number is not { } written)
                    return text[s].Character == c && From(t + 1, s + 1, begun: false);
                return may
                    && ((char.IsAsciiDigit(c) || (begun ? c == '.' && written.Point : c == '-' && written.Signed)) ? From(t + 1, s, begun: true)
                        : c == '*' && written.Star && !begun && From(t + 1, s + 1, begun: false));
            }

            // A {name}: at least one character, each way it may end.
            for (var end = s + 1; end <= text.Count; end++)
            {
                var (last, number) = text[end - 1];
                if (number is null && Ends.Contains(last, StringComparison.Ordinal))
                    return false;
                if (!IsDotSegment(s, end) && (From(t + 1, end, begun: false) || (may && number is not null && From(t + 1, end - 1, begun: true))))
                    return true;
            }

            return false;
        }

        // Whether the path ends at position s, with only what may follow the template after it.
        bool Ended(int s) =>
            s == text.Count
            || (text[s].Number is null && ((text[s].Character == '?' && after != After.Nothing) || (text[s].Character == '#' && after is After.QueryOrFragment or After.AnyText)));

        // Whether the text from start to end is exactly . or .., which a {name} never stands for.
        bool IsDotSegment(int start, int end) =>
            end - start is 1 or 2 && Enumerable.Range(start, end - start).All(i => text[i] is { Number: null, Character: '.' });
    }

    /// <summary>Where a URL's scheme and host end: at the first <c>/</c>, <c>?</c> or <c>#</c> after <c>://</c>, or its end.</summary>
    private static int HostEnd(string url)
    {
        var start = url.IndexOf("://", StringComparison.Ordinal);
        if (start < 0)
            return url.Length;
        var end = url.IndexOfAny(['/', '?', '#'], start + 3);
        return end < 0 ? url.Length : end;
    }
}

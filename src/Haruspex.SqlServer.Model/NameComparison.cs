namespace Haruspex.SqlServer.Model;

/// <summary>
/// How SQL Server compares two names under one collation, as far as haruspex can tell: the same, different, or not known
/// (<see cref="NameMatch"/>). Every lookup that may take one name for another under a collation (a column through scopes, an
/// alias, a CTE, an object in the module's schema or in <c>dbo</c>) asks it, so that one rule decides them all
/// (docs/decisions/0220-names-are-compared-as-the-collation-compares-them.md).
/// </summary>
/// <remarks>
/// <para>
/// What was observed, on SQL Server 2025 (<c>BindingObservationTests.Collations.cs</c>):
/// </para>
/// <list type="bullet">
/// <item>A name's trailing spaces (U+0020 alone) count for nothing under every collation, binary ones included; a leading space or
/// a trailing tab counts.</item>
/// <item>Under a collation of <see cref="NotPlain"/>'s designators, even names of ASCII characters alone compare by more than case:
/// <c>cH</c> isn't <c>ch</c> where <c>ch</c> is one letter (Czech, Slovak and others), Turkish and Azeri keep <c>i</c> apart from
/// <c>I</c>, and <c>v</c> is <c>w</c> under Finnish_Swedish.</item>
/// <item>Under every other collation, two names of ASCII characters alone are one exactly when they are one ignoring the case of
/// ASCII letters (<c>_CI</c>) or as they are (<c>_CS</c>, <c>_BIN</c>, <c>_BIN2</c>).</item>
/// <item>A character outside ASCII may stand for none or several others: <c>straße</c> is <c>strasse</c> and <c>æ</c> is
/// <c>ae</c> under <c>_CI_AS</c>, <c>é</c> is <c>e</c> under <c>_AI</c>, and some characters are ignored.</item>
/// </list>
/// <para>
/// So two names are <see cref="NameMatch.Unsure"/> when the rules above don't settle them: a pair with a character outside ASCII
/// that could match if each such character stood for any run of characters, empty included; under a collation of those
/// designators, every pair that isn't the same as written; and where the collation isn't known, a pair that differs only in case.
/// </para>
/// </remarks>
public sealed class NameComparison
{
    /// <summary>
    /// Whether a collation that isn't known (a folder of scripts whose config file names none, and the server's, which no source
    /// records) is assumed to compare names of ASCII characters as every collation outside <see cref="NotPlain"/> does, telling only
    /// their case unsettled. Decided 15 Dec 2026, as an assumption the README lists: the strict alternative, every pair not the same
    /// as written unsettled, leaves almost every correlated subquery in such a folder unknown. Set it to false to make it strict.
    /// </summary>
    private const bool AssumePlainWhereNotKnown = true;

    /// <summary>
    /// The designators, with their version, of the collations under which names of ASCII characters alone compare by more than case
    /// (observed: The_collations_that_compare_ascii_names_by_more_than_case_are_exactly_these).
    /// </summary>
    private static readonly HashSet<string> NotPlain = new(StringComparer.OrdinalIgnoreCase)
    {
        "Albanian_100", "Azeri_Cyrillic_100", "Azeri_Latin_100", "Bosnian_Latin_100", "Breton_100", "Corsican_100", "Croatian",
        "Croatian_100", "Czech", "Czech_100", "Danish_Greenlandic_100", "Danish_Norwegian", "Estonian", "Estonian_100",
        "Finnish_Swedish", "Finnish_Swedish_100", "Frisian_100", "Hungarian", "Hungarian_100", "Maori_100", "Mapudungan_100",
        "SQL_Croatian_CP1250", "SQL_Czech_CP1250", "SQL_Danish_Pref_CP1", "SQL_Hungarian_CP1250", "SQL_Latin1_General_CP1254",
        "SQL_Slovak_CP1250", "Serbian_Cyrillic_100", "Serbian_Latin_100", "Slovak", "Slovak_100", "Traditional_Spanish",
        "Traditional_Spanish_100", "Turkish", "Turkish_100", "Uighur_100", "Upper_Sorbian_100", "Vietnamese", "Vietnamese_100",
        "Welsh_100",
    };

    private readonly Rule rule;

    private NameComparison(Rule rule, string describe)
    {
        this.rule = rule;
        Describe = describe;
    }

    private enum Rule
    {
        /// <summary>ASCII names are one ignoring the case of ASCII letters.</summary>
        IgnoringCase,

        /// <summary>ASCII names are one as they are.</summary>
        ByCase,

        /// <summary>ASCII names that differ only in case may or may not be one.</summary>
        CaseNotKnown,

        /// <summary>Names that aren't the same as written may or may not be one.</summary>
        NotModelled,
    }

    /// <summary>
    /// The comparison of a server's collation, which decides variables', temporary tables' and table variables' names and their
    /// columns, and which no source records.
    /// </summary>
    public static NameComparison Server { get; } = NotKnown("a server collation that no project records");

    /// <summary>The comparison of the database's names under <paramref name="collation"/>, or under a collation not known (null).</summary>
    /// <param name="collation">The database's collation, as its source or the config file names it; null when neither does.</param>
    public static NameComparison For(string? collation)
    {
        if (collation is null)
            return NotKnown("a database collation that neither the project nor the config file names");
        if (!CollationCatalogue.IsKnown(collation))
            return new(Rule.NotModelled, $"the collation {collation}, which haruspex doesn't know");
        var describe = $"the collation {collation}";
        if (collation.EndsWith("_BIN", StringComparison.OrdinalIgnoreCase) || collation.Contains("_BIN2", StringComparison.OrdinalIgnoreCase))
            return new(Rule.ByCase, describe);
        var ci = collation.IndexOf("_CI_", StringComparison.OrdinalIgnoreCase);
        var cs = collation.IndexOf("_CS_", StringComparison.OrdinalIgnoreCase);
        var options = ci >= 0 ? ci : cs;
        if (options < 0 || NotPlain.Contains(collation[..options]))
            return new(Rule.NotModelled, describe);
        return new(ci >= 0 ? Rule.IgnoringCase : Rule.ByCase, describe);
    }

    /// <summary>
    /// Whether two names in a namespace where no two may differ only in case are one, as every lookup there takes them: ignoring
    /// case and trailing spaces. Within such a namespace (a table's columns, a schema's objects: reading refuses a pair, HAR1022) a
    /// name in another case than the one it matches is refused where names are compared by case, so the statement never runs.
    /// </summary>
    /// <param name="a">One name.</param>
    /// <param name="b">The other.</param>
    public static bool Folds(string? a, string? b) => Folded.Equals(a, b);

    /// <summary>A comparer for <see cref="Folds"/>, for keys: ignoring case and trailing spaces.</summary>
    public static StringComparer Folded { get; } = new FoldedComparer();

    /// <summary>
    /// Whether two names of ASCII characters alone are always <see cref="NameMatch.Same"/> or <see cref="NameMatch.Different"/>: under
    /// a collation known and outside <see cref="NotPlain"/>'s designators.
    /// </summary>
    public bool SettlesAsciiNames => rule is Rule.IgnoringCase or Rule.ByCase;

    /// <summary>
    /// Whether the two differ only in the case of ASCII letters under a collation not known, which is assumed to settle ASCII names:
    /// every such pair is then one name where the collation ignores case and two where it counts it, all alike, so where one such
    /// match fails, every other does too.
    /// </summary>
    /// <param name="a">One name.</param>
    /// <param name="b">The other.</param>
    public bool DiffersOnlyInCase(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var x = a.AsSpan().TrimEnd(' ');
        var y = b.AsSpan().TrimEnd(' ');
        return rule == Rule.CaseNotKnown && IsAscii(x) && IsAscii(y) && AsciiFolded(x, y) && !x.SequenceEqual(y);
    }

    /// <summary>The collation the comparison stands for, in words for a reason: <c>the collation Latin1_General_100_CS_AS</c>.</summary>
    public string Describe { get; }

    /// <summary>Whether SQL Server takes <paramref name="a"/> and <paramref name="b"/> for one name under this collation.</summary>
    /// <param name="a">One name, as declared or written, without brackets.</param>
    /// <param name="b">The other.</param>
    public NameMatch Compare(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var x = a.AsSpan().TrimEnd(' ');
        var y = b.AsSpan().TrimEnd(' ');
        if (x.SequenceEqual(y))
            return NameMatch.Same;
        if (rule == Rule.NotModelled)
            return NameMatch.Unsure;
        if (AsciiFolded(x, y))
            return rule == Rule.IgnoringCase ? NameMatch.Same : rule == Rule.ByCase && IsAscii(x) && IsAscii(y) ? NameMatch.Different : NameMatch.Unsure;
        return IsAscii(x) && IsAscii(y) ? NameMatch.Different : MayMatch(x, y) ? NameMatch.Unsure : NameMatch.Different;
    }

    private static NameComparison NotKnown(string describe) =>
        AssumePlainWhereNotKnown ? new(Rule.CaseNotKnown, describe) : new(Rule.NotModelled, describe);

    /// <summary>Whether a character is one of the printable ASCII characters, which the rules above settle.</summary>
    private static bool Settled(char c) => c is >= ' ' and <= '~';

    private static bool IsAscii(ReadOnlySpan<char> name)
    {
        foreach (var c in name)
        {
            if (!Settled(c))
                return false;
        }

        return true;
    }

    private static bool AsciiFolded(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        if (x.Length != y.Length)
            return false;
        for (var i = 0; i < x.Length; i++)
        {
            if (Fold(x[i]) != Fold(y[i]))
                return false;
        }

        return true;
    }

    private static char Fold(char c) => c is >= 'a' and <= 'z' ? (char)(c - 32) : c;

    /// <summary>
    /// Whether the two could be one if every character outside ASCII in either stood for any run of characters, empty included, and
    /// ASCII letters matched ignoring case: a star-pattern on each side, which match when some string matches both.
    /// </summary>
    private static bool MayMatch(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        // reachable[i][j]: x[i..] and y[j..] may match.
        var reachable = new bool[x.Length + 1][];
        for (var i = 0; i <= x.Length; i++)
            reachable[i] = new bool[y.Length + 1];
        reachable[x.Length][y.Length] = true;
        for (var i = x.Length; i >= 0; i--)
        {
            for (var j = y.Length; j >= 0; j--)
            {
                if (i == x.Length && j == y.Length)
                    continue;
                var starX = i < x.Length && !Settled(x[i]);
                var starY = j < y.Length && !Settled(y[j]);
                var may = false;
                if (starX)
                    may = reachable[i + 1][j] || (j < y.Length && reachable[i][j + 1]);
                if (!may && starY)
                    may = reachable[i][j + 1] || (i < x.Length && reachable[i + 1][j]);
                if (!may && !starX && !starY && i < x.Length && j < y.Length)
                    may = Fold(x[i]) == Fold(y[j]) && reachable[i + 1][j + 1];
                reachable[i][j] = may;
            }
        }

        return reachable[0][0];
    }

    /// <summary>Compares ignoring case and trailing spaces.</summary>
    private sealed class FoldedComparer : StringComparer
    {
        public override int Compare(string? x, string? y) => OrdinalIgnoreCase.Compare(x?.TrimEnd(' '), y?.TrimEnd(' '));

        public override bool Equals(string? x, string? y) => OrdinalIgnoreCase.Equals(x?.TrimEnd(' '), y?.TrimEnd(' '));

        public override int GetHashCode(string obj)
        {
            ArgumentNullException.ThrowIfNull(obj);
            return OrdinalIgnoreCase.GetHashCode(obj.TrimEnd(' '));
        }
    }
}

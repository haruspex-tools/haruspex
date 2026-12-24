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
/// <c>ae</c> under <c>_CI_AS</c>, <c>é</c> is <c>e</c> under <c>_AI</c>, and some characters are ignored. Only the characters of
/// <see cref="MayStandForAscii"/> ever stand for ASCII ones, or for nothing, on their own; every other one stands only for
/// characters outside ASCII, at least one (Cyrillic <c>н</c> is never <c>i</c>). Those of <see cref="MayCombineWithAscii"/> act on
/// the characters next to them: they make one letter with one (<c>k°</c> is <c>k</c> under <c>Tamazight_100_CI_AI</c>) or repeat the
/// one before (<c>aーー</c> is <c>aaa</c> under <c>Latin1_General_100_CI_AS</c>).</item>
/// <item>A collation that ignores accents takes some letters for their base, the letter they decompose to without their marks:
/// <c>á</c> for <c>a</c>, <c>ά</c> for <c>α</c>. Which ones depends on its designator and version, not on its other options but for a
/// few letters: <c>Icelandic_100_CI_AI</c> keeps <c>á</c> apart, and <c>Hungarian_Technical_100_CS_AI</c> keeps <c>À</c> apart from
/// <c>A</c>. The accent table holds, for each designator, the letters every one of its collations that ignore accents folds (observed:
/// The_letters_each_collation_that_ignores_accents_takes_for_their_base_are_the_table_s, which writes it). A collation that heeds
/// accents takes a few letters with a mark for their base (<c>Ӛ</c> for <c>Ә</c> under <c>Latin1_General_CI_AS</c> and
/// <c>SQL_Latin1_General_CP1_CI_AS</c>), and none is folded under one.</item>
/// </list>
/// <para>
/// Under a collation that ignores accents, each letter of its designator's set is first replaced by its base, which leaves each name
/// one with itself (decision 0226). Then two names are <see cref="NameMatch.Unsure"/> when the rules above don't settle them: a pair
/// with a character outside ASCII that could match if each such character stood for what it may (<see cref="MayMatch"/>); a pair
/// either of which has a character of <see cref="MayCombineWithAscii"/> and isn't the other as written (<see cref="Joins"/>); under a
/// collation of those designators, every pair that isn't the same as written; and where the collation isn't known, a pair that
/// differs only in case.
/// </para>
/// </remarks>
public sealed partial class NameComparison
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
        "Finnish_Swedish", "Finnish_Swedish_100", "Frisian_100", "Hungarian", "Hungarian_100", "Maori_100", "Mapudungan_100", "Mohawk_100",
        "SQL_Croatian_CP1250", "SQL_Czech_CP1250", "SQL_Danish_Pref_CP1", "SQL_Hungarian_CP1250", "SQL_Latin1_General_CP1254",
        "SQL_Slovak_CP1250", "Serbian_Cyrillic_100", "Serbian_Latin_100", "Slovak", "Slovak_100", "Traditional_Spanish",
        "Traditional_Spanish_100", "Turkish", "Turkish_100", "Uighur_100", "Upper_Sorbian_100", "Vietnamese", "Vietnamese_100",
        "Welsh_100",
    };

    private readonly Rule rule;

    /// <summary>
    /// Under a collation that ignores accents, which of the accent table's sets (<see cref="AccentSetOf"/>) holds the letters its
    /// designator takes for their base; -1 under any other.
    /// </summary>
    private readonly int accents;

    /// <summary>The two comparisons this one stands for, where which of them holds is not known (<see cref="Either"/>); null for any other.</summary>
    private readonly (NameComparison One, NameComparison Other)? either;

    private NameComparison(Rule rule, string describe, int accents = -1)
    {
        this.rule = rule;
        Describe = describe;
        this.accents = accents;
    }

    /// <summary>
    /// Either of the two. Where <paramref name="one"/> leaves even names of ASCII characters unsettled, it is reason enough, so it
    /// alone is named.
    /// </summary>
    private NameComparison(NameComparison one, NameComparison other)
        : this(one.Plain && other.Plain ? Rule.CaseNotKnown : Rule.NotModelled, one.SettlesAsciiNames ? $"{one.Describe}, or {other.Describe} if the database was created with it for its catalog" : one.Describe)
    {
        either = (one, other);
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
        var accents = collation.AsSpan(options).Contains("_AI", StringComparison.OrdinalIgnoreCase) && AccentSetOf.TryGetValue(collation[..options], out var set) ? set : -1;
        return new(ci >= 0 ? Rule.IgnoringCase : Rule.ByCase, describe, accents);
    }

    /// <summary>
    /// The comparison of a database's names: under the catalog's collation, which is the database's own unless it was created with
    /// another or is contained. Where nothing says which, the answer is what the database's own and the one other it may have been
    /// given both say; a contained database's settles no pair that those two don't
    /// (docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md).
    /// </summary>
    /// <param name="collation">The database's own collation, or null when nothing names it.</param>
    /// <param name="catalog">One of <see cref="CatalogCollations"/>'s, or null when nothing says.</param>
    public static NameComparison Of(string? collation, string? catalog) => catalog switch
    {
        null => Either(For(collation), For(CatalogCollations.Latin1)),
        _ when string.Equals(catalog, CatalogCollations.DatabaseDefault, StringComparison.OrdinalIgnoreCase) => For(collation),
        _ => For(catalog),
    };

    /// <summary>What both comparisons say, and <see cref="NameMatch.Unsure"/> where they differ: the names are compared by one of them, and nothing says which.</summary>
    /// <param name="one">One comparison.</param>
    /// <param name="other">The other.</param>
    public static NameComparison Either(NameComparison one, NameComparison other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return one.either is null && other.either is null && one.rule == other.rule && one.accents == other.accents ? one : new(one, other);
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

    /// <summary>Whether the comparison takes names of ASCII characters as every collation outside <see cref="NotPlain"/> does, by case or not.</summary>
    private bool Plain => rule != Rule.NotModelled;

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

    /// <summary>
    /// Whether the two are surely one name: what a claim asks before it rests on their being one. A statement that takes a claim away
    /// asks <see cref="May"/> instead, so that a pair not settled never leaves the claim standing.
    /// </summary>
    /// <param name="a">One name, as declared or written, without brackets.</param>
    /// <param name="b">The other.</param>
    public bool Is(string a, string b) => Compare(a, b) == NameMatch.Same;

    /// <summary>Whether the two may be one name: they are, or nothing haruspex knows says they aren't (<see cref="Is"/>).</summary>
    /// <param name="a">One name, as declared or written, without brackets.</param>
    /// <param name="b">The other.</param>
    public bool May(string a, string b) => Compare(a, b) != NameMatch.Different;

    /// <summary>Whether SQL Server takes <paramref name="a"/> and <paramref name="b"/> for one name under this collation.</summary>
    /// <param name="a">One name, as declared or written, without brackets.</param>
    /// <param name="b">The other.</param>
    public NameMatch Compare(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (either is var (one, other))
            return one.Compare(a, b) is var match && match == other.Compare(a, b) ? match : NameMatch.Unsure;
        var x = a.AsSpan().TrimEnd(' ');
        var y = b.AsSpan().TrimEnd(' ');
        if (x.SequenceEqual(y))
            return NameMatch.Same;
        if (rule == Rule.NotModelled || Joins(x) || Joins(y))
            return NameMatch.Unsure;
        if (accents >= 0)
        {
            // Each letter replaced by the base the collation takes it for leaves the name one with itself, so every rule below
            // holds of the names as written (decision 0226).
            x = Unaccented(x);
            y = Unaccented(y);
            if (x.SequenceEqual(y))
                return NameMatch.Same;
        }

        if (AsciiFolded(x, y))
            return rule == Rule.IgnoringCase ? NameMatch.Same : rule == Rule.ByCase && IsAscii(x) && IsAscii(y) ? NameMatch.Different : NameMatch.Unsure;
        return IsAscii(x) && IsAscii(y) ? NameMatch.Different : MayMatch(x, y) ? NameMatch.Unsure : NameMatch.Different;
    }

    /// <summary>
    /// The letter the collation takes <paramref name="c"/> for, as its base without its accents: one of its designator's set of
    /// the accent table, or <paramref name="c"/> itself where it takes it for no other, or doesn't ignore accents.
    /// </summary>
    internal char Unaccented(char c)
    {
        if (accents < 0)
            return c;
        var letters = AccentLetters;
        var at = letters.BinarySearch((ushort)c);
        return at >= 0 && InSet(accents, at) ? (char)AccentBases[at] : c;
    }

    /// <summary>The name with each letter the collation takes for its base replaced by it (<see cref="Unaccented(char)"/>).</summary>
    private ReadOnlySpan<char> Unaccented(ReadOnlySpan<char> name)
    {
        char[]? folded = null;
        for (var i = 0; i < name.Length; i++)
        {
            var c = Unaccented(name[i]);
            if (c == name[i])
                continue;
            folded ??= name.ToArray();
            folded[i] = c;
        }

        return folded ?? name;
    }

    /// <summary>Whether the letter at <paramref name="index"/> of <see cref="AccentLetters"/> is in the accent table's set <paramref name="set"/>.</summary>
    private static bool InSet(int set, int index) => In(AccentSetRanges[AccentSetStarts[set]..AccentSetStarts[set + 1]], (char)index);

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
    /// Whether the two could be one if every character of <see cref="MayStandForAscii"/> (or NUL, or half of a
    /// surrogate pair, which weren't observed) stood for any run of characters, empty included, every other character outside ASCII
    /// for any run of one or more characters outside ASCII, and ASCII letters matched ignoring case: a pattern on each side, which
    /// match when some string matches both. Neither name has a character that joins its neighbours (<see cref="Joins"/>).
    /// </summary>
    private static bool MayMatch(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        var p = Pattern(x);
        var q = Pattern(y);

        // reachable[i][j]: p[i..] and q[j..] may match. A run on either side may match nothing, or take the other side's next single
        // character if their classes meet; a character shared by two runs may as well be left out, so two runs never meet.
        var reachable = new bool[p.Count + 1][];
        for (var i = 0; i <= p.Count; i++)
            reachable[i] = new bool[q.Count + 1];
        reachable[p.Count][q.Count] = true;
        for (var i = p.Count; i >= 0; i--)
        {
            for (var j = q.Count; j >= 0; j--)
            {
                if (i == p.Count && j == q.Count)
                    continue;
                var may = false;
                if (i < p.Count && p[i].Run)
                    may = reachable[i + 1][j] || (j < q.Count && !q[j].Run && Meet(p[i], q[j]) && reachable[i][j + 1]);
                if (!may && j < q.Count && q[j].Run)
                    may = reachable[i][j + 1] || (i < p.Count && !p[i].Run && Meet(p[i], q[j]) && reachable[i + 1][j]);
                if (!may && i < p.Count && j < q.Count && !p[i].Run && !q[j].Run)
                    may = Meet(p[i], q[j]) && reachable[i + 1][j + 1];
                reachable[i][j] = may;
            }
        }

        return reachable[0][0];
    }

    /// <summary>
    /// A name as a pattern: each ASCII character one that matches it ignoring case; each character that may stand for ASCII a run of
    /// any characters; each other one a character outside ASCII followed by a run of them. A name with a character that joins its
    /// neighbours never gets here (<see cref="Joins"/>).
    /// </summary>
    private static List<Step> Pattern(ReadOnlySpan<char> name)
    {
        var steps = new List<Step>(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (StandsForAny(c))
            {
                steps.Add(new Step(Any, Run: true));
            }
            else if (Settled(c))
            {
                steps.Add(new Step(Fold(c), Run: false));
            }
            else
            {
                steps.Add(new Step(Outside, Run: false));
                steps.Add(new Step(Outside, Run: true));
            }
        }

        return steps;
    }

    /// <summary>
    /// Whether a name has a character that may act on the characters next to it (<see cref="Combines"/>): such a name is settled only
    /// against itself. Some collations make one letter of such a character and its neighbour (<c>k°</c> is <c>k</c> under
    /// <c>Tamazight_100_CI_AI</c>), and some repeat the character before it, whatever that is (<c>aーー</c> is <c>aaa</c> and
    /// <c>ａー</c> is <c>aa</c> under <c>Latin1_General_100_CI_AS</c>); a rule for what each does would have to be right for every
    /// sequence of them, and no sweep reaches every sequence.
    /// </summary>
    private static bool Joins(ReadOnlySpan<char> name)
    {
        foreach (var c in name)
        {
            if (!Settled(c) && Combines(c))
                return true;
        }

        return false;
    }

    /// <summary>Whether a character outside printable ASCII may stand for any run: one of <see cref="MayStandForAscii"/>, NUL or half
    /// of a surrogate pair, which weren't observed.</summary>
    private static bool StandsForAny(char c) => !Settled(c) && (c == '\0' || char.IsSurrogate(c) || MayStandForAscii(c));

    /// <summary>Whether a character outside printable ASCII may act on a character next to it: one of
    /// <see cref="MayCombineWithAscii"/>, NUL or half of a surrogate pair, which weren't observed.</summary>
    private static bool Combines(char c) => c == '\0' || char.IsSurrogate(c) || MayCombineWithAscii(c);

    /// <summary>Whether some character is of both steps' classes.</summary>
    private static bool Meet(Step a, Step b) => a.Class == Any || b.Class == Any || a.Class == b.Class;

    /// <summary>The class of every character, in a <see cref="Step"/>.</summary>
    private const char Any = '\0';

    /// <summary>The class of the characters outside ASCII, in a <see cref="Step"/>.</summary>
    private const char Outside = '\u0001';

    /// <summary>
    /// One step of a pattern: one character of a class (an ASCII character folded, <see cref="Outside"/> or <see cref="Any"/>), or
    /// any run of them.
    /// </summary>
    private readonly record struct Step(char Class, bool Run);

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

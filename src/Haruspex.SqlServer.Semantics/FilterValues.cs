namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The values a filter proves a column holds in the rows it keeps (<see cref="CheckReader.ReadFilter"/>), and how the filter
/// compared them, which a later comparison must match to be decided by them (<see cref="Decides"/>).
/// </summary>
/// <param name="Values">The set, with its comparison and its source, the filter.</param>
/// <param name="National">Whether a string literal compared is <c>N'…'</c>, which compares a code-page column by Unicode rules.</param>
/// <param name="Collated">Whether the column or a literal compared carries a <c>COLLATE</c>, which decides the comparison instead.</param>
public sealed record FilterValues(ValueSetFact Values, bool National, bool Collated)
{
    /// <summary>How many values the set holds.</summary>
    public int Count => Values.Numbers is { } numbers ? numbers.Count : Values.Strings is { } strings ? strings.Count : 0;

    /// <summary>
    /// Whether a value that compares equal to this set's item <paramref name="item"/> compares equal to one of
    /// <paramref name="test"/>'s: true or false where that follows from the two comparisons, null where it doesn't. A test is
    /// decided only when it compares as the filter did: the same comparison, fold and kind of literal, and no <c>COLLATE</c> on
    /// either (observed: A_case_compares_as_the_filter_did_only_under_the_same_comparison). Equal where the test names the item
    /// itself, since a comparison holds a string equal to its own text and a number to itself. Unequal where it names no string
    /// that compares equal to the item: under an exact or padded comparison, no other text (numbers by value, strings without
    /// their trailing spaces, as both sets hold them). Under a canonical comparison, whose fold is the collation's equality, equal
    /// where the test names a text of the item's canonical form and unequal where it names none. Under any other collation two
    /// texts may compare equal, so that is never decided.
    /// </summary>
    public bool? Decides(int item, FilterValues test)
    {
        ArgumentNullException.ThrowIfNull(test);
        if (Collated || test.Collated || National != test.National || Values.Comparison != test.Values.Comparison || Values.Fold != test.Values.Fold)
            return null;
        if (Values.Numbers is { } numbers)
        {
            return test.Values.Numbers is { } others ? others.Any(n => n.CompareTo(numbers[item]) == 0) : null;
        }

        if (test.Values.Strings is not { } texts || Values.Strings is not { } own)
            return null;
        var text = own[item];
        if (texts.Contains(text, StringComparer.Ordinal))
            return true;
        return Values.Comparison switch
        {
            ValueComparison.Padded => false,
            ValueComparison.Canonical when Values.Fold is { } fold => texts.Any(t => string.Equals(fold.Fold(t), fold.Fold(text), StringComparison.Ordinal)),
            _ => null,
        };
    }
}

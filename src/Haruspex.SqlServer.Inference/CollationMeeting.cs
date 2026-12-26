namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server makes of strings it compares or combines at once: one <c>COLLATE</c> decides for all of them, else the one collation their
/// columns have, and else they stay as firm as a literal. Two of a kind that differ conflict (observed: <c>RefusedCollationObservationTests</c>;
/// docs/decisions/0257-strings-whose-collations-conflict-refuse-their-module.md).
/// </summary>
/// <param name="Result">The collation of a string made of them; null where it isn't known.</param>
/// <param name="Conflict">Two that conflict, in the order given; null where none do, or it isn't known.</param>
internal sealed record CollationMeeting(StringCollation? Result, (StringCollation One, StringCollation Other)? Conflict = null)
{
    private static readonly CollationMeeting Unknown = new((StringCollation?)null);

    /// <summary>Whether two <c>COLLATE</c>s conflict, which is refused wherever they meet.</summary>
    public bool Explicit => Conflict is { One.Strength: CollationStrength.Explicit };

    /// <summary>What becomes of <paramref name="given"/>; a value among them that is no string counts for nothing.</summary>
    /// <param name="given">The collation of each, null for one that isn't known.</param>
    public static CollationMeeting Of(IReadOnlyList<StringCollation?> given)
    {
        ArgumentNullException.ThrowIfNull(given);
        var strings = given.OfType<StringCollation>().Where(s => s.Strength != CollationStrength.NoString).ToList();
        if (given.Any(s => s is null))
            return Unknown;
        bool? national = strings.Any(s => s.National == true) ? true : strings.Any(s => s.National is null) ? null : false;

        // A national one without a collation gives way to a COLLATE, and otherwise leaves the whole without one.
        if (strings.FirstOrDefault(s => s.Strength == CollationStrength.None) is { } none)
        {
            var others = strings.Where(s => s.Strength != CollationStrength.None).ToList();
            if (strings.Any(s => s.Strength == CollationStrength.None && s.National != true) || Of(others).Conflict is not null)
                return Unknown;
            if (!others.Any(s => s.Strength == CollationStrength.Explicit))
                return new(none);
            strings = others;
        }

        foreach (var strength in new[] { CollationStrength.Explicit, CollationStrength.Column })
        {
            var held = strings.Where(s => s.Strength == strength).ToList();
            if (held.Count == 0)
                continue;
            var differing = held.Skip(1).Select(s => (Other: s, Differs: held[0].DiffersFrom(s, national))).ToList();
            if (differing.Any(d => d.Differs is null))
                return Unknown;
            return differing.FirstOrDefault(d => d.Differs == true).Other is { } other
                ? new(strength == CollationStrength.Explicit ? null : new StringCollation(CollationStrength.None, National: national) { MadeOf = (held[0], other) }, (held[0], other))
                : new(held[0] with { National = national, OfDatabase = held.All(h => h.OfDatabase), WasNational = held.Any(h => h.WasNational) });
        }

        return new(StringCollation.Default(national));
    }
}

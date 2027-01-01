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

    /// <summary>
    /// The type the strings become where one of them is a <c>text</c> or an <c>ntext</c> and they are combined (<see cref="Combining"/>): the server refuses the conflict there, by an error of its
    /// own for each, and leaves no string without a collation (observed: <c>RefusedCollationObservationTests</c>).
    /// </summary>
    public LongText Long { get; private init; }

    /// <summary>What becomes of strings the server combines into one value, as a <c>CASE</c> and a <c>UNION ALL</c> do, where <paramref name="met"/> is what their collations make.</summary>
    /// <param name="met">What they make.</param>
    public static CollationMeeting Combining(CollationMeeting met)
    {
        ArgumentNullException.ThrowIfNull(met);
        return met.Explicit || met.Result is not { Strength: CollationStrength.None, Long: not LongText.None and var type } none ? met
            : none.MadeOf is { } two ? new(null, two) { Long = type } : Unknown;
    }

    /// <summary>What becomes of <paramref name="given"/>; a value among them that is no string counts for nothing.</summary>
    /// <param name="given">The collation of each, null for one that isn't known.</param>
    public static CollationMeeting Of(IReadOnlyList<StringCollation?> given)
    {
        ArgumentNullException.ThrowIfNull(given);
        var strings = given.OfType<StringCollation>().Where(s => s.Strength != CollationStrength.NoString).ToList();
        if (given.Any(s => s is null))
            return Unknown;
        var type = strings.Count == 0 ? LongText.None : strings.Max(s => s.Long);
        bool? national = strings.Any(s => s.National == true) ? true : strings.Any(s => s.National is null) ? null : false;

        // A national one without a collation gives way to a COLLATE, and otherwise leaves the whole without one.
        if (strings.FirstOrDefault(s => s.Strength == CollationStrength.None) is { } none)
        {
            var others = strings.Where(s => s.Strength != CollationStrength.None).ToList();
            if (strings.Any(s => s.Strength == CollationStrength.None && s.National != true) || Of(others).Conflict is not null)
                return Unknown;
            if (!others.Any(s => s.Strength == CollationStrength.Explicit))
                return new(none with { Long = type });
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
                ? new(strength == CollationStrength.Explicit ? null : new StringCollation(CollationStrength.None, National: national) { MadeOf = (held[0], other), Long = type }, (held[0], other))
                : new(held[0] with { National = national, OfDatabase = held.All(h => h.OfDatabase), WasNational = held.Any(h => h.WasNational), Long = type });
        }

        return new(StringCollation.Default(national) with { Long = type });
    }
}

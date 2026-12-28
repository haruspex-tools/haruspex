namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a CTE, <c>inserted</c> or <c>deleted</c> holds, by the hint its name is read with. A CTE's query is read again for a hint only when a source first asks, and what it gives is kept, by all that
/// decides it: the hint. So each source has the same whichever asks first.
/// </summary>
internal sealed class NamedRelation
{
    private readonly Func<NameHint, LocalRelationValues> read;
    private readonly Dictionary<NameHint, LocalRelationValues> known;
    private readonly NameHint hint;

    private NamedRelation(Func<NameHint, LocalRelationValues> read, Dictionary<NameHint, LocalRelationValues> known, NameHint hint)
    {
        this.read = read;
        this.known = known;
        this.hint = hint;
    }

    /// <summary>One whose values are <paramref name="read"/> for a hint.</summary>
    public NamedRelation(Func<NameHint, LocalRelationValues> read)
        : this(read, [], default)
    {
    }

    /// <summary>One that holds the same whatever its name is read with.</summary>
    public NamedRelation(LocalRelationValues values)
        : this(_ => values)
    {
    }

    /// <summary>What it holds.</summary>
    public LocalRelationValues Values
    {
        get
        {
            if (!known.TryGetValue(hint, out var values))
                known[hint] = values = read(hint);
            return values;
        }
    }

    /// <summary>The same relation read with a hint as well as any it is read with already, as one is that another CTE reads.</summary>
    public NamedRelation Under(NameHint other) => hint.And(other) is var both && both == hint ? this : new(read, known, both);
}

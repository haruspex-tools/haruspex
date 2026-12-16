namespace Haruspex.Ir;

/// <summary>
/// How a value of a set relates to its items: exactly (<see cref="IrExactMatch"/>), under the database's string comparison
/// (<see cref="IrCollationMatch"/>), but for trailing spaces (<see cref="IrPaddedMatch"/>), or by the canonical form of a fold the
/// match carries (<see cref="IrCanonicalMatch"/>). Only a canonical match holds a fold, and it holds the fold itself, so a fold beside
/// another match, a canonical match without one and a fold the document lacks can't be built; the writer gathers the document's
/// <c>folds</c> from the matches (<see cref="IrDocumentFolds"/>)
/// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md).
/// </summary>
public abstract record IrValueMatch
{
    /// <summary>Only this assembly derives a case, so the set is closed (docs/decisions/0031-the-model-is-closed-hierarchies-of-records.md).</summary>
    private protected IrValueMatch()
    {
    }

    /// <summary>Every value is one of the items, exactly.</summary>
    public static IrExactMatch Exact { get; } = new();

    /// <summary>Every value equals one of the items under the database's string comparison (<see cref="IrCollationMatch"/>).</summary>
    public static IrCollationMatch Collation { get; } = new();

    /// <summary>Every value is one of the items followed by any number of spaces (<see cref="IrPaddedMatch"/>).</summary>
    public static IrPaddedMatch Padded { get; } = new();
}

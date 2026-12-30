using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>A set the value is drawn from.</summary>
/// <param name="Items">The values, in a stable order. Numbers are exact decimal text.</param>
/// <param name="Match">How a value relates to the items; a canonical match carries its fold (0.20).</param>
/// <param name="From">Every source that narrowed the set.</param>
public sealed record IrValueSet(EquatableArray<IrValue> Items, IrValueMatch Match, EquatableArray<IrFactSource> From)
{
    /// <summary>
    /// An exact set of strings as a <c>padded</c> one, which allows each item followed by any number of spaces, and so every value of
    /// the exact set: its items without their trailing spaces, each once, in ordinal order. Any other set is itself. Where an exact
    /// set meets a padded one, the two are of one match when the exact one is read so.
    /// Why: docs/decisions/0273-a-generated-check-holds-every-fact-the-ir-has.md.
    /// </summary>
    public IrValueSet AsPadded() => Match is IrExactMatch && Items.Count > 0 && Items.All(i => i.IsString)
        ? this with
        {
            Items = [.. Items.Select(i => i.Text.TrimEnd(' ')).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(t => new IrValue(t, IsString: true))],
            Match = IrValueMatch.Padded,
        }
        : this;

    /// <summary>Two sets, the exact one read as padded where the other is padded (<see cref="AsPadded"/>); otherwise both as they are.</summary>
    public static (IrValueSet A, IrValueSet B) Alike(IrValueSet a, IrValueSet b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return (b.Match is IrPaddedMatch ? a.AsPadded() : a, a.Match is IrPaddedMatch ? b.AsPadded() : b);
    }
}

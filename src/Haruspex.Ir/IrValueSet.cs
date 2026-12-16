using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>A set the value is drawn from.</summary>
/// <param name="Items">The values, in a stable order. Numbers are exact decimal text.</param>
/// <param name="Match">How a value relates to the items; a canonical match carries its fold (0.20).</param>
/// <param name="From">Every source that narrowed the set.</param>
public sealed record IrValueSet(EquatableArray<IrValue> Items, IrValueMatch Match, EquatableArray<IrFactSource> From);

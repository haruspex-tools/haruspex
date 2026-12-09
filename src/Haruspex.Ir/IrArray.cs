using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>An array of items.</summary>
/// <param name="Items">The items' type when they are not null.</param>
public sealed record IrArray(IrType Items) : IrType
{
    /// <summary>
    /// Why an item can be null. Empty, the default, means no item is ever null: FOR JSON and the constructors' default
    /// <c>ABSENT ON NULL</c> leave nulls out of arrays, so only <c>NULL ON NULL</c> puts them in.
    /// </summary>
    public EquatableArray<IrNullReason> ItemsNullableBecause { get; init; } = [];

    /// <summary>Whether an item can be null: true exactly when <see cref="ItemsNullableBecause"/> gives a reason.</summary>
    public bool ItemsNullable => ItemsNullableBecause.Count > 0;

    /// <summary>
    /// For an array of a parameter's inferred JSON (0.49) whose items may be null: whether a strict read would fail on a null item,
    /// where no such read is certain to run (under a <c>WHERE</c>, a branch, <c>TOP</c>). The procedure may fail on a null item, so
    /// that one is accepted isn't shown. False for every other array. Why:
    /// docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md.
    /// </summary>
    public bool ItemsMayBeNonNull { get; init; }

    /// <summary>The fewest items a non-null array has, when more than none is proved.</summary>
    public int? MinItems { get; init; }

    /// <summary>The most items it has, when that is bounded.</summary>
    public int? MaxItems { get; init; }
}

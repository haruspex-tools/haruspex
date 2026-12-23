using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <param name="ItemsNullableBecause">Why an item can be null (only under <c>NULL ON NULL</c>); empty when never.</param>
/// <param name="MinItems">The fewest items, when more than none is proved.</param>
/// <param name="MaxItems">The most items, when bounded.</param>
internal sealed record ArrayShape(Shape Items, EquatableArray<IrNullReason> ItemsNullableBecause, int? MinItems = null, int? MaxItems = null) : Shape
{
    /// <summary>Never an <see cref="OpaqueShape"/>.</summary>
    public Shape Items { get; init => field = value.Stated(); } = Items.Stated();

    /// <summary>Whether a strict read not certain to run fails on a null item (<see cref="IrArray.ItemsMayBeNonNull"/>).</summary>
    public bool ItemsMayBeNonNull { get; init; }
}

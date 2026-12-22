using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

internal sealed record ElementShape(Shape Type, EquatableArray<IrNullReason> NullableBecause)
{
    /// <summary>Never an <see cref="OpaqueShape"/>.</summary>
    public Shape Type { get; init => field = value.Stated(); } = Type.Stated();
}

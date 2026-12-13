using Haruspex.Collections;
using Haruspex.Emit.Types.Model;
using Haruspex.Ir;

namespace Haruspex.Emit.Types.Lowering;

/// <summary>A declaration and what decides its file when the module is split (<see cref="TypesSplit"/>).</summary>
/// <param name="Declaration">The declaration.</param>
/// <param name="Object">The procedure it is of, whose module it is in; null for a named type's.</param>
/// <param name="Types">The named types it stands for, every one of whose modules must reach it.</param>
internal sealed record PlacedDeclaration(TypeDeclaration Declaration, IrObject? Object, EquatableArray<string> Types);

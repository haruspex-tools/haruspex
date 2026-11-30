using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>A row's columns without a name, and what a reader by name finds under <c>""</c> for them (<see cref="IrKeyedRow"/>).</summary>
/// <param name="Positions">Each column's place in the row, from one, in order.</param>
/// <param name="Fields">The columns, in order.</param>
/// <param name="Fold">What arrives under <c>""</c>.</param>
public readonly record struct IrKeyedColumns(EquatableArray<int> Positions, EquatableArray<IrField> Fields, IrKeyedFold Fold);

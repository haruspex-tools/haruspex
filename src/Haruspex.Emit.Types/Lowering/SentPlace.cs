namespace Haruspex.Emit.Types.Lowering;

/// <summary>Where a caller sends a scalar: what becomes of a value outside its type differs between them.</summary>
internal enum SentPlace
{
    /// <summary>A parameter of its own.</summary>
    Parameter,

    /// <summary>A column of a table-valued parameter's row, which is changed as a parameter's is, but for a longer one, which fails the call unless its bytes depend on a code page (<see cref="ScalarNotes"/>).</summary>
    Column,

    /// <summary>A value in a parameter's JSON, which the procedure reads as the type.</summary>
    Json,
}

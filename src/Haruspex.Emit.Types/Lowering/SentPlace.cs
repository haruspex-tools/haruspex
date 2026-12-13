namespace Haruspex.Emit.Types.Lowering;

/// <summary>Where a caller sends a scalar: what becomes of a value outside its type was observed for each apart.</summary>
internal enum SentPlace
{
    /// <summary>A parameter of its own.</summary>
    Parameter,

    /// <summary>A column of a table-valued parameter's row, where the server refuses a longer value (error 8037).</summary>
    Column,

    /// <summary>A value in a parameter's JSON, which the procedure reads as the type.</summary>
    Json,
}

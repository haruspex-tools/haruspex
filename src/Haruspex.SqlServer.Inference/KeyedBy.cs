namespace Haruspex.SqlServer.Inference;

/// <summary>What from outside a query it looks up its rows by a whole unique key with (<see cref="Cardinality"/>'s <c>LookedUp</c>), the most that varies.</summary>
internal enum KeyedBy
{
    /// <summary>Nothing from outside: its key is compared with none, or it isn't a lookup by a whole key.</summary>
    Nothing,

    /// <summary>A variable or a parameter: one value for a statement, but one for each row where a function's argument is a column.</summary>
    Variable,

    /// <summary>A column of an enclosing query, or of the rows an <c>APPLY</c> reads it for; or what can't be told.</summary>
    Column,
}

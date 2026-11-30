namespace Haruspex.Ir;

/// <summary>
/// What a reader that keys a row by name, as the mssql driver does, finds under <c>""</c> for a row's columns without a name
/// (<see cref="IrKeyedRow"/>).
/// </summary>
public enum IrKeyedFold
{
    /// <summary>One column without a name: its value, null included.</summary>
    One,

    /// <summary>Several, the first proved never null: an array of every one, in order, each null kept.</summary>
    InOrder,

    /// <summary>
    /// Several, the first possibly null: a NULL before the first value is dropped, so a value, an array of fewer, or null, row by
    /// row. Unknown.
    /// </summary>
    Varies,
}

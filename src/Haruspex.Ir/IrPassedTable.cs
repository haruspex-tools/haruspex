namespace Haruspex.Ir;

/// <summary>
/// A table-valued parameter, which is always <c>READONLY</c> and never <c>OUTPUT</c> (SQL Server refuses the declaration, error
/// 352). Its NULL argument is untested: SQL Server refuses a NULL for it before the body runs (error 206), so inference never walks one.
/// </summary>
public sealed record IrPassedTable : IrPassing
{
    /// <param name="tableType">The key of its type's definition in <see cref="IrDocument.TableTypes"/> (0.26).</param>
    public IrPassedTable(string tableType)
    {
        TableType = tableType;
    }

    /// <summary>The key of its type's definition in <see cref="IrDocument.TableTypes"/> (0.26).</summary>
    public string TableType
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }
}

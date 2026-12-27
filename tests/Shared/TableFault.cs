namespace Haruspex.TestSupport;

/// <summary>A fault SQL Server refuses a table for, and when it finds it.</summary>
/// <param name="Error">The error it gives.</param>
/// <param name="Stage">The stage of a definition it is found in: the server reports one of an earlier stage first, whatever the text's order.</param>
/// <param name="Sql">The columns and constraints with the fault. A <c>#</c> stands for a number that tells a constraint's name from another table's.</param>
public sealed record TableFault(int Error, int Stage, string Sql)
{
    /// <summary>Whether haruspex leaves it unsaid.</summary>
    public bool IsUnsaid { get; init; }

    /// <summary>Whether it is an expression's own that haruspex names, which it does whatever else is in doubt.</summary>
    public bool IsOfAnExpression => !IsUnsaid && Error is 529 or 468 or 206;

    /// <summary>Whether it is one a table type and a table variable may have too: without a constraint's name or a foreign key.</summary>
    public bool IsOfAnyTable => !Sql.Contains("CONSTRAINT", StringComparison.Ordinal) && !Sql.Contains("REFERENCES", StringComparison.Ordinal);

    /// <summary>The fault, by what is written.</summary>
    public override string ToString() => Sql;
}

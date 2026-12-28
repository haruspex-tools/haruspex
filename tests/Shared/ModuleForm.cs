namespace Haruspex.TestSupport;

/// <summary>A form of view or function, and what SQL Server does with it.</summary>
/// <param name="Refused">The error it is refused with, or null where it is created.</param>
/// <param name="Sql">The statement, which creates <c>v</c>.</param>
public sealed record ModuleForm(int? Refused, string Sql)
{
    /// <summary>Whether haruspex counts it as surely created, as it does only where it is of the forms it lists.</summary>
    public bool IsSure { get; init; }

    /// <summary>Whether haruspex stops the run at it, its script being no T-SQL to it.</summary>
    public bool IsUnread { get; init; }

    /// <summary>What <see cref="Reader"/> gives a function's parameters.</summary>
    public string Arguments { get; init; } = "";

    /// <summary>A procedure that reads it and then has an error of its own (8155), which the server gives only where it is there.</summary>
    public string Reader
    {
        get
        {
            var name = Sql.Split(' ', '(')[2];
            if (Sql.StartsWith("CREATE FUNCTION", StringComparison.Ordinal))
            {
                if (!Sql.Contains("RETURNS TABLE", StringComparison.Ordinal) && !Sql.Contains("RETURNS @r TABLE", StringComparison.Ordinal))
                    return $"CREATE PROCEDURE dbo.p AS SELECT 5 AS z FROM dbo.host WHERE {name}({Arguments}) = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)";
                name += $"({Arguments})";
            }

            return $"CREATE PROCEDURE dbo.p AS SELECT 5 AS z FROM {name} AS q CROSS JOIN (SELECT 1) AS d";
        }
    }

    /// <summary>The statement.</summary>
    public override string ToString() => Sql;
}

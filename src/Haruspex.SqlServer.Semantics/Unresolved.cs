namespace Haruspex.SqlServer.Semantics;

/// <summary>A column reference that can't be bound for certain, and why.</summary>
public abstract record Unresolved : Resolution
{
    private protected Unresolved(BindingProblem problem)
    {
        Problem = problem ?? throw new ArgumentNullException(nameof(problem));
    }

    /// <summary>Why, located at the reference.</summary>
    public BindingProblem Problem { get; }

    /// <summary>
    /// The error SQL Server refuses the reference with whatever the collation, where that is certain: 207 for a column no source
    /// has, 209 for a name two sources of the nearest scope have. Null where the collation, a property of a column's type or
    /// anything else could decide otherwise; the warning HAR2110 is given only where it is set.
    /// </summary>
    public int? Refusal { get; init; }
}

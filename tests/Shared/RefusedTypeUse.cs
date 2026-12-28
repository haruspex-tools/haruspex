namespace Haruspex.TestSupport;

/// <summary>A module <c>dbo.p</c> that names a type SQL Server refuses to create.</summary>
/// <param name="Error">The error the server gives it, or null where it creates it.</param>
/// <param name="Sql">Its definition.</param>
/// <param name="Read">What a procedure that reads it says; null where it is a procedure itself.</param>
public sealed record RefusedTypeUse(int? Error, string Sql, string? Read = null)
{
    /// <summary>Whether haruspex says that it is refused for the type.</summary>
    public bool IsSaid { get; init; } = true;
}

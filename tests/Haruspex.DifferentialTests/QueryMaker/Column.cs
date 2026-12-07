namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A column of the query maker's schema, as the generator and the data maker see it.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="Type">Its SQL type as declared, or for a computed column as SQL Server describes it.</param>
/// <param name="Family">Its family.</param>
/// <param name="Nullable">Whether it may hold NULL.</param>
/// <param name="Computed">Whether SQL Server computes it, so no row gives it a value.</param>
/// <param name="Identity">Whether SQL Server numbers it, so no row gives it a value.</param>
internal sealed record Column(string Name, string Type, Family Family, bool Nullable, bool Computed = false, bool Identity = false)
{
    /// <summary>Whether a row gives it a value.</summary>
    public bool Inserted => !Computed && !Identity;
}

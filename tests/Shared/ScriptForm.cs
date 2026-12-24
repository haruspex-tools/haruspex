namespace Haruspex.TestSupport;

/// <summary>A script that says <c>CREATE TABLE dbo.t</c>, whose own definition the server would take, among other statements.</summary>
/// <param name="IsThere">Whether the table is there once SQL Server has run the script.</param>
/// <param name="Batches">Its batches.</param>
public sealed record ScriptForm(bool IsThere, params IReadOnlyList<string> Batches)
{
    /// <summary>Whether haruspex holds the table in doubt though the server leaves it there.</summary>
    public bool IsDoubted { get; init; }

    /// <summary>Its batches, as the script has them.</summary>
    public override string ToString() => string.Join("\nGO\n", Batches);
}

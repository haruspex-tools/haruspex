namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A constraint or an index of a table made from a seed, with what the data maker needs to keep to it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Columns">The columns it reads.</param>
/// <param name="Inside">What follows <c>CONSTRAINT name</c> inside the <c>CREATE TABLE</c>, or an empty text.</param>
internal sealed record TableRule(string Name, IReadOnlyList<string> Columns, string Inside)
{
    /// <summary>A statement of its own after the <c>CREATE TABLE</c>: an index, or one that adds or disables a constraint.</summary>
    public string After { get; init; } = "";

    /// <summary>For a <c>CHECK</c> of one column, the literals its rows take: those it allows, its edges first, and what it doesn't when it is disabled.</summary>
    public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary>Whether a <c>CHECK</c> lets its column be NULL, as one whose condition is then unknown does.</summary>
    public bool TakesNull { get; init; } = true;

    /// <summary>For a <c>CHECK</c> of two columns, whether a row's literals meet it.</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? Holds { get; init; }
}

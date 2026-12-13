namespace Haruspex.TestSupport;

/// <summary>One construct whose answer changes at a level.</summary>
/// <param name="Construct">The construct, as the page's row names it.</param>
/// <param name="Body">The procedure's one statement, which gives one column, <c>a</c>.</param>
/// <param name="From">The first level that gives <paramref name="FromThere"/>.</param>
/// <param name="Below">What every level below <paramref name="From"/> gives.</param>
/// <param name="FromThere">What <paramref name="From"/> and every level above it give.</param>
internal sealed record LevelDifference(string Construct, string Body, int From, LevelAnswer Below, LevelAnswer FromThere)
{
    /// <summary>What the session sets before the call, where the difference shows only then.</summary>
    public string Session { get; init; } = "";

    /// <summary>The batch that creates the procedure, <c>dbo.difference</c>.</summary>
    public string Procedure => $"CREATE OR ALTER PROCEDURE dbo.difference AS\n{Body}";

    /// <summary>The answer at a level.</summary>
    public LevelAnswer At(int level) => level < From ? Below : FromThere;
}

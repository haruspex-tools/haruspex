namespace Haruspex.SqlServer.Model;

/// <summary>
/// What the config file's <c>assume</c> block has haruspex take to be so, though SQL Server doesn't promise it. Each gives back claims that a rare race can
/// break, each is off unless declared, and each one declared is recorded in the document
/// (<c>docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md</c>).
/// </summary>
/// <param name="ScansFindEachKeyOnce">
/// Whether a scan of committed, current rows is taken to meet each key once, so that a row another session moves meanwhile is neither returned twice nor
/// missed (<c>docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md</c>). It says nothing of rows read uncommitted, or under <c>FOR SYSTEM_TIME</c>.
/// </param>
public sealed record Assumptions(bool ScansFindEachKeyOnce = false)
{
    /// <summary>Nothing assumed, which is the default.</summary>
    public static Assumptions None { get; } = new();

    /// <summary>The name of each assumption a declaration may make, in order.</summary>
    public static IReadOnlyList<string> Names { get; } = [ScansFindEachKeyOnceName];

    /// <summary>The names of the assumptions declared, in order.</summary>
    public IReadOnlyList<string> Declared => ScansFindEachKeyOnce ? [ScansFindEachKeyOnceName] : [];

    /// <summary>These assumptions with the one named <paramref name="name"/> (one of <see cref="Names"/>) declared, or not.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The name is not one of <see cref="Names"/>.</exception>
    public Assumptions With(string name, bool on) => name switch
    {
        ScansFindEachKeyOnceName => this with { ScansFindEachKeyOnce = on },
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not the name of an assumption."),
    };

    private const string ScansFindEachKeyOnceName = "scansFindEachKeyOnce";
}

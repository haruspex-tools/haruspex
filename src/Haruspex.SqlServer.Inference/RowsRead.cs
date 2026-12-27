namespace Haruspex.SqlServer.Inference;

/// <summary>
/// How a whole body, a view's or a function's, reads its tables where it is used: what the query that reads it passes down to every table
/// under it. Each part takes claims away, so a body is read once for each way (<see cref="ViewSummaries"/>).
/// </summary>
/// <param name="Uncommitted">
/// Under a <c>NOLOCK</c> or <c>READUNCOMMITTED</c> hint, or in a statement that reads uncommitted: a scan may meet a row twice or miss it, and a row may be
/// one that a constraint is about to refuse.
/// </param>
/// <param name="Scanned">By a scan that a hint asks for, which may meet a row twice or miss it.</param>
/// <param name="History">Under <c>FOR SYSTEM_TIME</c>, in any form: a row may be one the table held once, which its constraints never judged.</param>
/// <param name="Versions">Whether that is in a form other than <c>AS OF</c>, which gives a row for each version of a key.</param>
internal readonly record struct RowsRead(bool Uncommitted = false, bool Scanned = false, bool History = false, bool Versions = false)
{
    /// <summary>Whether a scan may meet a row twice, so that no key claims one row.</summary>
    public bool MayRepeat => Uncommitted || Scanned;

    /// <summary>Read in either way, or both.</summary>
    /// <param name="other">The other way.</param>
    public RowsRead With(RowsRead other) => new(Uncommitted || other.Uncommitted, Scanned || other.Scanned, History || other.History, Versions || other.Versions);
}

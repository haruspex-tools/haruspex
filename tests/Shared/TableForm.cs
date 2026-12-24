namespace Haruspex.TestSupport;

/// <summary>
/// A <c>CREATE TABLE</c> and what SQL Server does with it: the error it refuses it for, or null where it creates it. One list for the
/// tests of what haruspex says of a module over the table and for those that ask a server, so that neither can drift from the other.
/// </summary>
/// <param name="Refused">The first error the server gives, or null where it creates the table.</param>
/// <param name="Sql">The table.</param>
/// <param name="Before">What the project creates before it.</param>
public sealed record TableForm(int? Refused, string Sql, IReadOnlyList<string> Before)
{
    /// <summary>A form, with what comes before it listed.</summary>
    public TableForm(int? refused, string sql, params string[] before)
        : this(refused, sql, (IReadOnlyList<string>)before)
    {
    }

    /// <summary>Whether haruspex says nothing of a module over the table though the server creates it, for want of being sure.</summary>
    public bool IsDoubted { get; init; }

    /// <summary>Whether haruspex doesn't read the table at all, and says so of its script instead (HAR1001, HAR1013 or HAR1022).</summary>
    public bool IsUnread { get; init; }

    /// <summary>The table's name.</summary>
    public string Table => Sql.Split(' ')[2];

    /// <summary>The form, by the table and what comes before it.</summary>
    public override string ToString() => string.Join("; ", [Sql, .. Before]);
}

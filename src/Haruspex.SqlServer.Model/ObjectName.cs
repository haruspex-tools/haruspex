namespace Haruspex.SqlServer.Model;

/// <summary>
/// An object's name, <c>schema.name</c>, and for an object of another database the database as a body names it
/// (<c>[$(Ledger)].ledger.entry</c>). Compared ignoring case, which is an assumption: the database's collation decides how
/// SQL Server compares an object's name, and a case-sensitive one tells <c>dbo.Item</c> from <c>dbo.ITEM</c>. The two ways agree
/// for every project that deploys unless it defines two objects whose names differ only in case, which reading refuses
/// (HAR1002, HAR1022, decision 0119), or two that some change of case makes one, as <c>Cafe</c> may be <c>Café</c> beside
/// <c>cafe</c>: neither is known where the project writes a name that is neither's (decision 0265).
/// </summary>
/// <param name="Schema">The schema, such as <c>dbo</c>.</param>
/// <param name="Name">The object's name within its schema.</param>
/// <param name="Database">
/// Null for an object of the database being read, which is almost every name; otherwise the other database, as a three-part name
/// in a body writes it: a name (<c>master</c>) or a SQLCMD variable (<c>$(Ledger)</c>).
/// </param>
public readonly record struct ObjectName(string Schema, string Name, string? Database = null)
{
    private static readonly StringComparer Comparer = NameComparison.Folded;

    /// <summary>Whether every part is equal, ignoring case and trailing spaces (<see cref="NameComparison.Folded"/>).</summary>
    public bool Equals(ObjectName other) =>
        Comparer.Equals(Schema, other.Schema) && Comparer.Equals(Name, other.Name) && Comparer.Equals(Database, other.Database);

    /// <summary>A hash code consistent with <see cref="Equals(ObjectName)"/>.</summary>
    public override int GetHashCode() =>
        HashCode.Combine(Comparer.GetHashCode(Schema ?? ""), Comparer.GetHashCode(Name ?? ""), Comparer.GetHashCode(Database ?? ""));

    /// <summary>Whether <paramref name="other"/> is written as this name is, but for spaces after a part.</summary>
    /// <param name="other">A name of this database.</param>
    public bool IsWritten(ObjectName other) =>
        Schema.TrimEnd(' ') == other.Schema.TrimEnd(' ') && Name.TrimEnd(' ') == other.Name.TrimEnd(' ');

    /// <summary>
    /// The name as the IR writes it, bracketing a part only where it must be (empty, a dot or bracket in it, or a space at its end), and
    /// a database's where it is a SQLCMD variable too, as a body must write one. T-SQL needs brackets for more (a space anywhere, a hyphen,
    /// a quote, a semicolon), so this is the IR's id, not a name to send: the database module brackets every part itself
    /// (docs/decisions/0222-a-procedure-is-executed-by-its-name-with-every-part-bracketed.md).
    /// </summary>
    public override string ToString() => DatabasePrefix + Quote(Schema) + "." + Quote(Name);

    /// <summary>The database part the name starts with, and its dot (<c>[$(Ledger)].</c>); empty for this database.</summary>
    public string DatabasePrefix => Database is null ? "" : QuoteDatabase(Database) + ".";

    private static string Quote(string part) =>
        part.Length == 0 || part.EndsWith(' ') || part.Contains('.', StringComparison.Ordinal) || part.Contains('[', StringComparison.Ordinal) || part.Contains(']', StringComparison.Ordinal)
            ? Bracketed(part)
            : part;

    private static string QuoteDatabase(string part) => part.Contains('$', StringComparison.Ordinal) ? Bracketed(part) : Quote(part);

    private static string Bracketed(string part) => "[" + part.Replace("]", "]]", StringComparison.Ordinal) + "]";
}

namespace Haruspex.SqlServer.Inference;

/// <summary>What a count of a query's rows takes the server to do with a key (<see cref="Cardinality.Of"/>). Only <see cref="Claimed"/> is ever claimed, and <see cref="Plain"/> of a statement's own query.</summary>
internal enum CountedAs
{
    /// <summary>As it may: a key bounds nothing where it may be read uncommitted, or by a scan.</summary>
    Claimed,

    /// <summary>
    /// As it may for a plain lookup (<see cref="PlainLookup"/>), of which SQL Server was seen to seek the key whatever other index the table has: for a statement's own query, and
    /// what that reads through a name. The rest is as for <see cref="Claimed"/>.
    /// </summary>
    Plain,

    /// <summary>As though it sought every key, for the note that a scan costs the claim (<see cref="RepeatedRows"/>).</summary>
    Sought,

    /// <summary>
    /// As though a scan took every key away, so that only what no scan can repeat bounds it: a <c>TOP (1)</c> or an aggregate. The note isn't given for a source that is
    /// one row this way.
    /// </summary>
    Keyless,

    /// <summary>
    /// As though every row it read were committed too, so that a hint takes no key away: for the warning that a query may return
    /// several rows (<see cref="SeveralObjects"/>), which a key the SQL already writes answers.
    /// </summary>
    Committed,
}

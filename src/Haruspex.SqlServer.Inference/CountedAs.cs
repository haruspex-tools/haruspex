namespace Haruspex.SqlServer.Inference;

/// <summary>What a count of a query's rows takes the server to do with a key (<see cref="Cardinality.Of"/>). Only <see cref="Claimed"/> is ever claimed.</summary>
internal enum CountedAs
{
    /// <summary>As it may: a key bounds nothing where it may be read uncommitted, or by a scan.</summary>
    Claimed,

    /// <summary>As though it sought every key, for the note that a scan costs the claim (<see cref="RepeatedRows"/>).</summary>
    Sought,

    /// <summary>
    /// As though every row it read were committed too, so that a hint takes no key away: for the warning that a query may return
    /// several rows (<see cref="SeveralObjects"/>), which a key the SQL already writes answers.
    /// </summary>
    Committed,
}

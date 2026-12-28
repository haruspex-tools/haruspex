namespace Haruspex.SqlServer.Inference;

/// <summary>
/// How many rows a body's own table may hold at a point on its paths. Any number is the default, so that a table nobody counted holds that.
/// </summary>
internal enum HeldRows
{
    /// <summary>Any number.</summary>
    Many,

    /// <summary>None: nothing was inserted since it was created.</summary>
    None,

    /// <summary>One at most, whatever a scan does: one statement inserted into it, and that wrote one row at most (<see cref="Row.Rows"/>).</summary>
    AtMostOne,

    /// <summary>
    /// One at most, unless the query that filled it met its row twice, as a scan or a read of uncommitted data may: only every row read committed has it at one
    /// (<see cref="Row.CommittedRows"/>).
    /// </summary>
    OneUnlessRepeated,
}

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// How many rows a body's own table may hold at a point on its paths, for the warning HAR2111 alone: no claim rests on it. Any number
/// is the default, so that a table nobody counted holds that.
/// </summary>
internal enum HeldRows
{
    /// <summary>Any number.</summary>
    Many,

    /// <summary>None: nothing was inserted since it was created.</summary>
    None,

    /// <summary>One at most: one statement inserted into it, and that wrote one row at most.</summary>
    AtMostOne,
}

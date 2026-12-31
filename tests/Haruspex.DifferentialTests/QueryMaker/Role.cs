namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>What a node of a generated procedure is, which decides how the shrinker may make it smaller.</summary>
internal enum Role
{
    /// <summary>Text with nothing to shrink: a keyword, a name.</summary>
    Fixed,

    /// <summary>A scalar expression of <see cref="Node.Family"/>: the shrinker may put a NULL or a literal of the family in its place.</summary>
    Expression,

    /// <summary>A search condition.</summary>
    Predicate,

    /// <summary>A query, which a set operation's operand or a CTE may replace.</summary>
    Query,

    /// <summary>A table source in a FROM clause.</summary>
    Source,

    /// <summary>A clause or keyword the statement holds without (WHERE, TOP, DISTINCT, ORDER BY): the shrinker may drop it.</summary>
    Optional,

    /// <summary>A list whose items are its children, written with <see cref="Node.Parts"/>[1] between them: the shrinker may drop an item.</summary>
    List,

    /// <summary>A statement of the procedure's body.</summary>
    Statement,

    /// <summary>A string holding a statement, its one child: its text is the child's with each quote doubled.</summary>
    Quoted,
}

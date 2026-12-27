namespace Haruspex.SqlServer.Inference;

/// <summary>How firmly a string holds to its collation beside another, as SQL Server decides it (<see cref="CollationMeeting"/>).</summary>
internal enum CollationStrength
{
    /// <summary>The value is no string, so it has no collation: a number, a date or a <c>uniqueidentifier</c>.</summary>
    NoString,

    /// <summary>It gives way to any other: a literal's, a variable's, a scalar function's result's.</summary>
    Default,

    /// <summary>A column's, and what a function makes of one.</summary>
    Column,

    /// <summary>The one a <c>COLLATE</c> names.</summary>
    Explicit,

    /// <summary>It has none, since it was made of columns of two.</summary>
    None,
}

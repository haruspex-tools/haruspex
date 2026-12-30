namespace Haruspex.SqlServer.Semantics;

/// <summary>What SQL Server makes of the name of a column that <c>FOR XML EXPLICIT</c> writes (<see cref="ExplicitNames"/>).</summary>
public enum ExplicitName
{
    /// <summary>It takes the name.</summary>
    Taken,

    /// <summary>It isn't an element's name, <c>!</c> and a tag's number (6802).</summary>
    NoTag,

    /// <summary>It ends in a directive the server doesn't know (6824).</summary>
    NoDirective,

    /// <summary>It names another element than a column before it does for the same tag (6812).</summary>
    OtherElement,

    /// <summary>It isn't known here which it is.</summary>
    Unknown,
}

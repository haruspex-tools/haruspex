namespace Haruspex.SqlServer.Semantics;

/// <summary>Where a cursor is known, as the statement says.</summary>
public enum CursorScope
{
    /// <summary>The statement doesn't say.</summary>
    Unsaid,

    /// <summary>In the body that declares it.</summary>
    Local,

    /// <summary>In the whole session.</summary>
    Global,
}

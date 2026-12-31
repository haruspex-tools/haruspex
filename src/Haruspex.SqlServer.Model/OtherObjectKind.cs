namespace Haruspex.SqlServer.Model;

/// <summary>What an <see cref="OtherObject"/> is.</summary>
public enum OtherObjectKind
{
    /// <summary>An aggregate, whose code is in an assembly.</summary>
    Aggregate,

    /// <summary>A queue.</summary>
    Queue,

    /// <summary>A rule that columns and types can be bound to.</summary>
    Rule,

    /// <summary>A default that columns and types can be bound to.</summary>
    Default,

    /// <summary>A security policy.</summary>
    SecurityPolicy,
}

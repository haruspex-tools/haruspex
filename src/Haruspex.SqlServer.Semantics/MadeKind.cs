namespace Haruspex.SqlServer.Semantics;

/// <summary>What a statement in a body makes (<see cref="WrittenName.Made"/>).</summary>
public enum MadeKind
{
    /// <summary>Something whose kind the statement doesn't say, as one that <c>ALTER SCHEMA … TRANSFER</c> moves.</summary>
    Unsaid,

    /// <summary>A table, an external one included.</summary>
    Table,

    /// <summary>A view.</summary>
    View,

    /// <summary>A procedure.</summary>
    Procedure,

    /// <summary>A function.</summary>
    Function,

    /// <summary>A trigger.</summary>
    Trigger,

    /// <summary>A synonym.</summary>
    Synonym,

    /// <summary>A sequence.</summary>
    Sequence,

    /// <summary>A type.</summary>
    Type,

    /// <summary>An XML schema collection.</summary>
    XmlSchemaCollection,

    /// <summary>An assembly.</summary>
    Assembly,

    /// <summary>An aggregate.</summary>
    Aggregate,

    /// <summary>A default that columns and types can be bound to.</summary>
    Default,

    /// <summary>A rule that columns and types can be bound to.</summary>
    Rule,

    /// <summary>A security policy.</summary>
    SecurityPolicy,

    /// <summary>A queue.</summary>
    Queue,

    /// <summary>A cursor.</summary>
    Cursor,
}

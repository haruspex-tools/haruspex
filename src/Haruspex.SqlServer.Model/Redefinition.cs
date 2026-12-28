using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A statement that changes an object after its definition, in a way the model does not apply: <c>ALTER TABLE</c>
/// that changes columns, <c>DROP TABLE</c>, or an <c>ALTER</c>, <c>DROP</c> or second definition of a procedure, function or
/// view in another script than its definition, or under a condition in the same one.
/// </summary>
/// <remarks>
/// A folder of scripts does not say the order they run in, so which definition is in effect is unknown. The model
/// records the doubt rather than guessing an order; readers should not trust the object's definition. Where the order is known,
/// the change is still one the model doesn't apply (<see cref="Timing"/>). Saying so in words is a reader's job (<c>Redefinitions.Why</c> in Haruspex.SqlServer.Semantics).
/// </remarks>
/// <param name="Name">The object changed.</param>
/// <param name="Statement">The kind of statement.</param>
/// <param name="At">Where the statement is.</param>
public sealed record Redefinition(ObjectName Name, RedefiningStatement Statement, SourceLocation At)
{
    /// <summary>When the statement runs beside the definition.</summary>
    public RedefinitionTiming Timing { get; init; }

    /// <summary>Whether the statement takes a name that isn't written as a literal, so that the object may be another than the one it changes.</summary>
    public bool IsOfAny { get; init; }

    /// <summary>
    /// Whether the statement may be about another object instead: a SQLCMD variable that nothing sets is part of the name it writes, or of the one the
    /// object is defined by, and the deployment gives the value.
    /// </summary>
    public bool IsThroughVariable { get; init; }

    /// <summary>The name that some text writes as neither this object's nor another's, but which may be either's; null for any other change.</summary>
    public Respelling? Respelling { get; init; }

    /// <summary>
    /// The name another definition gives, which differs from the one this statement writes in case alone: the two are one object or two by whether the database's
    /// collation counts case. Either that isn't known, or it does and a string makes the second object, which the model doesn't hold. Null for any other change.
    /// </summary>
    public ObjectName? InAnotherCaseThan { get; init; }
}

using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A name a fragment writes, what is done to what it names, and what it means (<see cref="WrittenNames"/>).</summary>
/// <param name="Parts">The name as written; for a trigger that <c>ALL</c> names, <c>ALL</c>.</param>
/// <param name="Use">What is done to what it names.</param>
/// <param name="Operations">For a write, what it does; none for any other use.</param>
/// <param name="Meaning">What it means.</param>
/// <param name="At">Where the name is.</param>
/// <param name="Statement">Where the innermost statement that writes it is.</param>
public sealed record WrittenName(NameParts Parts, NameUse Use, WriteOperations Operations, NameMeaning Meaning, SourceLocation At, SourceLocation Statement)
{
    /// <summary>The name's parts joined by dots, without brackets.</summary>
    public string Text => Parts.ToString();

    /// <summary>Whether the statement depends on the whole list of its columns: <c>SELECT *</c>, or an <c>INSERT</c> that lists none.</summary>
    public bool AllColumns { get; init; }

    /// <summary>The statement that does it, in capitals, where its operations alone don't say: <c>BULK INSERT</c>; null for any other.</summary>
    public string? How { get; init; }

    /// <summary>Whether the statement makes the object, so that the name is its definition: <c>CREATE TABLE</c>, <c>SELECT … INTO</c>, <c>DECLARE c CURSOR</c>.</summary>
    public bool Makes => Made is not null;

    /// <summary>For a statement that makes the object, what it makes; null for any other.</summary>
    public MadeKind? Made { get; init; }

    /// <summary>For a type's name, whether the statement makes or reads a value of it, which runs an assembly's code where it is a CLR type.</summary>
    public bool MayRun { get; init; }

    /// <summary>Whether the query reads the rows of an earlier time (<c>FOR SYSTEM_TIME</c>), which a temporal table keeps in its history table.</summary>
    public bool IsOverTime { get; init; }

    /// <summary>
    /// Whether it may be the name of a part of an object, such as a constraint, instead of an object's: the statement then acts on an object whose name it doesn't write.
    /// </summary>
    public bool MayBePart { get; init; }

    /// <summary>Whether it is in SQL that is run from a string.</summary>
    public bool IsDynamic { get; init; }

    /// <summary>Whether only a string that is an object's name says so, which may be data: <c>WHERE name = N'dbo.hive'</c>.</summary>
    public bool IsString { get; init; }
}

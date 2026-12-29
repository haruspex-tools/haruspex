using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A name a fragment writes, what is done to what it names, and what it means (<see cref="WrittenNames"/>).</summary>
/// <param name="Text">The name as written, its parts joined by dots without brackets; for a trigger that <c>ALL</c> names, <c>ALL</c>.</param>
/// <param name="Use">What is done to what it names.</param>
/// <param name="Operations">For a write, what it does; none for any other use.</param>
/// <param name="Meaning">What it means.</param>
/// <param name="At">Where the name is.</param>
/// <param name="Statement">Where the innermost statement that writes it is.</param>
public sealed record WrittenName(string Text, NameUse Use, WriteOperations Operations, NameMeaning Meaning, SourceLocation At, SourceLocation Statement)
{
    /// <summary>Whether the statement depends on the whole list of its columns: <c>SELECT *</c>, or an <c>INSERT</c> that lists none.</summary>
    public bool AllColumns { get; init; }

    /// <summary>The statement that does it, in capitals, where its operations alone don't say: <c>BULK INSERT</c>; null for any other.</summary>
    public string? How { get; init; }

    /// <summary>Whether the statement makes the object, so that the name is its definition: <c>CREATE TABLE</c>, <c>SELECT … INTO</c>, <c>DECLARE c CURSOR</c>.</summary>
    public bool Makes { get; init; }
}

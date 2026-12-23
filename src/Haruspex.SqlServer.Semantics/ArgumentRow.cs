namespace Haruspex.SqlServer.Semantics;

/// <summary>What one built-in function's arguments may be, for calls of some numbers of them (<see cref="ArgumentTypes"/>).</summary>
/// <param name="function">The function.</param>
/// <param name="least">The fewest arguments the row is for.</param>
/// <param name="most">The most, each number from the fewest to it observed.</param>
/// <param name="patterns">What each argument may be, in order; the last is every later argument's too.</param>
public sealed class ArgumentRow(BuiltInFunction function, int least, int most, params string[] patterns)
{
    /// <summary>The function.</summary>
    public BuiltInFunction Function => function;

    /// <summary>The fewest arguments the row is for.</summary>
    public int Least => least;

    /// <summary>The most.</summary>
    public int Most => most;

    /// <summary>Whether the row is for a call with <c>DISTINCT</c>, rather than one without.</summary>
    public bool Distinct { get; init; }

    /// <summary>
    /// Whether the row is only for a call whose last argument is a column: a percentile's sort by a constant (5309), and
    /// <c>TEXTPTR</c> of anything else (280), are other errors.
    /// </summary>
    public bool LastIsColumn { get; init; }

    /// <summary>Whether SQL Server refuses any type as an argument, counted from 0. Where it refuses none, the argument's type doesn't matter.</summary>
    public bool Matters(int argument) => Pattern(argument).AsSpan().ContainsAnyExcept('.');

    /// <summary>
    /// What SQL Server does with a type as an argument: takes it (no error), or refuses it with one. <c>Said</c> is false where the
    /// table doesn't say: another argument's type changes the answer, or the type isn't in the table.
    /// </summary>
    /// <param name="argument">The argument, counted from 0.</param>
    /// <param name="type">Its type; null for the NULL literal.</param>
    public (bool Said, string? Error) Of(int argument, ScalarType? type) => ArgumentTypes.Answer(Pattern(argument), type);

    private string Pattern(int argument) => patterns[Math.Min(argument, patterns.Length - 1)];
}

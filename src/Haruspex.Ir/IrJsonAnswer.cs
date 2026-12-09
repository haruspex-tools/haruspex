namespace Haruspex.Ir;

/// <summary>Whether a JSON value belongs to an IR type (<see cref="IrJsonValues"/>): yes, no, or can't say.</summary>
public enum IrJsonAnswer
{
    /// <summary>The type admits the value.</summary>
    Yes,

    /// <summary>The type refuses the value.</summary>
    No,

    /// <summary>
    /// Not judged: the type holds something the evaluator doesn't decide, such as a <c>time</c> format, a value set matched by a
    /// collation, or a type that isn't JSON content.
    /// </summary>
    CantSay,
}

namespace Haruspex.Ir;

/// <summary>What kind of use stops a parameter's JSON being inferred (<see cref="IrContentNotInferred"/>).</summary>
public enum IrNotInferredBecause
{
    /// <summary>
    /// A use other than an understood read (<c>OPENJSON</c>, <c>JSON_VALUE</c>, <c>JSON_QUERY</c> of the parameter itself, or a test
    /// of it for NULL): an assignment, a call it is passed to, dynamic SQL, an expression. Any of these may keep a
    /// key the reads don't, or let through a value they fail on, so no schema can be claimed.
    /// </summary>
    OtherUse,

    /// <summary>
    /// A test of the parameter by <c>ISJSON</c>: the procedure may handle text that isn't JSON, which a function taking a JSON value
    /// can't send, so the parameter stays a string.
    /// </summary>
    IsJsonTest,

    /// <summary>A read whose path isn't a literal of keys alone: a variable, an index, a wildcard, or text the reader doesn't read.</summary>
    PathNotRead,

    /// <summary>
    /// Passed whole to a procedure or function whose own JSON for it can't be taken (6n-b): one outside the project, not found,
    /// recursive, declared, taking it as <c>OUTPUT</c> or through a conversion that changes its text, or whose parameter is itself
    /// not inferred. The detail names the callee and its reason.
    /// </summary>
    Callee,
}

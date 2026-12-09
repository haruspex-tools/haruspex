namespace Haruspex.Ir;

/// <summary>How the application's generated code reacts to what it doesn't know, which decides whether an addition fits (<see cref="IrFit"/>).</summary>
/// <remarks>A value the operation is given, not part of the format: nothing in the IR file is one.</remarks>
public readonly record struct IrFitOptions
{
    /// <summary>
    /// Whether the application's schemas refuse a key their type doesn't list, and its functions a result set after those they
    /// know (<c>"objects": "strict"</c>); by default they set both aside (docs/decisions/0008-objects-strip-unknown-keys-by-default.md,
    /// docs/decisions/0063-a-function-ignores-result-sets-after-those-it-knows.md).
    /// </summary>
    public bool StrictObjects { get; init; }

    /// <summary>
    /// Whether a parameter's JSON content, declared or inferred, is judged: what the application may send against what the
    /// procedure now takes. <c>check --baseline</c> asks for it; the combining of <c>generate --baseline</c> doesn't, since a
    /// combined parameter whose content the two databases give otherwise is a string, which moves a refusal to the server by design
    /// (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md). Why:
    /// docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md.
    /// </summary>
    public bool Content { get; init; }
}

namespace Haruspex.Ir;

/// <summary>
/// Why a parameter the body reads as JSON has no <see cref="IrParameter.InferredContent"/> (0.49): the first use of it, in the order
/// of the text, that the inference doesn't follow, so that a person can change it, or declare the parameter's JSON instead. Written
/// only where the body reads the parameter as JSON at least once, so that a parameter no read treats as JSON says nothing. Why:
/// docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
/// </summary>
/// <param name="Because">What kind of use it is.</param>
/// <param name="Detail">The use, in words: <c>@order is passed to dbo.audit</c>.</param>
/// <param name="At">Where it is, as <c>path:line:column</c>.</param>
public sealed record IrContentNotInferred(IrNotInferredBecause Because, string Detail, string At);

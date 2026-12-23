namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a <see cref="Value"/> gives for its shape when that isn't known but something of the value is: that it is JSON, as a
/// <c>json</c> column's is, or when it may be null, as a <c>NOT NULL</c> column of a type haruspex doesn't model says. Only a value
/// gives one, and it decides (<see cref="Value.Shape"/>): inside JSON, and in the IR, it is the unknown it stands for.
/// </summary>
/// <remarks>
/// A rule may hand back an operand whose shape is an <see cref="UnknownShape"/> as its own result, since that claims nothing. Handing
/// back one of these would claim the operand's kind and nullability of the result: that <c>DATALENGTH(j)</c> is JSON, or that a
/// <c>CASE</c> without an <c>ELSE</c> is never null. A case of its own keeps such a value out of every test for an unknown.
/// </remarks>
/// <param name="Why">Why the shape isn't known.</param>
internal sealed record OpaqueShape(UnknownShape Why) : Shape;

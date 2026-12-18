namespace Haruspex.Ir;

/// <summary>
/// A place whose claim rests on something that could not be typed: its type is unknown, or its type is known and it may be null
/// because of the unknown, given to a variable or column it reads that keeps its type (docs/decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md).
/// <see cref="IrUnknownPlaces.TypeIsKnown(IrDocument, IrUnknown)"/> tells which.
/// </summary>
/// <param name="Object">The id of the object it belongs to.</param>
/// <param name="Path">Where in the object, such as <c>results[0].lines[].name</c>.</param>
/// <param name="Reason">One of <see cref="IrUnknownReason"/>.</param>
/// <param name="Detail">A human-readable explanation.</param>
/// <param name="At">The source location of the construct, as <c>path:line:column</c>.</param>
public sealed record IrUnknown(string Object, string Path, IrUnknownReason Reason, string Detail, string At);

using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A table's or function's name as a statement writes it, and what it means here (<see cref="StatementNames.InBindingOrder"/>).</summary>
/// <param name="Written">The name's parts as written, joined by dots.</param>
/// <param name="Kind">What it means.</param>
/// <param name="Found">The object of the project it names, for <see cref="WrittenObjectKind.Found"/>: a table, a view, a function or a synonym.</param>
public sealed record WrittenObject(string Written, WrittenObjectKind Kind, SchemaObject? Found);

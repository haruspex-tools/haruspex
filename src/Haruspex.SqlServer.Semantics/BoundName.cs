namespace Haruspex.SqlServer.Semantics;

/// <summary>A default or a rule that <c>sp_bindefault</c> or <c>sp_bindrule</c> gives a column or a type, which then has it for every write (<see cref="WrittenNames.Bound"/>).</summary>
/// <param name="To">What the column's table, or the type, means.</param>
/// <param name="Name">The default or the rule; null where <c>sp_unbindefault</c> or <c>sp_unbindrule</c> takes one away.</param>
public sealed record BoundName(NameMeaning To, WrittenName? Name);

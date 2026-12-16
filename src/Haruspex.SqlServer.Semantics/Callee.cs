namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The function a call of a table-valued function in FROM names: one of the project, or why none. An unqualified name means
/// the one object of that name, of any kind, when exactly one schema searched has it, as a table's does (SQL Server looks in the
/// caller's default schema, then in <c>dbo</c>), and a synonym means what it stands for.
/// </summary>
/// <remarks>A closed hierarchy: <see cref="KnownCallee"/>, <see cref="AmbiguousCallee"/>, <see cref="MissingCallee"/>, <see cref="NotAFunctionCallee"/>, <see cref="ChangedCallee"/> and <see cref="ForeignCallee"/>. XML's <c>nodes()</c>, which the parser reads as a call too, is an <see cref="XmlNodesCall"/>.</remarks>
public abstract record Callee
{
    private protected Callee()
    {
    }
}

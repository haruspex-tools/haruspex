using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>A statement that says something of an object other than a module's body: a table's definition, a key added to one, an index, a security policy.</summary>
/// <param name="Statement">The statement, which may be inside another.</param>
/// <param name="From">The kept statement that holds it, whose span its places are given in.</param>
/// <param name="Owner">The name it writes of the object it is about, always with a schema; its database is null where that is this one.</param>
/// <param name="Kind">What it makes; null for one that only changes or adds to an object.</param>
/// <param name="IsType">Whether the object is a type.</param>
/// <param name="Runs">Whether it runs whenever its script does and the script is one that defines the database.</param>
internal sealed record Declaration(TSqlStatement Statement, KeptStatement From, NameParts Owner, string? Kind, bool IsType, bool Runs)
{
    /// <summary>The object's name, as one of this database.</summary>
    public ObjectName Name => new(Owner.Schema ?? "dbo", Owner.Name);
}

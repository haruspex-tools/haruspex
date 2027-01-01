using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>A statement that says something of an object, in a script or in a module's body: a table's definition, a key added to one, an index, a security policy.</summary>
/// <param name="Statement">The statement, which may be inside another.</param>
/// <param name="From">The kept statement or the body that holds it, whose span its places are given in.</param>
/// <param name="Owner">
/// The name it writes of the object it is about; its database is null where that is this one. Its schema is null only in a body, where a name without one is the caller's.
/// </param>
/// <param name="Kind">What it makes; null for one that only changes or adds to an object.</param>
/// <param name="IsType">Whether the object is a type.</param>
/// <param name="Runs">Whether it runs whenever its script does and the script is one that defines the database.</param>
/// <param name="InBody">Whether it is in a module's body, which may never run.</param>
internal sealed record Declaration(TSqlStatement Statement, KeptStatement From, NameParts Owner, string? Kind, bool IsType, bool Runs, bool InBody)
{
    /// <summary>Whether it is in SQL that is run from a string, so that it may never run.</summary>
    public bool IsDynamic { get; init; }

    /// <summary>The object's name, as one of this database.</summary>
    public ObjectName Name => new(Owner.Schema ?? "dbo", Owner.Name);
}

using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>A module's body, with the names in it.</summary>
/// <param name="Id">The module's id.</param>
/// <param name="Stands">Whether it surely is the module's definition: otherwise another statement defines, changes or drops the module too.</param>
/// <param name="Names">The names in it.</param>
internal sealed record ReadBody(string Id, bool Stands, WrittenNames Names);

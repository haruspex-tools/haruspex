using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// The ids of the graph's nodes: a prefix for each set of names SQL Server keeps apart, a colon and the name. The prefix has no colon and a part that holds a dot or a bracket is
/// bracketed, so no two names have one id.
/// </summary>
internal static class NodeIds
{
    /// <summary>A set's name, which its ids begin with.</summary>
    /// <param name="set">The set.</param>
    public static string Prefix(WantedSet set) => set switch
    {
        WantedSet.Objects => "object",
        WantedSet.Types => "type",
        WantedSet.XmlSchemaCollections => "xml",
        WantedSet.Assemblies => "assembly",
        WantedSet.DatabaseTriggers => "ddl-trigger",
        WantedSet.ServerTriggers => "server-trigger",
    };

    /// <summary>The id of a script, by its path in the source.</summary>
    /// <param name="path">The path.</param>
    public static string OfScript(string path) => "script:" + path;

    /// <summary>The id of a query file, by its path from the config file's folder.</summary>
    /// <param name="path">The path.</param>
    public static string OfQuery(string path) => "query:" + path;

    /// <summary>The set an object's name is in.</summary>
    /// <param name="named">The object.</param>
    public static WantedSet SetOf(SchemaObject named) => named switch
    {
        UserType => WantedSet.Types,
        XmlSchemaCollection => WantedSet.XmlSchemaCollections,
        _ => WantedSet.Objects,
    };

    /// <summary>An object's id.</summary>
    /// <param name="named">The object.</param>
    public static string Of(SchemaObject named) => Of(SetOf(named), named.Name.ToString());

    /// <summary>The id of a name in a set.</summary>
    /// <param name="set">The set.</param>
    /// <param name="name">The name, its parts bracketed where they must be.</param>
    public static string Of(WantedSet set, string name) => $"{Prefix(set)}:{name}";

    /// <summary>
    /// A name of another database or server, or of one of the system's or a statement's objects, each part it is written with: a part that is left out, as in
    /// <c>ledger..entry</c>, is <c>[]</c>.
    /// </summary>
    /// <param name="parts">The name as written.</param>
    public static string Written(NameParts parts)
    {
        var server = parts.Server is { } linked ? new ObjectName("", "", linked).DatabasePrefix : "";
        return server + new ObjectName(parts.Schema ?? "", parts.Name, parts.Database ?? (parts.Server is null ? null : "")).ToString();
    }
}

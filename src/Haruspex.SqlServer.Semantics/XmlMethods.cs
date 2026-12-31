namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The catalogue of an <c>xml</c> value's methods, by name: what <see cref="BuiltInFunctions"/> is for the functions, kept apart
/// because a method is called on a value, never alone. <c>nodes()</c> is read in <c>FROM</c> (<see cref="XmlNodesCall"/>), and
/// <c>modify()</c>, not listed, only in an <c>UPDATE</c>'s <c>SET</c>.
/// </summary>
public static class XmlMethods
{
    /// <summary>
    /// The method of this exact name, in lower case; null for any other. SQL Server matches it so whatever the database's collation (observed:
    /// <c>An_xml_method_s_name_is_matched_exactly_in_lower_case</c>): beside a column, <c>doc.Value(…)</c> is a call of the function in the schema <c>doc</c>, and it refuses the rest.
    /// The one place a method's name is compared.
    /// </summary>
    public static XmlMethod? Named(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name switch
        {
            "value" => XmlMethod.Value,
            "exist" => XmlMethod.Exist,
            "query" => XmlMethod.Query,
            "nodes" => XmlMethod.Nodes,
            _ => null,
        };
    }

    /// <summary>Whether this is the name of <c>modify()</c>, matched as the others are.</summary>
    /// <param name="name">A method's name, as written.</param>
    public static bool IsModify(string name) => name == "modify";
}

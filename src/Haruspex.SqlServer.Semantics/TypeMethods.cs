using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The methods that a column of each type has, by which SQL Server tells a call such as <c>doc.value('/a', 'int')</c> from one of the function <c>value</c> in the schema <c>doc</c>.
/// </summary>
/// <remarks>
/// It takes the call for a method, and refuses it as ambiguous (327) where the function exists too, only where the type has a method of that exact name and, for a system CLR type, of as
/// many arguments. It calls the function otherwise. Observed, for each listed here: <c>A_method_hides_a_function_only_by_its_exact_name_and_arguments</c>. One left out only claims less.
/// </remarks>
public static class TypeMethods
{
    /// <summary>The type <c>xml</c>, whose methods hide a function whatever their arguments.</summary>
    public const string Xml = "xml";

    /// <summary>
    /// Whether <paramref name="call"/> is a method a <c>SET</c> changes a column of this type by: <c>.WRITE</c> in any case, of a string or binary column of max length, or
    /// <c>.modify</c> as written, of an <c>xml</c> or <c>json</c> one. Any other, or one with another number of arguments, is refused for that (258, 227, 313, 6506; observed: <c>SetColumnObservationTests</c>).
    /// </summary>
    /// <param name="call">The call, whose target is the column.</param>
    /// <param name="type">The column's type, or null where it isn't known.</param>
    public static bool Changes(FunctionCall call, ScalarType? type)
    {
        ArgumentNullException.ThrowIfNull(call);
        return type switch
        {
            { Length: -1, Type: var text } when text.IsAnyOf(BuiltInType.NVarChar, BuiltInType.VarChar, BuiltInType.VarBinary) => call.Parameters.Count == 3 && Name(call).Equals("WRITE", StringComparison.OrdinalIgnoreCase),
            { Type: var document } when document == BuiltInType.Xml => call.Parameters.Count == 1 && Name(call) == "modify",
            { Type: var document } when document == BuiltInType.Json => call.Parameters.Count == 2 && Name(call) == "modify",
            _ => false,
        };
    }

    private static string Name(FunctionCall call) => call.FunctionName is { Value: var name } ? name : "";

    private static readonly (string Name, int Arguments)[] OfBothSpatial =
    [
        ("AsGml", 0), ("AsTextZM", 0), ("BufferWithTolerance", 3), ("Filter", 1), ("InstanceOf", 1), ("IsValidDetailed", 0), ("MakeValid", 0), ("Reduce", 1),
        ("STArea", 0), ("STAsBinary", 0), ("STAsText", 0), ("STBuffer", 1), ("STContains", 1), ("STConvexHull", 0), ("STDifference", 1), ("STDimension", 0), ("STDisjoint", 1),
        ("STDistance", 1), ("STEndPoint", 0), ("STEquals", 1), ("STGeometryN", 1), ("STGeometryType", 0), ("STIntersection", 1), ("STIntersects", 1), ("STIsClosed", 0),
        ("STIsEmpty", 0), ("STIsValid", 0), ("STLength", 0), ("STNumGeometries", 0), ("STNumPoints", 0), ("STOverlaps", 1), ("STPointN", 1), ("STStartPoint", 0),
        ("STSymDifference", 1), ("STUnion", 1), ("STWithin", 1), ("ToString", 0),
    ];

    private static readonly Dictionary<string, HashSet<(string Name, int Arguments)>> OfClr = new(NameComparison.Folded)
    {
        ["geography"] = [.. OfBothSpatial, ("EnvelopeAngle", 0), ("NumRings", 0), ("ReorientObject", 0), ("RingN", 1)],
        ["geometry"] =
        [
            .. OfBothSpatial, ("STBoundary", 0), ("STCentroid", 0), ("STCrosses", 1), ("STEnvelope", 0), ("STExteriorRing", 0), ("STInteriorRingN", 1), ("STIsRing", 0),
            ("STIsSimple", 0), ("STNumInteriorRing", 0), ("STPointOnSurface", 0), ("STRelate", 2), ("STTouches", 1),
        ],
        ["hierarchyid"] = [("GetAncestor", 1), ("GetDescendant", 2), ("GetLevel", 0), ("GetReparentedValue", 2), ("IsDescendantOf", 1), ("ToString", 0)],
    };

    /// <summary>Each method listed of a system CLR type, with how many arguments it takes.</summary>
    public static IEnumerable<(string Type, string Method, int Arguments)> Listed => OfClr.SelectMany(t => t.Value.Select(m => (t.Key, m.Name, m.Arguments)));

    /// <summary>The properties of the system CLR types, as the documentation gives them.</summary>
    private static readonly HashSet<string> Properties = new(StringComparer.Ordinal) { "HasM", "HasZ", "IsNull", "Lat", "Long", "M", "STSrid", "STX", "STY", "Z" };

    /// <summary>Whether a type of the system's has a method of this name and number of arguments, one that changes a column (<see cref="Changes"/>) among them. A CLR type of the project's may have one too.</summary>
    /// <param name="method">The name as written.</param>
    /// <param name="arguments">How many arguments the call gives.</param>
    public static bool IsSystems(string method, int arguments) =>
        XmlMethods.Named(method) is not null || (method == "modify" && arguments is 1 or 2) || (arguments == 3 && method.Equals("WRITE", StringComparison.OrdinalIgnoreCase))
        || OfClr.Values.Any(methods => methods.Contains((method, arguments)));

    /// <summary>Whether a type of the system's has a property of this name. A CLR type of the project's may have one too.</summary>
    /// <param name="property">The name as written.</param>
    public static bool IsSystems(string property) => Properties.Contains(property);

    /// <summary>The type whose methods are known that a column is of; null for one that has none, and for a CLR type of the project's, whose methods the source doesn't give.</summary>
    /// <param name="type">The type as declared; null where there is none.</param>
    public static string? Of(SqlType? type) => type switch
    {
        { Kind: SqlTypeKind.Xml } => Xml,
        { Kind: SqlTypeKind.Named, Name: var name } when OfClr.ContainsKey(name) => name,
        _ => null,
    };

    /// <summary>The type <c>geography</c> or <c>geometry</c>, in lower case, where a type's name as written is one of them, with or without its schema; null for any other.</summary>
    /// <param name="type">The name, or null where there is none.</param>
    public static string? Spatial(SchemaObjectName? type) => Spatial(type?.BaseIdentifier.Value);

    /// <summary>The same of a type's name alone.</summary>
    /// <param name="type">The name, or null where there is none.</param>
    public static string? Spatial(string? type) => "geography".Equals(type, StringComparison.OrdinalIgnoreCase) ? "geography"
        : "geometry".Equals(type, StringComparison.OrdinalIgnoreCase) ? "geometry" : null;

    /// <summary>Whether a call of this name and number of arguments on a column of the type is surely a method's.</summary>
    /// <param name="type">What <see cref="Of"/> gives; null for a type whose methods aren't known.</param>
    /// <param name="method">The name as written.</param>
    /// <param name="arguments">How many arguments the call gives.</param>
    public static bool Has(string? type, string method, int arguments) =>
        type is not null && (type == Xml ? XmlMethods.Named(method) is XmlMethod.Value or XmlMethod.Query or XmlMethod.Exist : OfClr.TryGetValue(type, out var methods) && methods.Contains((method, arguments)));
}

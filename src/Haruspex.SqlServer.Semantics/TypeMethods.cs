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

    private static readonly ScalarType Bit = ScalarType.Of(BuiltInType.Bit);
    private static readonly ScalarType Int = ScalarType.Of(BuiltInType.Int);
    private static readonly ScalarType SmallInt = ScalarType.Of(BuiltInType.SmallInt);
    private static readonly ScalarType Float = ScalarType.Of(BuiltInType.Float);
    private static readonly ScalarType XmlValue = ScalarType.Of(BuiltInType.Xml);
    private static readonly ScalarType Text = ScalarType.CharacterString(national: true, varying: true, BuiltInType.NVarChar.MostLength);
    private static readonly ScalarType LongText = ScalarType.CharacterString(national: true, varying: true, -1);
    private static readonly ScalarType Bytes = ScalarType.ByteString(varying: true, -1);

    /// <summary>Each method both <c>geography</c> and <c>geometry</c> have, with what it gives: null for a value of the type it is called on.</summary>
    private static readonly KeyValuePair<(string Name, int Arguments), ScalarType?>[] OfBothSpatial =
    [
        .. Giving(null, ("BufferWithCurves", 1), ("BufferWithTolerance", 3), ("CurveToLineWithTolerance", 2), ("MakeValid", 0), ("Reduce", 1), ("STBuffer", 1), ("STConvexHull", 0), ("STCurveN", 1),
            ("STCurveToLine", 0), ("STDifference", 1), ("STEndPoint", 0), ("STGeometryN", 1), ("STIntersection", 1), ("STPointN", 1), ("STStartPoint", 0), ("STSymDifference", 1), ("STUnion", 1),
            ("ShortestLineTo", 1)),
        .. Giving(Bit, ("Filter", 1), ("InstanceOf", 1), ("STContains", 1), ("STDisjoint", 1), ("STEquals", 1), ("STIntersects", 1), ("STIsClosed", 0), ("STIsEmpty", 0), ("STIsValid", 0),
            ("STOverlaps", 1), ("STWithin", 1)),
        .. Giving(Int, ("MinDbCompatibilityLevel", 0), ("STDimension", 0), ("STNumCurves", 0), ("STNumGeometries", 0), ("STNumPoints", 0)),
        .. Giving(Float, ("STArea", 0), ("STDistance", 1), ("STLength", 0)),
        .. Giving(XmlValue, ("AsGml", 0)),
        .. Giving(LongText, ("AsTextZM", 0), ("STAsText", 0), ("ToString", 0)),
        .. Giving(Text, ("IsValidDetailed", 0), ("STGeometryType", 0)),
        .. Giving(Bytes, ("AsBinaryZM", 0), ("STAsBinary", 0)),
    ];

    private static readonly Dictionary<string, Dictionary<(string Name, int Arguments), ScalarType?>> OfClr = new(NameComparison.Folded)
    {
        ["geography"] = new(
        [
            .. OfBothSpatial,
            .. Giving(null, ("EnvelopeCenter", 0), ("ReorientObject", 0), ("RingN", 1)), // cspell:disable-line (the server's name)
            .. Giving(Int, ("NumRings", 0)),
            .. Giving(Float, ("EnvelopeAngle", 0)),
        ]),
        ["geometry"] = new(
        [
            .. OfBothSpatial,
            .. Giving(null, ("STBoundary", 0), ("STCentroid", 0), ("STEnvelope", 0), ("STExteriorRing", 0), ("STInteriorRingN", 1), ("STPointOnSurface", 0)),
            .. Giving(Bit, ("STCrosses", 1), ("STIsRing", 0), ("STIsSimple", 0), ("STRelate", 2), ("STTouches", 1)),
            .. Giving(Int, ("STNumInteriorRing", 0)),
        ]),
        ["hierarchyid"] = new(
        [
            .. Giving(null, ("GetAncestor", 1), ("GetDescendant", 2), ("GetReparentedValue", 2)),
            .. Giving(Bit, ("IsDescendantOf", 1)),
            .. Giving(SmallInt, ("GetLevel", 0)),
            .. Giving(Text, ("ToString", 0)),
        ]),
    };

    /// <summary>Each property of the system CLR types, which every one of them that has it gives as one type.</summary>
    private static readonly Dictionary<string, (BuiltInType[] Of, ScalarType Gives)> OfProperties = new(StringComparer.Ordinal)
    {
        ["HasM"] = ([BuiltInType.Geography, BuiltInType.Geometry], Bit),
        ["HasZ"] = ([BuiltInType.Geography, BuiltInType.Geometry], Bit),
        ["IsNull"] = ([BuiltInType.Geography, BuiltInType.Geometry, BuiltInType.HierarchyId], Bit),
        ["Lat"] = ([BuiltInType.Geography], Float),
        ["Long"] = ([BuiltInType.Geography], Float),
        ["M"] = ([BuiltInType.Geography, BuiltInType.Geometry], Float),
        ["STSrid"] = ([BuiltInType.Geography, BuiltInType.Geometry], Int),
        ["STX"] = ([BuiltInType.Geometry], Float),
        ["STY"] = ([BuiltInType.Geometry], Float),
        ["Z"] = ([BuiltInType.Geography, BuiltInType.Geometry], Float),
    };

    /// <summary>What is called on <c>geography</c> and <c>geometry</c> themselves, <c>geography::Point(…)</c>, each of which gives a value of the type.</summary>
    private static readonly HashSet<(string Name, int Arguments)> OnSpatial =
    [
        ("CollectionAggregate", 1), ("ConvexHullAggregate", 1), ("EnvelopeAggregate", 1), ("UnionAggregate", 1), ("GeomFromGml", 2), ("Parse", 1), ("Point", 3), ("STGeomCollFromText", 2),
        ("STGeomFromText", 2), ("STGeomFromWKB", 2), ("STLineFromText", 2), ("STMLineFromText", 2), ("STMPointFromText", 2), ("STMPolyFromText", 2), ("STPointFromText", 2), ("STPointFromWKB", 2),
        ("STPolyFromText", 2),
    ];

    private static readonly HashSet<(string Name, int Arguments)> OnHierarchyId = [("GetRoot", 0), ("Parse", 1)];

    private static IEnumerable<KeyValuePair<(string Name, int Arguments), ScalarType?>> Giving(ScalarType? gives, params (string Name, int Arguments)[] methods) => methods.Select(m => KeyValuePair.Create(m, gives));

    /// <summary>The type of what a method of a system CLR type gives (observed: <c>ClrValueObservationTests</c>); null for one that isn't listed.</summary>
    /// <param name="on">The type of the value it is called on.</param>
    /// <param name="method">The name as written, which the server reads exactly.</param>
    /// <param name="arguments">How many arguments the call gives.</param>
    public static ScalarType? GivenBy(ScalarType on, string method, int arguments)
    {
        ArgumentNullException.ThrowIfNull(on);
        return on.Family == TypeFamily.Clr && OfClr.TryGetValue(on.Type.Name, out var methods) && methods.TryGetValue((method, arguments), out var gives) ? gives ?? ScalarType.Of(on.Type) : null;
    }

    /// <summary>The type of a property of a value of a system CLR type; null for one it hasn't.</summary>
    /// <param name="on">The type of the value.</param>
    /// <param name="property">The name as written.</param>
    public static ScalarType? GivenBy(ScalarType on, string property)
    {
        ArgumentNullException.ThrowIfNull(on);
        return OfProperties.TryGetValue(property, out var known) && known.Of.Contains(on.Type) ? known.Gives : null;
    }

    /// <summary>Whether a call on a system CLR type itself gives a value of that type, <c>geography::Parse(…)</c>.</summary>
    /// <param name="type">The type.</param>
    /// <param name="method">The name as written.</param>
    /// <param name="arguments">How many arguments the call gives.</param>
    public static bool IsStatic(BuiltInType type, string method, int arguments) => (type == BuiltInType.HierarchyId ? OnHierarchyId : OnSpatial).Contains((method, arguments));

    /// <summary>Whether a call on <c>geography</c> or <c>geometry</c> itself is an aggregate, <c>geography::UnionAggregate(…)</c>.</summary>
    /// <param name="method">The name as written.</param>
    public static bool IsAggregate(string method) => method is "CollectionAggregate" or "ConvexHullAggregate" or "EnvelopeAggregate" or "UnionAggregate";

    /// <summary>Whether both <c>geography</c> and <c>geometry</c> have this method, and it gives a value of the type it is called on.</summary>
    /// <param name="method">The name as written.</param>
    /// <param name="arguments">How many arguments the call gives.</param>
    public static bool GivesSpatial(string method, int arguments) => OfBothSpatial.Any(m => m.Key == (method, arguments) && m.Value is null);

    /// <summary>Each method listed of a system CLR type, with how many arguments it takes.</summary>
    public static IEnumerable<(string Type, string Method, int Arguments)> Listed => OfClr.SelectMany(t => t.Value.Keys.Select(m => (t.Key, m.Name, m.Arguments)));

    /// <summary>Whether a type of the system's has a method of this name and number of arguments, one that changes a column (<see cref="Changes"/>) among them. A CLR type of the project's may have one too.</summary>
    /// <param name="method">The name as written.</param>
    /// <param name="arguments">How many arguments the call gives.</param>
    public static bool IsSystems(string method, int arguments) =>
        XmlMethods.Named(method) is not null || (method == "modify" && arguments is 1 or 2) || (arguments == 3 && method.Equals("WRITE", StringComparison.OrdinalIgnoreCase))
        || OfClr.Values.Any(methods => methods.ContainsKey((method, arguments)));

    /// <summary>Whether a type of the system's has a property of this name. A CLR type of the project's may have one too.</summary>
    /// <param name="property">The name as written.</param>
    public static bool IsSystems(string property) => OfProperties.ContainsKey(property);

    /// <summary>The type whose methods are known that a column is of; null for one that has none, and for a CLR type of the project's, whose methods the source doesn't give.</summary>
    /// <param name="type">The type as declared; null where there is none.</param>
    public static string? Of(SqlType? type) => type switch
    {
        { Kind: SqlTypeKind.Xml } => Xml,
        { Kind: SqlTypeKind.Named, Name: var name } when OfClr.ContainsKey(name) => name,
        _ => null,
    };

    /// <summary>The system CLR type a name is of, with or without <c>sys</c> before it; null for any other. No project can have another of the name (219).</summary>
    /// <param name="name">The name of a type.</param>
    public static BuiltInType? Named(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return BuiltInType.Named(name.BaseIdentifier.Value) is { Family: TypeFamily.Clr } type ? type : null;
    }

    /// <summary>The type <c>geography</c> or <c>geometry</c>, in lower case, where a type's name is one of them; null for any other.</summary>
    /// <param name="type">The name, or null where there is none.</param>
    public static string? Spatial(string? type) => "geography".Equals(type, StringComparison.OrdinalIgnoreCase) ? "geography"
        : "geometry".Equals(type, StringComparison.OrdinalIgnoreCase) ? "geometry" : null;

    /// <summary>Whether a call of this name and number of arguments on a column of the type is surely a method's.</summary>
    /// <param name="type">What <see cref="Of"/> gives; null for a type whose methods aren't known.</param>
    /// <param name="method">The name as written.</param>
    /// <param name="arguments">How many arguments the call gives.</param>
    public static bool Has(string? type, string method, int arguments) =>
        type is not null && (type == Xml ? XmlMethods.Named(method) is XmlMethod.Value or XmlMethod.Query or XmlMethod.Exist : OfClr.TryGetValue(type, out var methods) && methods.ContainsKey((method, arguments)));
}

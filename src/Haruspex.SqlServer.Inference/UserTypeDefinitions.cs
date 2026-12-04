using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The definitions of the user types a parameter or a table type's columns are declared with that the IR carries (0.48): an
/// <c>xml</c> schema collection's, and a CLR type's with the assemblies it needs. A type gets one only where the source proves all
/// of it; otherwise it gets none, and a baseline can't say it is unchanged. Why:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
/// <param name="XmlSchemaCollections">The collections, by key (<c>schema.name</c>, as a typed <c>xml</c> spells it).</param>
/// <param name="ClrTypes">The CLR types, by key (<c>schema.name</c>).</param>
/// <param name="Assemblies">The assemblies the CLR types need, by name.</param>
internal sealed record UserTypeDefinitions(
    EquatableMap<string, IrXmlSchemaCollection> XmlSchemaCollections,
    EquatableMap<string, IrClrType> ClrTypes,
    EquatableMap<string, IrAssembly> Assemblies)
{
    /// <summary>None.</summary>
    public static UserTypeDefinitions None { get; } = new([], [], []);

    /// <summary>What this and <paramref name="other"/> hold; where both hold a key, this one's.</summary>
    public UserTypeDefinitions With(UserTypeDefinitions other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Union(XmlSchemaCollections, other.XmlSchemaCollections), Union(ClrTypes, other.ClrTypes), Union(Assemblies, other.Assemblies));

        static EquatableMap<string, T> Union<T>(EquatableMap<string, T> mine, EquatableMap<string, T> theirs) =>
            theirs.Where(t => !mine.ContainsKey(t.Key)).Aggregate(mine, (map, t) => map.SetItem(t.Key, t.Value));
    }

    /// <summary>
    /// The key of the collection a typed <c>xml</c> is validated by, and its definition; null for any other type, and for a collection
    /// whose schema documents aren't known.
    /// </summary>
    public static (string Key, UserTypeDefinitions Held)? XmlSchemaCollection(DatabaseModel model, SqlType? type)
    {
        if (SchemaRules.ResolveXmlCollection(model, type) is not { Documents: { } documents } collection)
            return null;
        var key = collection.Name.Schema + "." + collection.Name.Name;
        var definition = new IrXmlSchemaCollection(
            collection.Name.Schema,
            collection.Name.Name,
            [.. documents.Select(d => new IrXmlSchema(d.TargetNamespace, d.Sha256))],
            collection.Span.Start.ToString());
        return (key, None with { XmlSchemaCollections = None.XmlSchemaCollections.SetItem(key, definition) });
    }

    /// <summary>
    /// The key of the CLR type a type is, and its definition with its assemblies'; null for any other type, and for a CLR type whose
    /// assembly or class, or any assembly its assembly needs, the source doesn't define with its bytes.
    /// </summary>
    public static (string Key, UserTypeDefinitions Held)? ClrType(DatabaseModel model, SqlType? type)
    {
        if (SchemaRules.ResolveClrType(model, type) is not { Assembly: { } assemblyName, Class: { } className } clr
            || model.FindAssembly(assemblyName) is not { Definition: not null } assembly
            || Closure(model, assembly) is not { } closure)
        {
            return null;
        }

        var key = clr.Name.Schema + "." + clr.Name.Name;
        var definition = new IrClrType(clr.Name.Schema, clr.Name.Name, assembly.Name, className, clr.Span.Start.ToString());
        return (key, new([], None.ClrTypes.SetItem(key, definition), closure.ToEquatableMap(a => a.Name, a => a.Definition)));
    }

    /// <summary>
    /// The assembly and every one it needs, through its references, each by its name in the database; null when one it needs isn't
    /// an assembly the source defines with its bytes, since the server creates no assembly without the ones it needs.
    /// </summary>
    private static List<(string Name, IrAssembly Definition)>? Closure(DatabaseModel model, ClrAssembly start)
    {
        var found = new List<(string, IrAssembly)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start.Name };
        var queue = new Queue<ClrAssembly>([start]);
        while (queue.TryDequeue(out var assembly))
        {
            if (assembly.Definition is not { } definition)
                return null;
            var references = new List<string>();
            foreach (var reference in definition.References)
            {
                if (model.FindAssembly(reference) is not { Definition: not null } needed)
                    return null;
                references.Add(needed.Name);
                if (seen.Add(needed.Name))
                    queue.Enqueue(needed);
            }

            found.Add((assembly.Name, new IrAssembly(definition.Version, definition.Sha256, PermissionSet(definition.PermissionSet), [.. references.Order(StringComparer.Ordinal)], assembly.Span.Start.ToString())));
        }

        return found;
    }

    private static IrPermissionSet PermissionSet(ClrPermissionSet set) => set switch
    {
        ClrPermissionSet.Safe => IrPermissionSet.Safe,
        ClrPermissionSet.ExternalAccess => IrPermissionSet.ExternalAccess,
        _ => IrPermissionSet.Unsafe,
    };
}

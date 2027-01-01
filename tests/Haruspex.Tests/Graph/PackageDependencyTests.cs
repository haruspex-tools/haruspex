using System.IO.Compression;
using System.Xml.Linq;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Graph;

/// <summary>
/// A DACPAC records what each object depends on, as the build that made it found, and says neither how it is used nor whether that is sure. So over every DACPAC checked in, each
/// object recorded for another is an edge of the graph, and each edge of the package's own that isn't recorded has a reason from a closed list.
/// </summary>
/// <remarks>
/// A constraint's and an index's are its table's. What isn't compared is in a closed list too (<see cref="Apart"/> and <see cref="NoObjects"/>), so that a relationship this
/// hasn't met fails until someone says what it is.
/// </remarks>
public class PackageDependencyTests
{
    private static readonly XNamespace Xml = "http://schemas.microsoft.com/sqlserver/dac/Serialization/2012/02";

    /// <summary>The elements that are no object of the graph and depend on none that it has: a property or a permission says something of an object that needs neither.</summary>
    private static readonly HashSet<string> NoObjects = new(StringComparer.Ordinal)
    {
        "SqlExtendedProperty", "SqlPermissionStatement", "SqlUser", "SqlLogin", "SqlRole", "SqlRoleMembership", "SqlSchema", "SqlDatabaseOptions", "SqlFilegroup", "SqlPartitionFunction", "SqlPartitionScheme",
    };

    /// <summary>The relationships that name something other than an object that this one needs: its schema, where its rows are, or what a procedure bound it to.</summary>
    private static readonly HashSet<string> Apart = new(StringComparer.Ordinal) { "Schema", "PartitionScheme", "Filegroup", "BoundTargets" };

    /// <summary>The relationships that name the table that an element without a node of its own is part of.</summary>
    private static readonly HashSet<string> Owners = new(StringComparer.Ordinal) { "DefiningTable", "IndexedObject" };

    public static TheoryData<string> Packages { get; } = [.. GraphSources.Packages];

    [Theory]
    [MemberData(nameof(Packages))]
    public void Each_object_a_package_records_for_another_is_an_edge(string package)
    {
        var edges = GraphSources.Named(package).Graph.Edges.Select(e => (Folded(e.From), Folded(e.To))).ToHashSet();
        var missing = Recorded(package).Where(d => !d.To.Any(to => edges.Contains((d.From.ToUpperInvariant(), to.ToUpperInvariant())))).Select(d => $"{d.From} -> {d.To[0]}").ToList();
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Theory]
    [MemberData(nameof(Packages))]
    public void Each_edge_a_package_does_not_record_has_a_reason(string package)
    {
        var (_, graph) = GraphSources.Named(package);
        var recorded = Recorded(package).SelectMany(d => d.To.Select(to => (d.From.ToUpperInvariant(), to.ToUpperInvariant()))).ToHashSet();
        var own = ObjectsOf(package).Select(m => Joined(m.Name).ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        var nodes = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var without = graph.Edges.Where(e => !recorded.Contains((Folded(e.From), Folded(e.To))) && own.Contains(Folded(e.From)) && Reason(e, nodes) is null)
            .Select(e => $"{e.From} {e.Kind} ({string.Join(", ", e.Sites.SelectMany(s => s.Operations).Distinct())}) {e.To} at {e.Sites[0].At}").ToList();
        Assert.True(without.Count == 0, string.Join('\n', without));
    }

    [Fact]
    public void The_packages_record_objects_to_compare() => Assert.True(GraphSources.Packages.Sum(p => Recorded(p).Count) > 1000);

    /// <summary>The parts of a body that a build records nothing of, each with a module that has one.</summary>
    private static readonly Dictionary<(string From, GraphEdgeKind Kind), string> Unrecorded = new()
    {
        [("object:DataLoadSimulation.ReactivateTemporalTablesAfterDataLoad", GraphEdgeKind.References)] = "the history table that ALTER TABLE … SET names",
        [("object:pay.get_author", GraphEdgeKind.Reads)] = "a subquery inside a JSON constructor",
        [("object:flow.part_counts", GraphEdgeKind.Reads)] = "the query of CREATE TABLE … AS SELECT",
        [("object:cat.category_contents", GraphEdgeKind.Reads)] = "a subquery inside a JSON constructor",
        [("object:cat.category_contents", GraphEdgeKind.Executes)] = "a subquery inside a JSON constructor",
        [("object:Application.Configuration_ApplyFullTextIndexing", GraphEdgeKind.References)] = "the name in OBJECT_ID's argument",
        [("object:apiary.yard", GraphEdgeKind.References)] = "the default that sp_bindefault gives a column, which it records as what the default is bound to",
        [("type:apiary.weight", GraphEdgeKind.References)] = "the rule that sp_bindrule gives a type, which it records as what the rule is bound to",
    };

    /// <summary>Why a package records nothing for an edge; null where nothing says.</summary>
    private static string? Reason(GraphEdge edge, Dictionary<string, GraphNode> nodes)
    {
        var to = nodes[edge.To];
        return edge.From == edge.To ? "the module itself, which it leaves out"
            : to.Origin == "system" ? "the system's own"
            : to.Origin == "statement" ? "made by a body alone"
            : to.Definitions.Count > 0 && to.Definitions.All(d => d.File.EndsWith("/postdeploy.sql", StringComparison.Ordinal)) ? "made by the deployment script alone, which the package's model leaves out"
            : to.Database is not null ? "in another database, which it records by the package's name"
            : edge.Sites.All(s => s.In is not null) ? "shared by a temporary object or a cursor, or what a definition sets off"
            : edge.Sites.All(s => s.Through is not null) ? "reached through what the body names, which it records alone"
            : Unrecorded.GetValueOrDefault((edge.From, edge.Kind));
    }

    /// <summary>An id without its set, since a package gives none, and in one case, since a body may write a name in another than its definition does.</summary>
    private static string Folded(string id) => id[(id.IndexOf(':', StringComparison.Ordinal) + 1)..].ToUpperInvariant();

    /// <summary>
    /// What a package records for each object. A column's or a parameter's name begins with its object's, and one of another package may begin with its database's, so such a name
    /// is one of several. The system's views are recorded as <c>master</c>'s. A constraint is no object of the graph.
    /// </summary>
    private static List<(string From, List<string> To)> Recorded(string package)
    {
        var constraints = Elements(package).Where(e => ((string)e.Attribute("Type")!).EndsWith("Constraint", StringComparison.Ordinal)).Select(e => (string?)e.Attribute("Name")).ToHashSet();
        var found = new List<(string, List<string>)>();
        foreach (var (from, element) in ObjectsOf(package))
        {
            foreach (var reference in element.Descendants(Xml + "Relationship").Where(r => !Apart.Contains((string)r.Attribute("Name")!))
                .Elements(Xml + "Entry").Elements(Xml + "References").Where(r => (string?)r.Attribute("ExternalSource") != "BuiltIns" && !constraints.Contains((string?)r.Attribute("Name"))))
            {
                var parts = Parts((string)reference.Attribute("Name")!);
                if (parts.Take(from.Count).SequenceEqual(from))
                    continue;
                List<string> to = [Joined(parts.Take(2))];
                if (reference.Attribute("ExternalSource") is not null && parts.Count > 2)
                    to.Add(Joined(parts[..3]));
                if (parts is ["master", "sys", var view, ..])
                    to.Add(Joined(["sys", view]));
                found.Add((Joined(from), to));
            }
        }

        return found;
    }

    /// <summary>Each element that is an object, or part of one, with the object's name.</summary>
    private static IEnumerable<(List<string> Name, XElement Element)> ObjectsOf(string package) =>
        Elements(package).Where(e => !NoObjects.Contains((string)e.Attribute("Type")!)).Select(e => (Parts(Owner(e) ?? (string)e.Attribute("Name")!), e));

    private static string? Owner(XElement element) =>
        (string?)element.Elements(Xml + "Relationship").Where(r => Owners.Contains((string)r.Attribute("Name")!)).Elements(Xml + "Entry").Elements(Xml + "References").FirstOrDefault()?.Attribute("Name");

    private static List<XElement> Elements(string package)
    {
        using var zip = ZipFile.OpenRead(GraphSources.PathOf(package));
        using var stream = zip.GetEntry("model.xml")!.Open();
        return [.. XDocument.Load(stream).Root!.Element(Xml + "Model")!.Elements(Xml + "Element")];
    }

    private static string Joined(IEnumerable<string> parts) => parts.ToList() switch
    {
        [var only] => only,
        [var schema, var name] => new ObjectName(schema, name).ToString(),
        [var database, var schema, var name] => new ObjectName(schema, name, database).ToString(),
        var more => throw new InvalidDataException($"A name of {more.Count} parts."),
    };

    /// <summary>The parts of a name as a package writes it: <c>[apiary].[hive].[id]</c>, with <c>]]</c> for a bracket.</summary>
    private static List<string> Parts(string name)
    {
        List<string> parts = [];
        for (var at = 0; at < name.Length;)
        {
            var end = at + 1;
            while (name[end] != ']' || (end + 1 < name.Length && name[end + 1] == ']'))
                end += name[end] == ']' ? 2 : 1;
            parts.Add(name[(at + 1)..end].Replace("]]", "]", StringComparison.Ordinal));
            at = end + 2;
        }

        return parts;
    }
}

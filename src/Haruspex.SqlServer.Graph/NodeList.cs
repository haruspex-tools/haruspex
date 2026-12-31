using Haruspex.Diagnostics;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// The nodes of a graph. The project's own objects are added first, under the names their definitions give. Any other is spelt in more ways than one, so its id is the first of
/// them in ordinal order, whatever order the bodies are read in.
/// </summary>
internal sealed class NodeList
{
    private readonly Dictionary<string, GraphNode> own = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GraphNode> others = new(NameComparison.Folded);

    /// <summary>Every node.</summary>
    public IEnumerable<GraphNode> All => own.Values.Concat(others.Values);

    /// <summary>Adds an object that the project defines; one of a name that another has is a second definition of it.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="name">Its name.</param>
    /// <param name="kind">Its kind.</param>
    /// <param name="at">Where it is defined.</param>
    /// <param name="isReferred">Whether that is in another project or package of the same database.</param>
    /// <param name="isSchemaBound">Whether that definition is <c>WITH SCHEMABINDING</c>.</param>
    public void Define(string id, string name, string kind, SourceSpan at, bool isReferred, bool isSchemaBound = false)
    {
        var place = Place(at.Start);
        own[id] = own.TryGetValue(id, out var held)
            ? held with
            {
                Definitions = [.. held.Definitions.Append(place).Distinct()],
                Origin = isReferred ? held.Origin : "source",
                IsSchemaBound = held.IsSchemaBound || isSchemaBound,
            }
            : new GraphNode(id, name) { Kind = kind, Origin = isReferred ? "reference" : "source", Definitions = [place], IsSchemaBound = isSchemaBound };
    }

    /// <summary>Adds an object that the project doesn't define, or another spelling of one.</summary>
    /// <param name="node">The node.</param>
    public void Name(GraphNode node)
    {
        if (own.ContainsKey(node.Id))
            return;
        if (!others.TryGetValue(node.Id, out var held))
            others[node.Id] = node;
        else if (string.CompareOrdinal(node.Id, held.Id) < 0)
            others[node.Id] = node with { Kind = node.Kind ?? held.Kind };
        else if (held.Kind is null)
            others[node.Id] = held with { Kind = node.Kind };
    }

    /// <summary>The id that the node of a name has.</summary>
    /// <param name="id">The id as the name spells it.</param>
    public string Spelt(string id) => own.ContainsKey(id) ? id : others.TryGetValue(id, out var held) ? held.Id : id;

    /// <summary>A place, as the document has it.</summary>
    /// <param name="at">The place.</param>
    public static GraphPlace Place(SourceLocation at) => new(at.File, at.Line, at.Column);
}

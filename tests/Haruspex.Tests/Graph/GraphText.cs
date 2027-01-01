using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Graph;

/// <summary>
/// A graph on a line for each edge, each entry and each node, for a test to compare: <c>apiary.tidy writes (delete) apiary.hive</c>, with a <c>?</c> after what is only possible and a
/// <c>*</c> for the whole list of columns; <c>! apiary.tidy dynamic-sql any</c>. An id in the objects' set is written without the set.
/// </summary>
internal static class GraphText
{
    /// <summary>The graph of a script.</summary>
    /// <param name="sql">The script.</param>
    public static DependencyGraph Of(string sql) => ObjectGraph.Of(Model(sql));

    /// <summary>The model of a script.</summary>
    /// <param name="sql">The script.</param>
    public static DatabaseModel Model(string sql) => Model(("schema.sql", sql));

    /// <summary>The model of several scripts.</summary>
    /// <param name="files">Each script's path and text.</param>
    public static DatabaseModel Model(params (string Path, string Sql)[] files)
    {
        using var dir = new TempDirectory();
        foreach (var (path, sql) in files)
            dir.File(path, sql);
        return SqlScriptFolder.Read(dir.Path, statements: true).Model;
    }

    /// <summary>What one object does, and what can't be told of it.</summary>
    /// <param name="graph">The graph.</param>
    /// <param name="from">The object's id, without the objects' set.</param>
    public static IReadOnlyList<string> From(DependencyGraph graph, string from) =>
        [.. Lines(graph).Where(l => l.StartsWith(from + " ", StringComparison.Ordinal) || l.StartsWith($"! {from} ", StringComparison.Ordinal))];

    /// <summary>Every edge and entry.</summary>
    /// <param name="graph">The graph.</param>
    public static IReadOnlyList<string> Lines(DependencyGraph graph) =>
    [
        .. graph.Edges.SelectMany(e => e.Sites.Select(s => $"{Id(e.From)} {Word(e.Kind)}{Operations(s)} {Id(e.To)}{(s.IsSure ? "" : "?")}{(s.AllColumns ? " *" : "")}{Said(" in", s.In)}{Said(" through", s.Through is { } by ? Id(by) : null)}{Said(" on", s.On.Count == 0 ? null : string.Join(", ", s.On.Select(Word).Order(StringComparer.Ordinal)))}{(s.InsteadOf == true ? " instead" : "")}{(s.Fires ? "" : " firing nothing")}{Said(" by", s.How)}{(s.IsDynamic ? " dynamic" : "")}")).Order(StringComparer.Ordinal),
        .. graph.Unresolved.Select(u => $"! {Id(u.In)} {u.Reason} {Word(u.Scope)}{(u.Names.Count > 0 ? ": " + string.Join(", ", u.Names.Select(Name)) : "")}").Order(StringComparer.Ordinal),
    ];

    /// <summary>An id, without the objects' set.</summary>
    /// <param name="id">The id.</param>
    public static string Id(string id) => id.StartsWith("object:", StringComparison.Ordinal) ? id["object:".Length..] : id;

    private static string Name(GraphName name) => $"{(name.Set is null or "object" ? "" : name.Set + ":")}{name.Schema ?? "any"}.{name.Name ?? "any"}";

    private static string Operations(GraphSite site) => site.Operations.Count == 0 ? "" : $" ({string.Join(", ", site.Operations.Select(Word).Order(StringComparer.Ordinal))})";

    private static string Said(string before, string? what) => what is null ? "" : $"{before} {what}";

    private static string Word<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();
}

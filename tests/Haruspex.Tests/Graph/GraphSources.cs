using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;

namespace Haruspex.Tests.Graph;

/// <summary>The projects whose graphs the tests compare with something else: every fixture, and every DACPAC checked in, each read once.</summary>
internal static class GraphSources
{
    private static readonly Dictionary<string, Lazy<(DatabaseModel Model, DependencyGraph Graph)>> Read = new(StringComparer.Ordinal);

    static GraphSources()
    {
        foreach (var fixture in Fixture.All)
            Read[fixture.Name] = new(() => Of(SqlScriptFolder.Read(fixture.Database, statements: true).Model));
        foreach (var package in Packages)
            Read[package] = new(() => Of(DacpacReader.Read(PathOf(package), statements: true).Model));
    }

    /// <summary>The DACPACs, by their paths under <c>tests/dacpacs</c>.</summary>
    public static IReadOnlyList<string> Packages { get; } =
        [.. Directory.EnumerateFiles(Folder, "*.dacpac", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(Folder, p).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    /// <summary>Every project, by a fixture's name or a DACPAC's path.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Fixture.All.Select(f => f.Name), .. Packages];

    private static string Folder => Path.Combine(RepositoryPaths.Root, "tests", "dacpacs");

    /// <summary>Where a DACPAC is.</summary>
    /// <param name="package">Its path under the folder of them.</param>
    public static string PathOf(string package) => Path.Combine(Folder, package);

    /// <summary>A project's model and its graph.</summary>
    /// <param name="name">Its name.</param>
    public static (DatabaseModel Model, DependencyGraph Graph) Named(string name) => Read[name].Value;

    private static (DatabaseModel Model, DependencyGraph Graph) Of(DatabaseModel model) => (model, ObjectGraph.Of(model));
}

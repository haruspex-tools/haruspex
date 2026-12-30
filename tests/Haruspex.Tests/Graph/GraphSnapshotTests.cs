using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Sources;
using Haruspex.Tests.Snapshotting;

namespace Haruspex.Tests.Graph;

/// <summary>The graph of each fixture, kept in its <c>expected/</c> folder. It is a claim about what each body does, so a change to one is checked against the fixture's SQL.</summary>
public class GraphSnapshotTests
{
    /// <summary>The name of the snapshot in each fixture's folder.</summary>
    public const string File = "graph.verified.json";

    public static TheoryData<string> FixtureNames { get; } = [.. Fixture.All.Select(f => f.Name)];

    [Theory]
    [MemberData(nameof(FixtureNames))]
    public void Each_fixture_has_the_reviewed_graph(string fixture)
    {
        var read = Fixture.Named(fixture);
        var collation = read.Config is { } config ? ConfigReader.Read(config).Expected().Collation : null;
        Snapshot.Match(GraphJsonWriter.Write(ObjectGraph.Of(SqlScriptFolder.Read(read.Database, collation: collation, statements: true).Model.WithDeclaredCollation(collation))), read.Expected, "graph", "json");
    }
}

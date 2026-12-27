using System.Text.RegularExpressions;

namespace Haruspex.Tests.Architecture;

/// <summary>
/// The differential tests' fixture gives no connection string away, but a test could still build one; this keeps every connection
/// to the test databases inside the fixture and the sessions, which keep reads and writes apart
/// (<c>tests/Haruspex.DifferentialTests/README.md</c>, "Runs that write"). It reads their source alone, so it needs no server.
/// </summary>
/// <remarks>
/// It looks for the types' names, not for one way of constructing them, so <c>new(…)</c>, a fully qualified name and a provider factory
/// are all caught. It catches a mistake; it cannot stop someone set on going around it. A connection string builder is allowed: it opens nothing.
/// </remarks>
public partial class DifferentialConnectionTests
{
    private static readonly string Project = Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests");

    private static readonly string[] Allowed =
    [
        Path.Combine("Server", "SqlServerFixture.cs"),
        Path.Combine("Server", "Deployer.cs"),
        Path.Combine("Server", "DatabaseSession.cs"),
        Path.Combine("Server", "ReadSession.cs"),
        Path.Combine("Server", "WriteSession.cs"),

        // A database of one test's own, never the shared one, for observations that need two sessions' commits.
        Path.Combine("Server", "ScratchDatabase.cs"),
        Path.Combine("Server", "ScratchSession.cs"),

        // A server of its own, with full-text search, on which each test has a database of its own.
        Path.Combine("Server", "FullTextServer.cs"),

        // A server of its own, which may call a REST endpoint; its tests create nothing there.
        Path.Combine("Server", "RestServer.cs"),

        // A server of one test's own, which the test restarts.
        Path.Combine("Server", "RestartedServer.cs"),

        // The query maker's (spike QM1): a database of each batch's own, on the server HARUSPEX_TEST_SQLSERVER names, used only
        // by an explicit test, which CI and the gates never run.
        Path.Combine("Server", "QueryMakerServer.cs"),
    ];

    [Fact]
    public void No_test_opens_a_connection_of_its_own()
    {
        var offenders = Directory.EnumerateFiles(Project, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Project, f))
            .Where(f => !f.StartsWith("bin", StringComparison.Ordinal) && !f.StartsWith("obj", StringComparison.Ordinal))
            .Where(f => !Allowed.Contains(f, StringComparer.Ordinal))
            .Where(f => ConnectionType().IsMatch(File.ReadAllText(Path.Combine(Project, f))))
            .ToList();

        Assert.True(offenders.Count == 0, "These name a connection type, so may open a connection of their own around the sessions. Use SqlServerFixture.ReadAsync or WriteAsync:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Each_allowed_file_names_a_connection_type() =>
        Assert.All(Allowed, f => Assert.Matches(ConnectionType(), File.ReadAllText(Path.Combine(Project, f))));

    [Theory]
    [InlineData("await using var own = new SqlConnection(text);", true)]
    [InlineData("SqlConnection own = new(text);", true)]
    [InlineData("var own = new Microsoft.Data.SqlClient.SqlConnection(text);", true)]
    [InlineData("var own = SqlClientFactory.Instance.CreateConnection();", true)]
    [InlineData("var own = DbProviderFactories.GetFactory(name).CreateConnection();", true)]
    [InlineData("var text = new SqlConnectionStringBuilder { DataSource = name }.ToString();", false)]
    [InlineData("await using var session = await server.ReadAsync(token);", false)]
    public void A_connection_type_is_found_however_it_is_named(string line, bool found) => Assert.Equal(found, ConnectionType().IsMatch(line));

    [GeneratedRegex(@"\b(?:SqlConnection|SqlClientFactory|DbProviderFactories)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionType();
}

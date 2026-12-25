using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The one way a type haruspex claims may differ from the type SQL Server describes. A folder of scripts doesn't record its
/// database's collation, so a string cut by characters is claimed as long as any collation's characters could make it
/// (<see href="../../docs/decisions/0243-a-string-cut-by-characters-is-as-long-as-its-collation-allows.md">decision 0243</see>),
/// and the server describes it by the collation it has. Such a claim is right only where the same claim with that collation
/// declared is the server's type exactly. A type that is only longer is a fault like any other.
/// </summary>
internal static class UndeclaredWidths
{
    /// <summary>
    /// Whether <paramref name="undeclared"/>, claimed with no collation declared, is <paramref name="server"/> but longer, and
    /// <paramref name="declared"/>, the same claim with the server's collation declared, is <paramref name="server"/> exactly.
    /// </summary>
    public static bool Explain(string? undeclared, string? declared, string server) =>
        ScalarType.Parse(server) is { IsString: true } described
        && ScalarType.Parse(declared) == described
        && ScalarType.Parse(undeclared) is { } claimed
        && claimed.Type == described.Type
        && !described.IsMax
        && (claimed.IsMax || claimed.Length > described.Length);

    /// <summary>The collation of the database <paramref name="session"/> reads, which a test declares to haruspex.</summary>
    public static async Task<string> CollationAsync(DatabaseSession session, CancellationToken cancel)
    {
        await using var command = session.Command("SELECT CONVERT(nvarchar(128), DATABASEPROPERTYEX(DB_NAME(), 'Collation'));");
        return Assert.IsType<string>(await command.ExecuteScalarAsync(cancel));
    }
}

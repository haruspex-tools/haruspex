using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The server the query maker's batches run on (spike QM1, <c>QueryMaker/README.md</c>): the one <c>HARUSPEX_TEST_SQLSERVER</c>
/// names, never a container, since a batch is run by hand, on purpose, and only by an explicit test. Each batch has a database of
/// its own, named <c>hxqm1_</c> with its seed, which it creates and drops; it never touches the shared test database.
/// </summary>
internal static class QueryMakerServer
{
    /// <summary>The prefix of every database a batch creates, so a leftover one is recognisable.</summary>
    public const string DatabasePrefix = "hxqm1_";

    /// <summary>Names another prefix, so a reviewer's databases are told from the implementer's: <c>hx</c>, then letters, digits or underscores.</summary>
    public const string PrefixVariable = "HARUSPEX_QM_PREFIX";

    /// <summary>The prefix this run uses: <see cref="PrefixVariable"/>'s, or <see cref="DatabasePrefix"/>.</summary>
    public static string Prefix =>
        Environment.GetEnvironmentVariable(PrefixVariable) is { Length: > 0 } prefix
            ? Regex.IsMatch(prefix, "^hx[a-z0-9_]{1,10}$")
                ? prefix
                : throw new InvalidOperationException($"{PrefixVariable} is '{prefix}': it must be hx and then one to ten lowercase letters, digits or underscores.")
            : DatabasePrefix;

    /// <summary>How long one call may run: a generated query with four sources over thirty rows each takes well under a second.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    public static string? Server =>
        Environment.GetEnvironmentVariable(SqlServerFixture.ServerVariable) is { Length: > 0 } server ? server : null;

    /// <summary>A database of the batch's own, dropped when it is disposed.</summary>
    public static async Task<ScratchDatabase> CreateAsync(int seed)
    {
        var server = Server ?? throw new InvalidOperationException($"{SqlServerFixture.ServerVariable} is not set: the query maker needs a server of its own to run on.");
        var name = $"{Prefix}{seed.ToString(CultureInfo.InvariantCulture).Replace('-', 'm')}_{Guid.NewGuid():N}"[..40];
        await ExecuteOnMasterAsync(server, $"CREATE DATABASE [{name}];").ConfigureAwait(false);
        var connection = new SqlConnectionStringBuilder(server)
        {
            InitialCatalog = name,
            Pooling = false,
            ApplicationName = "haruspex-query-maker",
            CommandTimeout = (int)CallTimeout.TotalSeconds,
        };
        return new ScratchDatabase(connection.ConnectionString, () => DropAsync(server, name));
    }

    private static Task DropAsync(string server, string name) =>
        ExecuteOnMasterAsync(server, $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END;");

    private static async Task ExecuteOnMasterAsync(string server, string sql)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
#pragma warning disable CA2100 // A database name this class made, from the seed and a GUID.
        await using var command = new SqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}

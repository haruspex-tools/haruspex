using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.QueryMaker;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The server the query maker's batches run on (spike QM1, <c>QueryMaker/README.md</c>): the one <c>HARUSPEX_TEST_SQLSERVER</c>
/// names, or a container of the run's own where it names none (<see cref="StartAsync"/>). Each batch has a database of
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

    /// <summary>The server named, or the one <see cref="StartAsync"/> started.</summary>
    private static string? Server
    {
        get => Environment.GetEnvironmentVariable(SqlServerFixture.ServerVariable) is { Length: > 0 } server ? server : field;
        set;
    }

    /// <summary>
    /// Starts a container of the pinned image when no server is named, as <see cref="RestartedServer"/> does, and removes it when
    /// what this returns is disposed. Its password is made for the run and never printed.
    /// </summary>
    public static async Task<IAsyncDisposable?> StartAsync(Action<string> report)
    {
        if (Server is not null)
            return null;
        ContainerStart.RequireDocker($"the query maker, which {SqlServerFixture.ServerVariable} gives no server, can't run");
        var password = $"Hx!{Guid.NewGuid():N}aA1";
        var container = await ContainerStart.StartAsync(_ => new MsSqlBuilder(SqlServerFixture.Image).WithPassword(password).Build(), ContainerStart.Patience, report).ConfigureAwait(false);
        Server = container.GetConnectionString();
        return container;
    }

    /// <summary>A database of the batch's own, dropped when it is disposed.</summary>
    public static async Task<ScratchDatabase> CreateAsync(int seed)
    {
        var server = Server ?? throw new InvalidOperationException($"{SqlServerFixture.ServerVariable} is not set: the query maker needs a server of its own to run on.");
        var name = $"{Prefix}{seed.ToString(CultureInfo.InvariantCulture).Replace('-', 'm')}_{Guid.NewGuid():N}"[..40];
        var databases = Databases(server);
        await databases.CreateAsync(name).ConfigureAwait(false);
        var connection = new SqlConnectionStringBuilder(server)
        {
            InitialCatalog = name,
            Pooling = false,
            ApplicationName = "haruspex-query-maker",
            CommandTimeout = (int)CallTimeout.TotalSeconds,
        };
        return new ScratchDatabase(connection.ConnectionString, () => databases.DropAsync(name));
    }

    private static readonly Lock Starting = new();
    private static RunDatabases? running;

    /// <summary>
    /// The run's databases. SIGTERM (<c>timeout</c>, <c>docker stop</c>, a cancelled job) and process exit drop them, as
    /// <see cref="SqlServerFixture"/> does its own and for its reasons: a batch's own drop isn't always reached then.
    /// </summary>
    private static RunDatabases Databases(string server)
    {
        lock (Starting)
        {
            if (running is null)
            {
                running = new RunDatabases(name => ExecuteOnMasterAsync(server, $"CREATE DATABASE [{name}] COLLATE {Inference.Collation};"), name => DropAsync(server, name));
#pragma warning disable CA2000 // Disposed at process exit, below: a registration that is collected ends its own.
                var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => running.StopOnExit());
#pragma warning restore CA2000
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                {
                    running.StopOnExit();
                    terminate.Dispose();
                };
            }

            return running;
        }
    }

    private static async Task DropAsync(string server, string name)
    {
        // A call still running when SIGTERM starts the drop can take the single user's place between the ALTER and the DROP.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ExecuteOnMasterAsync(server, $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END;").ConfigureAwait(false);
                return;
            }
            catch (SqlException) when (attempt < 5)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt)).ConfigureAwait(false);
            }
        }
    }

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

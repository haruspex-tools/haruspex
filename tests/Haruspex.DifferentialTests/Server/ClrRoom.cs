using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A database in which a CLR assembly of its own is created (<see cref="ClrAssembly"/>) and trusted by its hash, for one test at a
/// time (<see cref="ClrRooms"/>). The trust is described by the database's name and withdrawn as the database is dropped
/// (<see cref="SqlServerFixture"/>), so no test can withdraw another's. <c>clr strict security</c> stays on, so nothing else is
/// trusted.
/// </summary>
internal sealed class ClrRoom : IAsyncDisposable
{
    /// <summary>
    /// How long making a room may take a statement. <c>CREATE ASSEMBLY</c> takes 0.7 seconds on a quiet server, and the server runs
    /// one at a time: with 16 sessions making them beside 60 busy ones, each of 433 ended, half within 7 seconds and the slowest
    /// after 42 (12 Dec 2026).
    /// </summary>
    private const int Seconds = 120;

    /// <summary>
    /// Drops what a test made that lives in a schema. What another thing uses can't be dropped yet, so it goes round until nothing is
    /// left or a round drops nothing; then <see cref="AsMade"/> says what is left.
    /// </summary>
    private const string Empty = """
        SET NOCOUNT ON;
        DECLARE @things TABLE (batch nvarchar(max) NOT NULL);
        DECLARE @batch nvarchar(max), @before int = -1, @left int;
        WHILE 1 = 1
        BEGIN
            DELETE @things;
            INSERT @things
                SELECT CONCAT(N'DROP ', CASE o.type WHEN 'U' THEN N'TABLE' WHEN 'V' THEN N'VIEW' WHEN 'P' THEN N'PROCEDURE' WHEN 'PC' THEN N'PROCEDURE' WHEN 'SN' THEN N'SYNONYM' WHEN 'SO' THEN N'SEQUENCE' ELSE N'FUNCTION' END,
                    N' ', QUOTENAME(SCHEMA_NAME(o.schema_id)), N'.', QUOTENAME(o.name))
                FROM sys.objects AS o WHERE o.parent_object_id = 0 AND o.is_ms_shipped = 0
                UNION ALL SELECT CONCAT(N'DROP TYPE ', QUOTENAME(SCHEMA_NAME(t.schema_id)), N'.', QUOTENAME(t.name)) FROM sys.types AS t WHERE t.is_user_defined = 1
                UNION ALL SELECT CONCAT(N'DROP XML SCHEMA COLLECTION ', QUOTENAME(SCHEMA_NAME(x.schema_id)), N'.', QUOTENAME(x.name)) FROM sys.xml_schema_collections AS x WHERE x.schema_id <> SCHEMA_ID(N'sys');
            SET @left = (SELECT COUNT(*) FROM @things);
            IF @left IN (0, @before) BREAK;
            SET @before = @left;
            DECLARE thing CURSOR LOCAL FAST_FORWARD FOR SELECT batch FROM @things;
            OPEN thing;
            FETCH NEXT FROM thing INTO @batch;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                BEGIN TRY EXEC (@batch); END TRY BEGIN CATCH END CATCH;
                FETCH NEXT FROM thing INTO @batch;
            END;
            CLOSE thing;
            DEALLOCATE thing;
        END;
        """;

    /// <summary>
    /// The catalogue of what a test could leave in a database: every view here is read whole, with the ids and dates it gives, so
    /// anything added, dropped or altered shows, whether or not <see cref="Empty"/> knows of it.
    /// </summary>
    private static readonly string[] Catalogue =
    [
        "sys.database_scoped_configurations", "sys.objects WHERE is_ms_shipped = 0", "sys.types WHERE is_user_defined = 1", "sys.xml_schema_collections", "sys.schemas",
        "sys.assemblies", "sys.assembly_references", "sys.database_principals", "sys.database_role_members", "sys.database_permissions", "sys.certificates",
        "sys.asymmetric_keys", "sys.symmetric_keys", "sys.key_encryptions", "sys.database_scoped_credentials", "sys.column_master_keys", "sys.column_encryption_keys",
        "sys.triggers WHERE parent_class = 0", "sys.event_notifications", "sys.partition_functions", "sys.partition_schemes", "sys.filegroups", "sys.plan_guides",
        "sys.fulltext_catalogs", "sys.fulltext_stoplists", "sys.registered_search_property_lists", "sys.services", "sys.service_contracts", "sys.service_message_types",
        "sys.routes", "sys.remote_service_bindings", "sys.external_data_sources", "sys.external_file_formats", "sys.external_libraries", "sys.external_models",
        "sys.database_audit_specifications",
    ];

    /// <summary>The database's options and its catalogue, one line to a view.</summary>
    private static string AsMade(SqlServerFixture server) => string.Join(
        "\nUNION ALL ",
        [
            // Why its log can't be cut short yet is no option, and changes by itself.
            "SELECT CONCAT('sys.databases: ', JSON_MODIFY(JSON_MODIFY((SELECT * FROM sys.databases WHERE database_id = DB_ID() FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), '$.log_reuse_wait', NULL), '$.log_reuse_wait_desc', NULL)) AS c",
            "SELECT CONCAT('sys.extended_properties: ', (SELECT class, major_id, minor_id, name, CAST(value AS nvarchar(4000)) AS value FROM sys.extended_properties ORDER BY class, major_id, minor_id, name FOR JSON PATH))",
            .. Catalogue.Where(view => view != "sys.external_models" || server.Has(ServerFeature.ExternalModels)).Select(view => $"SELECT CONCAT('{view.Split(' ')[0]}: ', (SELECT * FROM {view} FOR JSON PATH))"),
        ]) + ";";

    private readonly ScratchDatabase database;
    private readonly string asMade;
    private string? made;

    private ClrRoom(ScratchDatabase database, ClrAssembly assembly, string asMade)
    {
        this.asMade = asMade;
        this.database = database;
        Assembly = assembly;
    }

    /// <summary>The database's name.</summary>
    public string Name => database.Name;

    /// <summary>The assembly created in it, as <c>Shelf</c>.</summary>
    public ClrAssembly Assembly { get; }

    /// <summary>A new room: a database, its assembly trusted and then created.</summary>
    /// <param name="server">The server. Where <c>clr enabled</c> is off on one the developer gave, the test is skipped saying so, as a setting of their server is theirs to change; one started for the run has it turned on.</param>
    /// <param name="collation">The database's collation; null for the server's.</param>
    public static async Task<ClrRoom> MakeAsync(SqlServerFixture server, string? collation)
    {
        var assembly = ClrAssembly.Compile();
#pragma warning disable CA2000 // The database is the returned room's, or disposed below.
        var database = await server.ScratchAsync(collation);
        try
        {
            var room = new ClrRoom(database, assembly, AsMade(server));
#pragma warning restore CA2000
            await using var session = await database.SessionAsync(CancellationToken.None);
            await EnableAsync(session, ownServer: server.Given is null);
            await ExecuteAsync(session, $"EXEC sys.sp_add_trusted_assembly {assembly.Hash}, N'{database.Name}';");
            await ExecuteAsync(session, $"CREATE ASSEMBLY Shelf FROM {assembly.Literal} WITH PERMISSION_SET = SAFE;");
            room.made = await ReadAsync(session, room.asMade);
            return room;
        }
        catch
        {
            // With the trust, if it was given before the failure.
            await database.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// A statement that withdraws the trust of the hash <paramref name="hash"/> names, and does nothing when it is no longer trusted
    /// (error 10346).
    /// </summary>
    internal static string Withdraw(string hash) =>
        $"BEGIN TRY EXEC sys.sp_drop_trusted_assembly {hash}; END TRY BEGIN CATCH IF ERROR_NUMBER() <> 10346 THROW; END CATCH;";

    /// <summary>A new session in the room.</summary>
    public Task<ScratchSession> SessionAsync(CancellationToken token) => database.SessionAsync(token);

    /// <summary>
    /// Drops what a test made, and says what still differs from the room as it was made: null when nothing does, and the room may
    /// be used again. In a session of its own, since the test's may have been left in any state.
    /// </summary>
    public async Task<string?> EmptyAsync()
    {
        try
        {
            await using var session = await database.SessionAsync(CancellationToken.None);
            await ExecuteAsync(session, Empty);
            var now = await ReadAsync(session, asMade);
            return now == made ? null : string.Join("\n", now.Split('\n').Except(made!.Split('\n'), StringComparer.Ordinal));
        }
        catch (SqlException e)
        {
            return $"error {e.Number.ToString(CultureInfo.InvariantCulture)}: {e.Message}";
        }
    }

    /// <summary>Drops the database, and so withdraws the trust.</summary>
    public ValueTask DisposeAsync() => database.DisposeAsync();

    private static async Task EnableAsync(ScratchSession session, bool ownServer)
    {
        if (await ReadAsync(session, "SELECT CAST(value_in_use AS varchar(10)) FROM sys.configurations WHERE name = N'clr enabled';") == "1")
            return;
        if (!ownServer)
            Assert.Skip($"CLR is off on the server {SqlServerFixture.ServerVariable} names, so these observations did not run. Run EXEC sp_configure 'clr enabled', 1; RECONFIGURE; on it.");
        await ExecuteAsync(session, "EXEC sp_configure 'clr enabled', 1; RECONFIGURE;");
    }

    private static async Task ExecuteAsync(ScratchSession session, string batch)
    {
        await using var command = session.Command(batch);
        command.CommandTimeout = Seconds;
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>The rows of a query of one text column, a line each.</summary>
    private static async Task<string> ReadAsync(ScratchSession session, string query)
    {
        await using var command = session.Command(query);
        command.CommandTimeout = Seconds;
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
        var rows = new List<string>();
        while (await reader.ReadAsync(CancellationToken.None))
            rows.Add(reader.GetString(0));
        return string.Join("\n", rows);
    }
}

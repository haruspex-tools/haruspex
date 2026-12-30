using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Model;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which names mean SQL Server's own object though the database defines one of the name, by how each is written and by the database's collation: what
/// <see cref="ServerNames"/> rests on (docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md). A statement that
/// is refused doesn't reach the database's object, so it counts as the server's.
/// </summary>
/// <remarks>
/// Observed on SQL Server 2025. A CLR procedure or function of such a name isn't observed, and neither is Azure SQL.
/// </remarks>
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every statement is built from names this class or ServerNames writes.")]
public class ServerNameObservationTests(SqlServerFixture server)
{
    private const string Target = "CREATE TABLE dbo.target (mine int NOT NULL);";

    /// <summary>
    /// A few names of each kind that aren't views, whose procedures only read, and none of them from every database: SQL Server ends a
    /// session that is in a database another test drops.
    /// </summary>
    private static readonly string[] Others = ["sp_who", "sp_datatype_info", "xp_msver", "fn_helpcollations", "fn_varbintohexstr", "objects", "dm_exec_sessions"];

    private static readonly string[] Views = [.. ServerNames.All.Where(n => n.StartsWith("sys", StringComparison.Ordinal))];

    public static TheoryData<string> Collations => ["SQL_Latin1_General_CP1_CI_AS", "Latin1_General_100_CS_AS", "Latin1_General_100_CI_AI", "Turkish_100_CI_AS", "Latin1_General_100_BIN2"];

    private static string Quoted(string name) => $"[{name}]";

    /// <summary>The ways a name is spelled: as the server spells it, in another case, with a full-width letter, with an accent and with a trailing blank.</summary>
    private static IEnumerable<string> Spellings(string name) =>
        [name, name.ToUpperInvariant(), (char)(name[0] - '!' + '\uFF01') + name[1..], name.Replace('e', 'é').Replace('o', 'ó'), name + ' '];

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Whether a statement returns the column <c>mine</c>, which only the database's objects have. One that timed out (-2) or lost its
    /// connection wasn't refused, so it says nothing of the name and fails the test.
    /// </summary>
    private static async Task<bool> IsProjectsAsync(DbConnection connection, string sql)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            return reader.FieldCount == 1 && reader.GetName(0) == "mine";
        }
        catch (SqlException e) when (connection.State == ConnectionState.Open && e.Number != -2)
        {
            return false;
        }
        catch (SqlException e)
        {
            throw new InvalidOperationException($"{sql} gave no answer: {e.Number}, class {e.Class}: {e.Message}", e);
        }
    }

    private static readonly (string Kind, Func<string, string> Create, string Drop, Func<string, string> Use)[] Kinds =
    [
        ("table", n => $"CREATE TABLE {n} (mine int NOT NULL);", "TABLE", n => $"SELECT mine FROM {n};"),
        ("synonym", n => $"CREATE SYNONYM {n} FOR dbo.target;", "SYNONYM", n => $"SELECT mine FROM {n};"),
        ("function in FROM", n => $"CREATE FUNCTION {n}() RETURNS TABLE AS RETURN SELECT 1 AS mine;", "FUNCTION", n => $"SELECT * FROM {n}();"),
        ("procedure", n => $"CREATE PROCEDURE {n} AS SELECT 1 AS mine;", "PROCEDURE", n => $"EXEC {n};"),
    ];

    [Theory]
    [MemberData(nameof(Collations))]
    public async Task A_name_the_server_keeps_never_means_the_databases_object(string collation)
    {
        await using var scratch = await server.ScratchAsync(collation);
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);
        await ExecuteAsync(connection, "CREATE SCHEMA shop;");
        await ExecuteAsync(connection, Target);
        var rule = new ServerNames(NameComparison.Of(collation, CatalogCollations.DatabaseDefault));
        var wrong = new List<string>();
        foreach (var (kind, create, drop, use) in Kinds)
        {
            // Every view is asked of as a table, and a few as the rest.
            foreach (var name in (kind == "table" ? Views : Views.Take(3)).Concat(Others).SelectMany(Spellings).Distinct(StringComparer.Ordinal))
            {
                foreach (var schema in new[] { "dbo", "shop" })
                {
                    var full = $"{schema}.{Quoted(name)}";
                    await ExecuteAsync(connection, create(full));
                    await AskAsync(schema, full);
                    if (schema == "dbo")
                        await AskAsync(null, Quoted(name));
                    await ExecuteAsync(connection, $"DROP {drop} {full};");

                    async Task AskAsync(string? written, string text)
                    {
                        var isProjects = await IsProjectsAsync(connection, use(text));
                        if (rule.Taking(written, name) switch { null => !isProjects, { IsSure: true } => isProjects, _ => false })
                            wrong.Add($"{kind}: {use(text)} is {(isProjects ? "the database's" : "the server's")}");
                    }
                }
            }
        }

        Assert.Empty(wrong);
    }

    [Theory]
    // Written with the database's name, a name follows the same rule, and so does a synonym's target.
    [InlineData("SELECT mine FROM {db}.dbo.sysfiles;", false)]
    [InlineData("SELECT mine FROM {db}..sysfiles;", false)]
    [InlineData("SELECT mine FROM {db}.shop.sysfiles;", true)]
    [InlineData("SELECT mine FROM dbo.to_dbo;", false)]
    [InlineData("SELECT mine FROM dbo.to_shop;", true)]
    [InlineData("EXEC dbo.to_who;", false)]
    [InlineData("EXEC {db}.dbo.sp_who;", false)]
    [InlineData("EXEC {db}.shop.sp_who;", true)]
    [InlineData("EXEC shop.sp_releaseapplock;", true)]
    [InlineData("EXEC shop.sp_executesql;", true)]
    [InlineData("EXEC sp_executesql N'SELECT 1 AS other;';", false)]
    // A CTE hides the view, and a statement that changes an object means the database's.
    [InlineData("WITH sysfiles AS (SELECT 1 AS mine) SELECT mine FROM sysfiles;", true)]
    [InlineData("TRUNCATE TABLE dbo.sysfiles; SELECT 1 AS mine;", true)]
    [InlineData("ALTER TABLE dbo.sysfiles ADD more int NULL; SELECT 1 AS mine;", true)]
    [InlineData("INSERT dbo.sysfiles (mine) OUTPUT inserted.mine VALUES (1);", false)]
    [InlineData("INSERT shop.sysfiles (mine) OUTPUT inserted.mine VALUES (1);", true)]
    public async Task A_database_a_synonym_a_write_and_a_definition_name_an_object_by_the_same_rule(string sql, bool isProjects)
    {
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);
        string[] setup =
        [
            "CREATE SCHEMA shop;",
            "CREATE TABLE dbo.sysfiles (mine int NOT NULL);",
            "CREATE TABLE shop.sysfiles (mine int NOT NULL);",
            "CREATE SYNONYM dbo.to_dbo FOR dbo.sysfiles;",
            "CREATE SYNONYM dbo.to_shop FOR shop.sysfiles;",
            "CREATE SYNONYM dbo.to_who FOR dbo.sp_who;",
            "CREATE PROCEDURE dbo.sp_who AS SELECT 1 AS mine;",
            "CREATE PROCEDURE shop.sp_who AS SELECT 1 AS mine;",
            "CREATE PROCEDURE shop.sp_releaseapplock AS SELECT 1 AS mine;",
            "CREATE PROCEDURE shop.sp_executesql AS SELECT 1 AS mine;",
        ];
        foreach (var batch in setup)
            await ExecuteAsync(connection, batch);

        Assert.Equal(isProjects, await IsProjectsAsync(connection, sql.Replace("{db}", Quoted(connection.Database), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_list_has_every_procedure_and_function_of_this_server()
    {
        // Another version or build may have more, so this says nothing of those.
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);
        var listed = ServerNames.All.ToHashSet(StringComparer.Ordinal);
        var lacking = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT o.name FROM sys.all_objects AS o
            WHERE o.is_ms_shipped = 1 AND o.schema_id = SCHEMA_ID(N'sys')
              AND (o.type IN ('P', 'X', 'PC', 'RF') OR (o.type IN ('FN', 'FS', 'IF', 'TF', 'FT') AND o.name LIKE N'fn[_]%'))
            ORDER BY o.name;
            """;
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            if (!listed.Contains(reader.GetString(0)))
                lacking.Add(reader.GetString(0));
        }

        Assert.Empty(lacking);
    }
}

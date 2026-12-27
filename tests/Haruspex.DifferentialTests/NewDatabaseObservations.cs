using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What several classes of observation tests share: running a query in a new database of a collation, and creating a body as each kind
/// of module at a compatibility level. They are several classes since xunit runs the tests of one class one after another.
/// </summary>
public abstract class NewDatabaseObservations(SqlServerFixture server)
{
    protected SqlServerFixture Server { get; } = server;

    /// <summary>Each kind of module a query is put in, and how it is run once created; the batch is run as it is.</summary>
    public static TheoryData<string> Kinds { get; } = ["view", "inline", "multi", "scalar", "procedure", "trigger", "batch"];

    protected static readonly int[] LowAndHighLevels = [100, 160, 170];

    /// <summary>Every level SQL Server 2025 has, for a few forms of each error.</summary>
    protected static readonly int[] EveryLevel = [100, 110, 120, 130, 140, 150, 160, 170];

    protected static string AtLevel(int level) => $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};";

    /// <summary>
    /// What <paramref name="query"/> gives after <paramref name="setup"/>'s batches, in a new database of <paramref name="collation"/>:
    /// the rows of each result set, comma-separated and joined by <c>;</c>, or <c>! n</c> for the error it raises.
    /// </summary>
    protected async Task<string> OnCollation(string collation, string query, params string[] setup)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync(collation);
        foreach (var batch in setup)
            await scratch.ExecuteAsync(batch, token);
        await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = new SqlCommand(query, connection);
#pragma warning restore CA2100
        var rows = new List<string>();
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            do
            {
                while (await reader.ReadAsync(token))
                    rows.Add(string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
            }
            while (await reader.NextResultAsync(token));
        }
        catch (SqlException error)
        {
            return $"! {error.Number}";
        }

        return string.Join(";", rows);
    }

    /// <summary>
    /// What creating each of <paramref name="forms"/> as a <paramref name="kind"/> gives, in one database at
    /// <paramref name="level"/>: <c>! n</c> when refused, <c>run ! n</c> when created and run with an error, nothing when created and run.
    /// </summary>
    protected async Task<List<string>> EachCreated(int level, string kind, IEnumerable<(string With, string Query)> forms)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, label nvarchar(10) NULL, qty int NOT NULL); INSERT INTO dbo.item VALUES (7, N'seven', 9); CREATE TABLE dbo.audit (id int NOT NULL); CREATE TABLE dbo.person (id int NOT NULL) AS NODE;", token);
        await using var session = await scratch.SessionAsync(token);
        var outcomes = new List<string>();
        var i = 0;
        foreach (var (with, query) in forms)
        {
            var name = $"dbo.m{++i}";
            var (create, run) = kind switch
            {
                "view" => ($"CREATE VIEW {name} AS {with} {query};", $"SELECT * FROM {name};"),
                "inline" => ($"CREATE FUNCTION {name}() RETURNS TABLE AS RETURN {with} {query};", $"SELECT * FROM {name}();"),
                "multi" => ($"CREATE FUNCTION {name}() RETURNS @r TABLE (z int) AS BEGIN {with} INSERT INTO @r (z) {query}; RETURN; END;", $"SELECT * FROM {name}();"),
                "scalar" => ($"CREATE FUNCTION {name}() RETURNS int AS BEGIN DECLARE @r TABLE (z int); {with} INSERT INTO @r (z) {query}; RETURN 1; END;", $"SELECT {name}();"),
                "procedure" => ($"CREATE PROCEDURE {name} AS {with} {query};", $"EXEC {name};"),
                "trigger" => ($"CREATE TRIGGER {name} ON dbo.audit AFTER INSERT AS {with} {query};", "INSERT INTO dbo.audit VALUES (1);"),
                _ => (null, $"{with} {query};"),
            };
            var outcome = create is null ? null : await Executed(session, create, token);
            if (outcome is null)
            {
                var ran = await Executed(session, run, token);
                outcome = ran is null ? "" : create is null ? ran : $"run {ran}";
                if (kind == "trigger" && create is not null)
                    _ = await Executed(session, $"DROP TRIGGER {name};", token);
            }

            outcomes.Add($"{with} {query}: {outcome}");
        }

        return outcomes;
    }

    /// <summary>
    /// What creating each of <paramref name="bodies"/> as a <paramref name="kind"/> (a view's or inline function's query for those) gives, in one database at
    /// <paramref name="level"/>, as <see cref="EachCreated"/> gives it of a query.
    /// </summary>
    protected async Task<List<string>> EachBodyCreated(int level, string kind, IEnumerable<string> bodies)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, label nvarchar(10) NULL, qty int NOT NULL); INSERT INTO dbo.item VALUES (7, N'seven', 9); CREATE TABLE dbo.audit (id int NOT NULL);", token);
        await using var session = await scratch.SessionAsync(token);
        var outcomes = new List<string>();
        var i = 0;
        foreach (var body in bodies)
        {
            var name = $"dbo.m{++i}";
            var (create, run) = kind switch
            {
                "view" => ($"CREATE VIEW {name} AS {body};", $"SELECT * FROM {name};"),
                "inline" => ($"CREATE FUNCTION {name}() RETURNS TABLE AS RETURN {body};", $"SELECT * FROM {name}();"),
                "multi" => ($"CREATE FUNCTION {name}() RETURNS @r TABLE (z int) AS BEGIN {body}; RETURN; END;", $"SELECT * FROM {name}();"),
                "scalar" => ($"CREATE FUNCTION {name}() RETURNS int AS BEGIN {body}; RETURN 1; END;", $"SELECT {name}();"),
                "procedure" => ($"CREATE PROCEDURE {name} AS {body};", $"EXEC {name};"),
                "trigger" => ($"CREATE TRIGGER {name} ON dbo.audit AFTER INSERT AS {body};", "INSERT INTO dbo.audit VALUES (1);"),
                _ => (null, $"{body};"),
            };
            var outcome = create is null ? null : await Executed(session, create, token);
            if (outcome is null)
            {
                var ran = await Executed(session, run, token);
                outcome = ran is null ? "" : create is null ? ran : $"run {ran}";
                if (kind == "trigger" && create is not null)
                    _ = await Executed(session, $"DROP TRIGGER {name};", token);
            }

            outcomes.Add($"{body}: {outcome}");
        }

        return outcomes;
    }

    /// <summary>
    /// What creating each body as a <paramref name="kind"/> gives, <c>! n</c> when refused, nothing when created and run, and
    /// <c>run ! n</c> where it is run and fails.
    /// </summary>
    protected async Task<List<string>> BodiesCreated(int level, string kind, IEnumerable<(string Shown, string Body)> bodies, bool run = true)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, qty int NOT NULL); CREATE TABLE dbo.audit (id int NOT NULL); CREATE SEQUENCE dbo.seq AS int;", token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.twice (@x int) RETURNS int AS BEGIN RETURN @x * 2; END;", token);
        await using var session = await scratch.SessionAsync(token);
        var outcomes = new List<string>();
        var i = 0;
        foreach (var (shown, body) in bodies)
        {
            var name = $"dbo.m{++i}";
            var (create, call) = kind switch
            {
                "multi" => ($"CREATE FUNCTION {name}() RETURNS @r TABLE (z int) AS BEGIN {body}; RETURN; END;", $"SELECT * FROM {name}();"),
                "scalar" => ($"CREATE FUNCTION {name}() RETURNS int AS BEGIN {body}; RETURN 1; END;", $"SELECT {name}();"),
                "trigger" => ($"CREATE TRIGGER {name} ON dbo.audit AFTER INSERT AS {body};", "INSERT INTO dbo.audit VALUES (1);"),
                _ => ($"CREATE PROCEDURE {name} AS {body};", $"EXEC {name};"),
            };
            var outcome = await Executed(session, create, token);
            if (outcome is null && run)
                outcome = await Executed(session, call, token) is { } failed ? $"run {failed}" : null;
            if (kind == "trigger")
                _ = await Executed(session, $"DROP TRIGGER IF EXISTS {name};", token);
            outcomes.Add($"{shown}: {outcome}");
        }

        return outcomes;
    }

    /// <summary>Runs <paramref name="batch"/>, reading every result: <c>! n</c> for the error it raises, null when it raises none.</summary>
    protected static async Task<string?> Executed(DatabaseSession session, string batch, CancellationToken token)
    {
        await using var command = session.Command(batch);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.NextResultAsync(token))
            {
            }

            return null;
        }
        catch (SqlException error)
        {
            return string.Create(CultureInfo.InvariantCulture, $"! {error.Number}");
        }
    }
}

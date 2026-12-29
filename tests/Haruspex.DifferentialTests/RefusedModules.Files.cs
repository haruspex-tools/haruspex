using System.Data;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>The same for query files: what haruspex warns that the server refuses each with, and what it does with each as the file's function sends it.</summary>
internal static partial class RefusedModules
{
    /// <summary>The collation of the databases the modules and files are compared in.</summary>
    private const string Collation = "Latin1_General_100_CI_AS";

    /// <summary>
    /// What a file gives: <c>refused n</c> where nothing of it runs, with the first error; <c>ran n</c> where it starts, and fails with one; <c>ran</c> where it ends;
    /// and nothing where it neither runs nor fails.
    /// </summary>
    /// <param name="session">A session of a database with what the file reads.</param>
    /// <param name="text">The file's text.</param>
    /// <param name="token">Cancels it.</param>
    /// <param name="parameter">Its parameter, as the call declares it, sent as null; or null for none.</param>
    public static async Task<string> SentAsAFile(DatabaseSession session, string text, CancellationToken token, string? parameter = null)
    {
        await using var command = session.Command("sys.sp_executesql");
        command.CommandType = CommandType.StoredProcedure;
        command.Parameters.Add("stmt", SqlDbType.NVarChar, -1).Value = $"SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SELECT 1 AS started; {text}";
        if (parameter is not null)
        {
            command.Parameters.Add("params", SqlDbType.NVarChar, -1).Value = parameter;
            command.Parameters.Add(parameter.Split(' ')[0], SqlDbType.NVarChar, 10).Value = DBNull.Value;
        }

        var started = false;
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            do
            {
                started |= reader.FieldCount > 0 && reader.GetName(0) == "started";
            }
            while (await reader.NextResultAsync(token));
        }
        catch (SqlException error)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(started ? "ran" : "refused")} {error.Errors[0].Number}");
        }

        return started ? "ran" : "";
    }

    /// <summary>As <see cref="SentAsAFile(DatabaseSession, string, CancellationToken, string)"/>, in a session of its own, since a <c>USE</c> or a <c>SET</c> may outlast the call it fails in, and undone after.</summary>
    /// <param name="scratch">A database with what the file reads.</param>
    /// <param name="text">The file's text.</param>
    /// <param name="token">Cancels it.</param>
    /// <param name="parameter">Its parameter, or null.</param>
    public static async Task<string> SentAsAFile(ScratchDatabase scratch, string text, CancellationToken token, string? parameter = null)
    {
        await using var session = await scratch.SessionAsync(token);
        await using var begin = session.Command("BEGIN TRANSACTION;");
        await begin.ExecuteNonQueryAsync(token);
        return await SentAsAFile(session, text, token, parameter);
    }

    /// <summary>The error haruspex warns that each query file is refused with, by its place in <paramref name="texts"/>. A file its reader refuses has none.</summary>
    /// <param name="schema">The project.</param>
    /// <param name="texts">The files.</param>
    /// <param name="level">The compatibility level.</param>
    public static Dictionary<int, string> WarnedFiles(string schema, IReadOnlyList<string> texts, int level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-refused-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), schema);
            var read = SqlScriptFolder.Read(dir.FullName, collation: Collation);
            var files = texts.Select((t, i) => QueryFileReader.Parse(SourceLines.WithLineFeeds(t), string.Create(CultureInfo.InvariantCulture, $"q.f{i}")).OrDefault()).OfType<QueryFile>().ToList();
            var warned = IrInference.Infer(read.Model.WithDeclaredCollation(Collation).WithDeclaredLevel(level), [], queries: files).Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject);
            return warned.Select(d => Warning().Match(d.Message)).ToDictionary(m => int.Parse(m.Groups[1].Value["q.f".Length..], CultureInfo.InvariantCulture), m => m.Groups[2].Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Asserts that the server refuses each statement haruspex warns of in a query file, before anything of it runs and with that error, and that haruspex
    /// warns of at least <paramref name="least"/>.
    /// </summary>
    /// <param name="session">A session of a database with what the statements read.</param>
    /// <param name="schema">What they read.</param>
    /// <param name="statements">The statements, each a file.</param>
    /// <param name="level">The compatibility level.</param>
    /// <param name="least">How many haruspex must warn of at least.</param>
    public static async Task ComparedAsFiles(DatabaseSession session, string schema, IReadOnlyList<string> statements, int level, int least)
    {
        var token = TestContext.Current.CancellationToken;
        var warned = WarnedFiles(schema, statements, level);
        var differences = new List<string>();
        foreach (var (at, said) in warned.OrderBy(w => w.Key))
        {
            var given = await SentAsAFile(session, statements[at], token);
            if (!said.Split(" or ").Any(e => given == $"refused {e}"))
                differences.Add($"{statements[at]} haruspex {said}, SQL Server {(given.Length > 0 ? given : "takes it")}");
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {warned.Count} files differ at {level}:\n" + string.Join("\n", differences));
        Assert.True(warned.Count >= least, $"haruspex warns of {warned.Count} of {statements.Count} files.");
    }
}

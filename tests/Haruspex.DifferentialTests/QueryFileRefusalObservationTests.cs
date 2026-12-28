using System.Data;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// When SQL Server refuses a query file, sent as its generated function sends it: through <c>sys.sp_executesql</c>, after the two options, its parameters declared.
/// </summary>
public class QueryFileRefusalObservationTests(SqlServerFixture server)
{
    private const string Options = "SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; ";

    /// <summary>What a file sets: the server refuses it for the column, unless it only parses the file, or reads a name in it otherwise.</summary>
    private static readonly (string File, string Outcome)[] Settings =
    [
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY ON;", ""),
        ("SET PARSEONLY ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", ""),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; IF 1 = 0 SET NOCOUNT, PARSEONLY ON;", ""),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY OFF;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY ON; SET PARSEONLY OFF;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY OFF; SET PARSEONLY ON;", ""),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; USE tempdb;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET NOEXEC ON;", "refused 207"),
        ("SET NOEXEC ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 207"),
        ("SET FMTONLY ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 207"),
        ("SET SHOWPLAN_ALL ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 1067"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\"; SET QUOTED_IDENTIFIER OFF;", "refused 207"),
        ("SET QUOTED_IDENTIFIER OFF; SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\";", "ran"),
        ("IF 1 = 0 SET QUOTED_IDENTIFIER OFF; SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\";", "ran"),
        ("SET ANSI_DEFAULTS OFF; SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\";", "ran"),
        ("USE tempdb; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "ran 208"),
    ];

    [Fact]
    public async Task What_a_file_sets_decides_whether_it_is_compiled_as_it_is_read()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, n nvarchar(20) NULL);", token);
        var outcomes = new List<(string, string)>();
        foreach (var (file, _) in Settings)
            outcomes.Add((file, await Sent(scratch, file, token)));

        Assert.Equal(Settings, outcomes);
    }

    /// <summary>
    /// What a file gives: <c>refused n</c> where nothing of it runs, with the first error; <c>ran n</c> where it starts, and fails with one; <c>ran</c> where it ends;
    /// and nothing where it neither runs nor fails.
    /// </summary>
    private static async Task<string> Sent(ScratchDatabase scratch, string file, CancellationToken token)
    {
        // A session of its own, since a USE or a SET may outlast the call it fails in.
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command("sys.sp_executesql");
        command.CommandType = CommandType.StoredProcedure;
        command.Parameters.Add("stmt", SqlDbType.NVarChar, -1).Value = $"{Options}SELECT 1 AS started; {file}";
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
}

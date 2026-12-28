using System.Data;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A <c>GO</c> around a query file's one batch, sent as the file's function would send it: SQL Server refuses it or takes it for a name, and runs what haruspex leaves of the file
/// (<c>QueryFileReader</c>), with the columns it typed.
/// </summary>
public class QueryFileSeparatorObservationTests(SqlServerFixture server)
{
    private const string Item = "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, n nvarchar(20) NULL);";

    /// <summary>Each file, and what comes of sending it whole: its columns, or its first error.</summary>
    private static readonly (string File, string Whole)[] Files =
    [
        ("SELECT 1 AS a;\nGO\n", "102"),
        ("SELECT 1 AS a;\nGO", "102"),
        ("SELECT 1 AS a;\nGO -- the end\n/* and\nmore */\n", "102"),
        ("SELECT 1 AS a;\nGO\n\nGO\n", "102"),
        ("SELECT 1 AS a;\nGO 1\n", "102"),
        ("SELECT 1 AS a;\nGO;\n", "102"),
        ("GO\nSELECT 1 AS a;\n", "102"),
        ("-- a note\nGO -- why\nGO 1\nSELECT 1 AS a;\nGO\n", "102"),
        // Taken for the table's alias, and for the column's name.
        ("SELECT id, n FROM dbo.item\nGO\n", "id int, n nvarchar"),
        ("SELECT item.id FROM dbo.item\nGO\n", "4104"),
        ("SELECT id AS a, n\nFROM dbo.item WHERE id = 1 ORDER BY n\nGO\n", "102"),
        // In a literal or a comment it is no separator.
        ("SELECT N'a\nGO\n' AS a; /*\nGO\n*/", "a nvarchar"),
    ];

    [Fact]
    public async Task A_file_with_a_separator_runs_once_it_is_left_out_with_the_columns_haruspex_types()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Item, token);
        var whole = new List<(string, string)>();
        foreach (var (file, _) in Files)
        {
            whole.Add((file, await Columns(scratch, file, token)));
            var typed = InferQuery.Infer(Item, file, "q.sql");
            var columns = IrNavigation.Fields(typed).Select(f => $"{f.Name} {((IrScalar)f.Type).Sql!.Split('(')[0]}");
            Assert.Equal((file, string.Join(", ", columns)), (file, await Columns(scratch, typed.Objects.Single().Text!, token)));
        }

        Assert.Equal(Files, whole);
    }

    private static async Task<string> Columns(ScratchDatabase scratch, string text, CancellationToken token)
    {
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command("sys.sp_executesql");
        command.CommandType = CommandType.StoredProcedure;
        command.Parameters.Add("stmt", SqlDbType.NVarChar, -1).Value = $"SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; {text}";
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            var columns = string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => $"{reader.GetName(i)} {reader.GetDataTypeName(i)}"));
            while (await reader.NextResultAsync(token))
                columns += "; another set";
            return columns;
        }
        catch (SqlException error)
        {
            return error.Errors[0].Number.ToString(CultureInfo.InvariantCulture);
        }
    }
}

using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a procedure returns once an object has been renamed or moved, beside what haruspex says of it, and how <c>sp_rename</c> reads its
/// arguments. Observed on SQL Server 2025.
/// </summary>
public class RenamedObjectObservationTests(SqlServerFixture server)
{
    public static TheoryData<string> Names => [.. RenameCases.All.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_renamed_object_returns_what_is_written_beside_what_is_said_of_it(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var one = RenameCases.All[name];
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in one.Before.Split("\nGO\n", StringSplitOptions.RemoveEmptyEntries))
            await scratch.ExecuteAsync(batch, token);
        foreach (var batch in one.Batches)
            await AttemptAsync(scratch, batch, token);
        if (one.First.Length > 0)
            await AttemptAsync(scratch, one.First, token);

        Assert.Equal(one.Returned, await ReturnedAsync(scratch, $"EXEC {one.Reader};", token));
    }

    public static TheoryData<string> ChangesElsewhere => [.. ChangedElsewhere.All.Keys];

    [Theory]
    [MemberData(nameof(ChangesElsewhere))]
    public async Task A_table_of_another_database_is_read_as_that_database_left_it(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var one = ChangedElsewhere.All[name];
        await using var other = await server.ScratchAsync();
        await using var here = await server.ScratchAsync();
        await other.ExecuteAsync("CREATE SCHEMA books;", token);
        foreach (var batch in ChangedElsewhere.Tables)
            await other.ExecuteAsync(batch, token);
        await here.ExecuteAsync($"CREATE PROCEDURE dbo.a AS SELECT entry_id FROM [{other.Name}].books.entry;", token);
        await here.ExecuteAsync($"CREATE SYNONYM dbo.entries FOR [{other.Name}].books.entry;", token);
        await here.ExecuteAsync("CREATE PROCEDURE dbo.b AS SELECT entry_id FROM dbo.entries;", token);
        await here.ExecuteAsync($"CREATE PROCEDURE dbo.c AS SELECT entry_id FROM [{other.Name}].books.line;", token);

        await other.ExecuteAsync(one.Change, token);
        await other.ExecuteAsync(one.Row, token);

        Assert.Equal($"{one.Returned} // {one.Returned} // {one.Returned}", await ReturnedAsync(here, "EXEC dbo.a; EXEC dbo.b; EXEC dbo.c;", token));
    }

    [Fact]
    public async Task Parsename_splits_a_name_as_the_reader_does()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        foreach (var (name, parts) in SplitNames.All)
        {
            await using var command = new SqlCommand("SELECT PARSENAME(@n, 4), PARSENAME(@n, 3), PARSENAME(@n, 2), PARSENAME(@n, 1);", connection);
            command.Parameters.Add("@n", System.Data.SqlDbType.NVarChar, 1035).Value = name;
            await using var reader = await command.ExecuteReaderAsync(token);
            Assert.True(await reader.ReadAsync(token));
            Assert.Equal(parts, string.Join('|', Enumerable.Range(0, 4).Select(i => reader.IsDBNull(i) ? "-" : $"{{{reader.GetString(i)}}}")));
        }
    }

    [Theory]
    [InlineData("EXEC sp_rename plant, spare;", "spare")]
    [InlineData("EXEC sp_rename [dbo.plant], [spare];", "spare")]
    [InlineData("EXEC sp_rename \"dbo.plant\", \"spare\";", "spare")]
    public async Task Sp_rename_reads_an_argument_without_quotation_marks(string rename, string made)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.plant (v int NOT NULL);", token);
        await scratch.ExecuteAsync(rename, token);

        Assert.Equal($"name: {made}", await ReturnedAsync(scratch, "SELECT name FROM sys.tables;", token));
    }

    [Fact]
    public async Task Sp_rename_of_statistics_renames_an_index()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.plant (id int NOT NULL CONSTRAINT uq UNIQUE, v int NOT NULL INDEX ux UNIQUE);", token);
        await scratch.ExecuteAsync("EXEC sp_rename 'dbo.plant.ux', 'ux_new', 'STATISTICS'; EXEC sp_rename 'dbo.plant.uq', 'uq_new', 'STATISTICS';", token);

        Assert.Equal(
            "name: uq_new | name: ux_new // name: uq_new",
            await ReturnedAsync(scratch, "SELECT name FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.plant') AND index_id > 0 ORDER BY name; SELECT name FROM sys.key_constraints;", token));
    }

    /// <summary>The value of <c>$(Column)</c> stands in its place before the server reads the name, so it may have the table's name in it. Two such renames give a read another column's values.</summary>
    [Theory]
    [InlineData("$(Column)", "dbo.plant.v", "dbo.plant.b")]
    [InlineData("dbo.$(Column)", "plant.v", "plant.b")]
    [InlineData("pl$(Column)", "ant.v", "ant.b")]
    public async Task One_variable_may_hold_the_table_s_name_and_the_column_s(string written, string first, string second)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.plant (v int NOT NULL, b nvarchar(9) NOT NULL); INSERT dbo.plant VALUES (1, N'tall');", token);
        await scratch.ExecuteAsync($"EXEC sp_rename '{written.Replace("$(Column)", first, StringComparison.Ordinal)}', 'z', 'COLUMN';", token);
        await scratch.ExecuteAsync($"EXEC sp_rename '{written.Replace("$(Column)", second, StringComparison.Ordinal)}', 'v', 'COLUMN';", token);

        Assert.Equal("v: tall", await ReturnedAsync(scratch, "SELECT v FROM dbo.plant;", token));
    }

    /// <summary>The table's name may be a value with text after it, or have the database's written before it.</summary>
    [Theory]
    [InlineData("dbo.plant.", "")]
    [InlineData("plant.", "dbo.")]
    [InlineData("plant.", "{database}.dbo.")]
    public async Task A_variable_may_hold_the_table_s_name_beside_other_text(string value, string before)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var start = before.Replace("{database}", $"[{scratch.Name}]", StringComparison.Ordinal) + value;
        await scratch.ExecuteAsync("CREATE TABLE dbo.plant (id int NOT NULL CONSTRAINT uq UNIQUE, v int NOT NULL, b nvarchar(9) NOT NULL); INSERT dbo.plant VALUES (1, 1, N'tall');", token);
        await scratch.ExecuteAsync($"EXEC sp_rename '{start}v', 'z', 'COLUMN';", token);
        await scratch.ExecuteAsync($"EXEC sp_rename '{start}b', 'v', 'COLUMN';", token);
        await scratch.ExecuteAsync($"EXEC sp_rename '{start}uq', 'uq2', 'INDEX';", token);
        await scratch.ExecuteAsync("ALTER INDEX uq2 ON dbo.plant DISABLE; INSERT dbo.plant VALUES (1, 2, N'wide');", token);

        Assert.Equal("v: tall | v: wide", await ReturnedAsync(scratch, "SELECT v FROM dbo.plant WHERE id = 1 ORDER BY v;", token));
    }

    /// <summary>Runs a batch that may fail, as a script goes on after one that does.</summary>
    private static async Task AttemptAsync(ScratchDatabase scratch, string batch, CancellationToken token)
    {
        try
        {
            await scratch.ExecuteAsync(batch, token);
        }
        catch (SqlException e) when (Refusals.Contains(e.Number))
        {
            // The database is as the batch left it, which the reader then shows.
        }
    }

    /// <summary>The errors a case's batch may end with: a rename refused, a parameter not given, an object that is there already, and one a rename took away.</summary>
    private static readonly int[] Refusals = [201, 15225, 15248, 15249, 15253, 15335, 15336, 2714, 4902, 208];

    /// <summary>Each result set's rows, as <c>v: 1 | v: 2</c>, separated by two slashes; then the error that ended it.</summary>
    private static async Task<string> ReturnedAsync(ScratchDatabase scratch, string sql, CancellationToken token)
    {
        var sets = new List<string>();
        await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // An observation test's own query.
        await using var command = new SqlCommand(sql, connection);
#pragma warning restore CA2100
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            do
            {
                var values = new List<string>();
                while (await reader.ReadAsync(token))
                {
                    for (var i = 0; i < reader.FieldCount; i++)
                        values.Add($"{reader.GetName(i)}: {(await reader.IsDBNullAsync(i, token) ? "NULL" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))}");
                }

                if (reader.FieldCount > 0)
                    sets.Add(string.Join(" | ", values));
            }
            while (await reader.NextResultAsync(token));
        }
        catch (SqlException e)
        {
            sets.Add($"! {e.Number.ToString(CultureInfo.InvariantCulture)}");
        }

        return string.Join(" // ", sets);
    }
}

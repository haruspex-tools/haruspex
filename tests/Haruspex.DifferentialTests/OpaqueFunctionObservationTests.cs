using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The functions whose result doesn't rest on what their argument holds, over the types haruspex has no scalar model of, and
/// <c>image</c> and <c>xml</c> beside them. Observed on SQL Server 2025 RTM-CU10 at levels 130 to 170; <c>json</c> and <c>vector</c>
/// are new in it.
/// </summary>
public class OpaqueFunctionObservationTests(SqlServerFixture server)
{
    private static readonly int[] Levels = [130, 140, 150, 160, 170];

    /// <summary>Each type, by the name of its column, with a value of it and an empty one.</summary>
    private static readonly (string Column, string Type, string Value, string Empty)[] Types =
    [
        ("j", "json", "N'{\"a\":1}'", "N'[]'"),
        ("tx", "text", "'zz'", "''"),
        ("ntx", "ntext", "N'zz'", "N''"),
        ("img", "image", "0x0102", "0x"),
        ("x", "xml", "'<a/>'", "''"),
        ("h", "hierarchyid", "'/1/'", "'/'"),
        ("sv", "sql_variant", "1", "''"),
        ("g", "geography", "'POINT(1 2)'", "'POINT EMPTY'"),
        ("gm", "geometry", "'POINT(1 2)'", "'POINT EMPTY'"),
        ("v", "vector(2)", "'[1,2]'", "'[0,0]'"),
    ];

    /// <summary>A session in a new database whose table holds a value of each type, an empty one, and NULL, in that order.</summary>
    private async Task<(ScratchDatabase Database, ScratchSession Session)> OpenAsync()
    {
        await server.RequireAsync();
        var database = await server.ScratchAsync();
        var session = await database.SessionAsync(TestContext.Current.CancellationToken);
        await Rows(session, $"""
            CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, {string.Join(", ", Types.Select(t => $"{t.Column} {t.Type} NULL"))});
            INSERT dbo.t VALUES (1, {string.Join(", ", Types.Select(t => t.Value))});
            INSERT dbo.t VALUES (2, {string.Join(", ", Types.Select(t => t.Empty))});
            INSERT dbo.t VALUES (3{string.Concat(Types.Select(_ => ", NULL"))});
            """);
        return (database, session);
    }

    /// <summary>The first column's type and its values in order, or the number of the error.</summary>
    private static async Task<string> Rows(ScratchSession session, string batch)
    {
        try
        {
            await using var command = session.Command(batch);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            var values = new List<string>();
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                values.Add(await reader.IsDBNullAsync(0, TestContext.Current.CancellationToken) ? "NULL" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
            return reader.FieldCount == 0 ? "" : $"{reader.GetDataTypeName(0)}: {string.Join(",", values)}";
        }
        catch (SqlException e)
        {
            return $"error {e.Number}";
        }
    }

    /// <summary>The types above an alias type can be made over.</summary>
    private static readonly string[] Aliased = ["tx", "ntx", "img", "sv"];

    /// <summary>Makes an alias type over each type that takes one, and a table of them with the values of <c>dbo.t</c>.</summary>
    private static async Task AliasAsync(ScratchSession session)
    {
        foreach (var column in Aliased)
            Assert.Equal("", await Rows(session, $"CREATE TYPE dbo.{column}_alias FROM {Types.Single(t => t.Column == column).Type};"));
        Assert.Equal("", await Rows(session, $"CREATE TABLE dbo.a (id int NOT NULL PRIMARY KEY, {string.Join(", ", Aliased.Select(c => $"{c} dbo.{c}_alias NULL"))});"));
        Assert.Equal("", await Rows(session, $"INSERT dbo.a SELECT t.id, {string.Join(", ", Aliased.Select(c => $"t.{c}"))} FROM dbo.t AS t;"));
    }

    [Fact]
    public async Task Datalength_of_an_alias_type_is_an_int_as_of_the_type_under_it_and_only_four_of_these_types_take_one()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        foreach (var (type, error) in ((string, int)[])[("json", 13657), ("vector(2)", 42212), ("xml", 15226), ("hierarchyid", 222), ("geography", 222), ("geometry", 222)])
            Assert.Equal((type, $"error {error}"), (type, await Rows(session, $"CREATE TYPE dbo.refused FROM {type};")));
        await AliasAsync(session);
        foreach (var level in Levels)
        {
            await Rows(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            foreach (var column in Aliased)
            {
                var said = await Rows(session, $"SELECT DATALENGTH(a.{column}) AS v FROM dbo.a AS a ORDER BY a.id;");
                Assert.StartsWith("int: ", said, StringComparison.Ordinal);
                Assert.Equal((column, await Rows(session, $"SELECT DATALENGTH(t.{column}) AS v FROM dbo.t AS t ORDER BY t.id;")), (column, said));
            }
        }
    }

    [Fact]
    public async Task Datalength_is_an_int_over_every_type_without_a_scalar_model_and_null_only_when_its_argument_is()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        foreach (var level in Levels)
        {
            await Rows(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            foreach (var (column, _, _, _) in Types)
            {
                foreach (var form in (string[])[$"t.{column}", $"CASE WHEN t.id > 0 THEN t.{column} END", $"(SELECT t.{column})"])
                {
                    var said = await Rows(session, $"SELECT DATALENGTH({form}) AS v FROM dbo.t AS t ORDER BY t.id;");
                    Assert.StartsWith("int: ", said, StringComparison.Ordinal);
                    var values = said["int: ".Length..].Split(',');
                    Assert.Equal((form, 3, "NULL"), (form, values.Length, values[2]));
                    Assert.DoesNotContain("NULL", values[..2]);
                }
            }
        }

        // It counts the form the server stores, so it can be 0, and says nothing of the text.
        Assert.Equal("int: 2,0,NULL", await Rows(session, "SELECT DATALENGTH(t.tx) AS v FROM dbo.t AS t ORDER BY t.id;"));
        Assert.Equal("int: 4,0,NULL", await Rows(session, "SELECT DATALENGTH(t.sv) AS v FROM dbo.t AS t ORDER BY t.id;"));
    }

    [Fact]
    public async Task A_checksum_of_an_alias_type_reads_skips_or_refuses_it_as_the_type_under_it()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        await AliasAsync(session);
        foreach (var level in Levels)
        {
            await Rows(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            foreach (var column in Aliased)
            {
                foreach (var call in (string[])[$"CHECKSUM(r.{column})", $"BINARY_CHECKSUM(r.{column})", $"BINARY_CHECKSUM(r.{column}, r.id)"])
                {
                    var said = await Rows(session, $"SELECT {call} AS v FROM dbo.a AS r ORDER BY r.id;");
                    Assert.Equal((call, await Rows(session, $"SELECT {call} AS v FROM dbo.t AS r ORDER BY r.id;")), (call, said));
                    Assert.DoesNotContain("NULL", said, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public async Task Checksum_and_binary_checksum_read_a_hierarchyid_and_a_sql_variant_and_no_other_type_without_a_scalar_model()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        foreach (var level in Levels)
        {
            await Rows(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            foreach (var (column, _, _, _) in Types)
            {
                var read = column is "h" or "sv";
                foreach (var (call, refused) in ((string, int)[])[($"CHECKSUM(t.{column})", 8116), ($"CHECKSUM(t.id, t.{column})", 8116), ($"BINARY_CHECKSUM(t.{column})", 8184), ($"BINARY_CHECKSUM(t.{column}, NULL)", 8184)])
                {
                    var said = await Rows(session, $"SELECT {call} AS v FROM dbo.t AS t ORDER BY t.id;");
                    if (read)
                        Assert.Equal((call, true, false), (call, said.StartsWith("int: ", StringComparison.Ordinal), said.Contains("NULL", StringComparison.Ordinal)));
                    else
                        Assert.Equal((call, $"error {refused}"), (call, said));
                }

                // Beside a value it reads, BINARY_CHECKSUM skips one it can't, and is never NULL.
                var beside = await Rows(session, $"SELECT BINARY_CHECKSUM(t.{column}, t.id) AS v FROM dbo.t AS t ORDER BY t.id;");
                Assert.Equal((column, true, false), (column, beside.StartsWith("int: ", StringComparison.Ordinal), beside.Contains("NULL", StringComparison.Ordinal)));
            }
        }
    }
}

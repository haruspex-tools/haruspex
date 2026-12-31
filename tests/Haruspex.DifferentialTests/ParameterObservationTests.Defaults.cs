using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What the keyword <c>DEFAULT</c> is as a parameter's default, and where the server takes it: NULL, in a procedure alone
/// (docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md).
/// </summary>
public partial class ParameterObservationTests
{
    [Fact]
    public async Task The_keyword_default_as_a_procedure_s_default_is_null_for_every_type()
    {
        await server.RequireAsync();
        var types = server.Those(
            "bit", "tinyint", "smallint", "int", "bigint", "decimal(9,2)", "numeric(5,0)", "money", "smallmoney", "float", "real",
            "char(3)", "varchar(10)", "varchar(max)", "nchar(3)", "nvarchar(20)", "nvarchar(max)", "text", "ntext", "image",
            "binary(4)", "varbinary(8)", "varbinary(max)", "date", "time", "datetime", "datetime2", "datetimeoffset", "smalldatetime",
            "uniqueidentifier", "xml", "sql_variant", "json", "vector(3)", "hierarchyid", "geography", "geometry", "rowversion", "sysname",
            "dbo.obs_hue", "dbo.obs_hue_required");
        string[] setup =
        [
            "CREATE TYPE dbo.obs_hue FROM nvarchar(20) NULL;",
            "CREATE TYPE dbo.obs_hue_required FROM nvarchar(20) NOT NULL;",
            .. types.Select((type, i) => $"CREATE PROCEDURE dbo.obs_default_{i} @x {type} = DEFAULT AS INSERT INTO #seen VALUES (N'{type}', IIF(@x IS NULL, 1, 0));"),
        ];
        var calls = types.Select((_, i) => $"EXEC dbo.obs_default_{i}; EXEC dbo.obs_default_{i} DEFAULT; EXEC dbo.obs_default_{i} @x = DEFAULT;");

        // Left out, and sent DEFAULT by place and by name: three calls a type, NULL in each.
        Assert.Equal(
            $"calls,nulls: {types.Length * 3},{types.Length * 3}",
            (await ObservedCall.Run(server, setup, $"CREATE TABLE #seen (type nvarchar(40), is_null int); {string.Join(" ", calls)} SELECT COUNT(*) AS calls, SUM(is_null) AS nulls FROM #seen;")).ToString());
    }

    [Fact]
    public async Task An_output_parameter_s_default_written_as_the_keyword_is_null_where_the_call_leaves_it_out()
    {
        string[] setup = ["CREATE PROCEDURE dbo.obs_default_out @x int = DEFAULT OUTPUT AS SELECT @x AS started; SET @x = 7;"];

        Assert.Equal(
            "started: null | started: 3 | ended: 7",
            (await ObservedCall.Run(server, setup, "EXEC dbo.obs_default_out; DECLARE @v int = 3; EXEC dbo.obs_default_out @v OUTPUT; SELECT @v AS ended;")).ToString());
    }

    [Theory]
    [InlineData("CREATE FUNCTION dbo.obs_default_f (@x int = DEFAULT) RETURNS int AS BEGIN RETURN @x; END;", 102)]
    [InlineData("CREATE FUNCTION dbo.obs_default_f (@x int = DEFAULT) RETURNS TABLE AS RETURN SELECT @x AS x;", 102)]
    [InlineData("CREATE FUNCTION dbo.obs_default_f (@x int = DEFAULT) RETURNS @t TABLE (x int) AS BEGIN INSERT INTO @t VALUES (@x); RETURN; END;", 102)]
    [InlineData("CREATE PROCEDURE dbo.obs_default_p @x dbo.obs_rows = DEFAULT READONLY AS SELECT COUNT(*) AS n FROM @x;", 206)]
    [InlineData("CREATE PROCEDURE dbo.obs_default_p @x CURSOR VARYING = DEFAULT OUTPUT AS SELECT 1 AS n;", 102)]
    [InlineData("CREATE PROCEDURE dbo.obs_default_p @x int = (DEFAULT) AS SELECT @x AS x;", 102)]
    public async Task A_function_a_table_type_and_a_cursor_take_no_default_written_as_the_keyword(string create, int error)
    {
        // EXEC of the text, since a CREATE must be alone in its batch; what it raises first is its error.
        var outcome = await ObservedCall.Run(server, ["CREATE TYPE dbo.obs_rows AS TABLE (n int NOT NULL);"], $"EXEC (N'{create}');", errorsAsMessages: true);

        Assert.Equal(error, outcome.Messages[0]);
    }

    [Fact]
    public async Task A_clr_procedure_s_default_written_as_the_keyword_is_recorded_as_null()
    {
        await using var clr = await server.ClrAsync();
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.apply_word @group nvarchar(64) = DEFAULT AS EXTERNAL NAME Shelf.[Shelf].Apply;");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.apply_null @group nvarchar(64) = NULL AS EXTERNAL NAME Shelf.[Shelf].Apply;");

        Assert.Equal(
            "name,has_default_value,default_value: apply_null,True,null;apply_word,True,null",
            (await clr.CallAsync("SELECT OBJECT_NAME(object_id) AS name, has_default_value, default_value FROM sys.parameters WHERE OBJECT_NAME(object_id) IN (N'apply_null', N'apply_word') ORDER BY name;")).ToString());
    }
}

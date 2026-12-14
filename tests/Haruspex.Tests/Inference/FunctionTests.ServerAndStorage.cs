using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

// What the server has counted since it started, and its files: FunctionObservationTests.ServerAndStorage.cs observes each.
public partial class FunctionTests
{
    [Theory]
    [InlineData("@@CONNECTIONS")]
    [InlineData("@@CPU_BUSY")]
    [InlineData("@@IDLE")]
    [InlineData("@@IO_BUSY")]
    [InlineData("@@PACK_RECEIVED")]
    [InlineData("@@PACK_SENT")]
    [InlineData("@@PACKET_ERRORS")]
    [InlineData("@@TOTAL_ERRORS")]
    [InlineData("@@TOTAL_READ")]
    [InlineData("@@total_write")]
    public void A_counter_of_the_servers_is_an_int_that_may_be_null_past_the_largest_int(string counter)
    {
        // The_servers_counters_are_int_with_a_value_wherever_they_are_read_and_past_an_int_were_not_observed: never seen past an int,
        // so it may be NULL there, whatever the session's options, as what they do to it was not observed either.
        var doc = Procedure($"SELECT {counter} AS a, ISNULL({counter}, 0) AS b;");
        Assert.Equal("int arithmetic-overflow", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Contains("not observed", Assert.Single(Field(doc, "a").NullableBecause).Detail, StringComparison.Ordinal);

        var strict = InferProcedure.Infer("dbo.p", new SessionOptions(AnsiWarnings: true, ArithAbort: true), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {counter} AS a;"));
        Assert.Equal("int arithmetic-overflow", Typed(strict, "a"));
    }

    [Fact]
    public void Timeticks_is_a_constant_of_the_machine_so_never_null() =>
        Assert.Equal("int", Typed(Procedure("SELECT @@TIMETICKS AS a;"), "a"));

    [Fact]
    public void Publishingservername_is_session_state_as_the_servers_name_is()
    {
        // Publishingservername_is_nvarchar_128_the_servers_own_name_outside_replication: NULL where @@SERVERNAME is.
        var doc = Procedure("SELECT PUBLISHINGSERVERNAME() AS a, PUBLISHINGSERVERNAME(1) AS b;");
        Assert.Equal("nvarchar(128) session-state", Typed(doc, "a"));
        Assert.Equal("NULL on a server with no local name", Assert.Single(Field(doc, "a").NullableBecause).Detail);
        Unknown(doc, "b");
    }

    [Fact]
    public void Get_filestream_transaction_context_is_unknown_as_filestream_was_not_observed()
    {
        // Get_filestream_transaction_context_is_refused_where_filestream_is_off_as_it_is_on_linux.
        var doc = Procedure("SELECT GET_FILESTREAM_TRANSACTION_CONTEXT() AS a;");
        Assert.Equal("unknown: unsupported-expression", Typed(doc, "a"));
        Assert.Contains("FILESTREAM", Why(doc, "a"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sys.fn_virtualfilestats(NULL, NULL)")]
    [InlineData("fn_virtualfilestats(DB_ID(), 1)")]
    [InlineData("[sys].[FN_VIRTUALFILESTATS](t.n, DEFAULT)")]
    public void Fn_virtualfilestats_gives_its_twelve_columns_never_null(string call)
    {
        // Fn_virtualfilestats_gives_twelve_columns_never_null_for_every_kind_of_file_it_has_a_row_for.
        var doc = Procedure($"SELECT v.* FROM dbo.t AS t CROSS APPLY {call} AS v;");
        Assert.Equal(
            [
                "DbId smallint", "FileId smallint", "TimeStamp bigint", "NumberReads bigint", "BytesRead bigint", "IoStallReadMS bigint", "NumberWrites bigint",
                "BytesWritten bigint", "IoStallWriteMS bigint", "IoStallMS bigint", "BytesOnDisk bigint", "FileHandle varbinary(8)",
            ],
            Fields(doc).Select(f => $"{f.Name} {Typed(doc, f.Name!)}"));
    }

    [Fact]
    public void A_bare_fn_virtualfilestats_is_the_servers_whatever_the_project_defines()
    {
        // Fn_virtualfilestats_is_the_servers_own_without_a_schema_and_is_there_at_every_compatibility_level.
        var doc = InferProcedure.Infer(
            "dbo.p",
            ("f.sql", "CREATE FUNCTION dbo.fn_virtualfilestats (@a int, @b int) RETURNS TABLE AS RETURN SELECT 1 AS mine;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT v.DbId, m.mine FROM fn_virtualfilestats(1, 1) AS v CROSS JOIN dbo.fn_virtualfilestats(1, 1) AS m;"));
        Assert.Equal("smallint", Typed(doc, "DbId"));
        Assert.Equal("int", Typed(doc, "mine"));
    }

    [Theory]
    [InlineData("SELECT v.DbId FROM sys.fn_virtualfilestats(1) AS v;")]
    [InlineData("SELECT v.DbId FROM sys.fn_virtualfilestats(1, 1, 1) AS v;")]
    [InlineData("SELECT v.DbId FROM master.sys.fn_virtualfilestats(1, 1) AS v;")]
    [InlineData("SELECT v.DbId FROM ::fn_virtualfilestats(1, 1) AS v;")]
    public void Fn_virtualfilestats_called_as_the_server_refuses_or_not_modelled_is_unknown(string body) =>
        Unknown(Procedure(body), "DbId");
}

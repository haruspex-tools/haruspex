using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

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

    private const string Pointed = "CREATE TABLE dbo.tx (id int NOT NULL, t text NULL, n ntext NULL, i image NULL, tn text NOT NULL, v varchar(max) NULL);\nGO\n";

    private static IrDocument Pointers(string body) =>
        InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("tx.sql", Pointed), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));

    [Fact]
    public void Partition_is_an_int_never_null_whatever_its_argument()
    {
        // Partition_is_an_int_never_null_for_a_null_argument_or_one_that_overflows: neither a NULL nor an overflow makes it NULL.
        var doc = Procedure("SELECT $PARTITION.by_id(v) AS a, $PARTITION.by_id(NULL) AS b, $PARTITION.by_id(bi * 2) AS c, $PARTITION.by_id(id, 1) AS d, $PARTITION.by_id(missing) AS e FROM dbo.t;");
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Unknown(doc, "d");
        Unknown(doc, "e");
        Assert.NotEqual(IrFactSourceKind.Engine, Assert.IsType<IrScalar>(Field(doc, "a").Type).Facets?.Min?.From.Kind);
    }

    [Fact]
    public void Textptr_of_a_tables_text_column_may_always_be_null()
    {
        // Textptr_is_a_varbinary_16_null_for_a_value_never_written_and_not_for_one_changed_to_null, and
        // Textptr_of_a_not_null_column_of_a_linked_server_is_null.
        var doc = Pointers("SELECT TEXTPTR(x.tn) AS a, TEXTPTR(x.t) AS b, TEXTPTR((x.n)) AS c, TEXTPTR(y.i) AS d, TEXTPTR(y.tn) AS e FROM dbo.tx AS x LEFT JOIN dbo.tx AS y ON y.id = x.id + 1;");
        Assert.Equal("varbinary(16) out-of-range", Typed(doc, "a"));
        Assert.Contains("no text pointer", Assert.Single(Field(doc, "a").NullableBecause).Detail, StringComparison.Ordinal);
        foreach (var (name, reason) in new[] { ("b", "nullable-column"), ("c", "nullable-column"), ("d", "unmatched-row"), ("e", "unmatched-row") })
        {
            Assert.StartsWith("varbinary(16) ", Typed(doc, name), StringComparison.Ordinal);
            Assert.Contains("out-of-range", Typed(doc, name), StringComparison.Ordinal);
            Assert.Contains(reason, Typed(doc, name), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("SELECT TEXTPTR(x.tn) AS a FROM (SELECT tn FROM dbo.tx) AS x;")]
    [InlineData("WITH c AS (SELECT tn FROM dbo.tx) SELECT TEXTPTR(x.tn) AS a FROM c AS x;")]
    [InlineData("SELECT TEXTPTR(CAST('a' AS text)) AS a;")]
    [InlineData("SELECT TEXTPTR(x.tn, 1) AS a FROM dbo.tx AS x;")]
    public void Textptr_of_anything_the_server_refuses_is_unknown(string body) => Unknown(Pointers(body), "a");

    [Fact]
    public void A_procedure_with_textptr_of_a_column_of_another_type_is_not_typed() =>
        AssertRefused(Pointers("SELECT TEXTPTR(x.v) AS a, 5 AS five FROM dbo.tx AS x;"), "TEXTPTR(x.v)", "varchar(max)", 8116);

    [Fact]
    public void Textptr_with_a_value_never_proves_its_column()
    {
        // Textptr_is_a_varbinary_16_null_for_a_value_never_written_and_not_for_one_changed_to_null: a value changed to NULL keeps
        // its pointer, so neither the column nor the pointer read again is proved.
        // Each is read of an image column, since a text or ntext column's own value is unknown.
        foreach (var filter in new[] { "TEXTPTR(x.i) IS NOT NULL", "TEXTPTR(x.i) <> 0x00", "TEXTVALID('dbo.tx.i', TEXTPTR(x.i)) = 1" })
            Assert.Contains("nullable-column", Typed(Pointers($"SELECT x.i AS a FROM dbo.tx AS x WHERE {filter};"), "a"), StringComparison.Ordinal);
    }

    [Fact]
    public void Textvalid_is_an_int_of_0_or_1_never_null()
    {
        // Textvalid_is_an_int_of_0_or_1_never_null_for_a_null_name_or_pointer, and
        // Textvalid_takes_a_name_and_a_pointer_of_the_types_that_convert_implicitly for d.
        var doc = Pointers("SELECT TEXTVALID('dbo.tx.t', TEXTPTR(x.t)) AS a, TEXTVALID(NULL, NULL) AS b, TEXTVALID('dbo.tx.t') AS c FROM dbo.tx AS x;");
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal(("0", "1", "TEXTVALID"), Range(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Unknown(doc, "c");

        var refused = Pointers("SELECT TEXTVALID('dbo.tx.t', 'x') AS d, 5 AS five FROM dbo.tx AS x;");
        Assert.Null(refused.Objects[0].Results);
        Assert.Contains("TEXTVALID('dbo.tx.t', 'x') is given varchar as argument 2, which SQL Server refuses (error 257 or 260)", Assert.Single(refused.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IDENTITY(int, 1, 1)", "int")]
    [InlineData("IDENTITY(integer, 1, 1)", "int")]
    [InlineData("IDENTITY(tinyint, 1, 1)", "tinyint")]
    [InlineData("IDENTITY(smallint, 5, -1)", "smallint")]
    [InlineData("IDENTITY(bigint)", "bigint")]
    [InlineData("IDENTITY(decimal(10, 0), 1, 1)", "decimal(10,0)")]
    [InlineData("IDENTITY(decimal, 1, 1)", "decimal(18,0)")]
    [InlineData("IDENTITY(numeric(38), 1, 1)", "numeric(38,0)")]
    public void Identity_in_select_into_makes_a_column_of_the_type_it_names_never_null(string identity, string type)
    {
        // The_identity_function_makes_a_column_of_the_type_it_names_never_null. An insert that leaves the column out gives it its
        // next value, so it stays never null.
        var doc = Procedure($"SELECT {identity} AS i, t.v INTO #made FROM dbo.t AS t; INSERT INTO #made (v) VALUES (NULL); INSERT INTO #made VALUES (1); SELECT m.i, m.v FROM #made AS m;");
        Assert.Equal(type, Typed(doc, "i"));
        Assert.Equal(type, Typed(Procedure($"CREATE TABLE #made WITH (DISTRIBUTION = ROUND_ROBIN) AS SELECT {identity} AS i, t.v FROM dbo.t AS t; SELECT m.i FROM #made AS m;"), "i"));
    }

    [Theory]
    [InlineData("SELECT IDENTITY(float, 1, 1) AS i INTO #made FROM dbo.t; SELECT i FROM #made;")]
    [InlineData("SELECT IDENTITY(decimal(10, 2), 1, 1) AS i INTO #made FROM dbo.t; SELECT i FROM #made;")]
    [InlineData("SELECT IDENTITY(code, 1, 1) AS i INTO #made FROM dbo.t; SELECT i FROM #made;")]
    [InlineData("SELECT IDENTITY(int, 1, 1) AS i INTO #made FROM dbo.t UNION ALL SELECT 1; SELECT i FROM #made;")]
    [InlineData("SELECT IDENTITY(int, 1, 1) AS i FROM dbo.t;")]
    public void Identity_as_the_server_refuses_it_or_of_an_alias_type_is_unknown(string body)
    {
        // The_identity_function_is_refused_elsewhere_and_of_any_other_type, and
        // The_identity_function_makes_a_column_of_the_type_it_names_never_null for the alias type.
        var doc = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("code.sql", "CREATE TYPE dbo.code FROM int NOT NULL;"), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));
        Unknown(doc, "i");
    }
}

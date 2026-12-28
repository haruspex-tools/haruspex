namespace Haruspex.Tests.Inference;

// A missing column beside a table or type of the project that SQL Server doesn't surely create: the statement may wait
// until it runs, or the module may be refused for the other name, so HAR2110 doesn't say that the column refuses it at CREATE
// (observed: BindingObservationTests.ColumnsNotFound).
public partial class ColumnNotFoundTests
{
    /// <summary>A table SQL Server refuses for its two primary keys (8110).</summary>
    private const string TwoKeys = "CREATE TABLE shop.twice (id int NOT NULL PRIMARY KEY, n int NOT NULL, PRIMARY KEY (n));";

    /// <summary>A table type it refuses for the same, and an alias type for its length (131).</summary>
    private const string RefusedTypes = "CREATE TYPE shop.pairs AS TABLE (id int NOT NULL PRIMARY KEY, n int NOT NULL, PRIMARY KEY (n));\nGO\nCREATE TYPE shop.wide FROM varchar(9000);";

    private const string Twice = "shop.twice, which SQL Server may not have created,";

    /// <summary>The message of the one HAR2110 over <paramref name="definitions"/> and <paramref name="module"/>.</summary>
    private static string Said(string definitions, string module) => Assert.Single(Warnings(Run(definitions, module))).Message;

    [Theory]
    [InlineData("SELECT t.id FROM shop.twice AS t WHERE t.missing = 1;", "the table shop.twice has no column missing")]
    [InlineData("SELECT id FROM shop.twice WHERE missing = 1;", "no table in scope has the column missing")]
    [InlineData("SELECT o.id FROM shop.twice AS t JOIN shop.orders AS o ON o.id = t.id WHERE o.missing = 1;", "the table shop.orders has no column missing")]
    [InlineData("SELECT o.id FROM shop.orders AS o WHERE o.missing = 1 AND EXISTS (SELECT 1 FROM shop.twice);", "the table shop.orders has no column missing")]
    [InlineData("UPDATE shop.twice SET n = 1 WHERE missing = 1;", "no table in scope has the column missing")]
    [InlineData("DELETE FROM shop.twice WHERE missing = 1;", "no table in scope has the column missing")]
    public void A_statement_over_a_table_the_server_refuses_is_never_said_to_be_refused_at_create(string body, string detail) =>
        Assert.Equal(
            $"SQL Server refuses the procedure shop.p: {detail} (error 207). It does so at CREATE, or, if it meets {Twice} first in the statement and can't find it, only when the statement runs.",
            Said(TwoKeys, $"CREATE PROCEDURE shop.p AS {body}"));

    [Fact]
    public void So_in_a_multi_statement_function() =>
        Assert.Equal(
            $"SQL Server refuses the function shop.p: no table in scope has the column missing (error 207). It does so at CREATE, or, if it meets {Twice} first in the statement and can't find it, only when the statement runs.",
            Said(TwoKeys, "CREATE FUNCTION shop.p () RETURNS @r TABLE (id int) AS BEGIN INSERT @r SELECT id FROM shop.twice WHERE missing = 1; RETURN; END;\nGO\nCREATE PROCEDURE shop.q AS SELECT id FROM shop.p();"));

    [Theory]
    [InlineData("view", "CREATE VIEW shop.v AS SELECT id FROM shop.twice WHERE missing = 1;\nGO\nCREATE PROCEDURE shop.p AS SELECT id FROM shop.v;")]
    [InlineData("function", "CREATE FUNCTION shop.v () RETURNS TABLE AS RETURN SELECT id FROM shop.twice WHERE missing = 1;\nGO\nCREATE PROCEDURE shop.p AS SELECT id FROM shop.v();")]
    public void A_view_or_inline_function_over_one_is_refused_for_the_column_or_for_that(string kind, string module) =>
        Assert.Equal(
            $"SQL Server refuses to create the {kind} shop.v: no table in scope has the column missing (error 207), or, if it meets {Twice} first and can't find it, for that.",
            Said(TwoKeys, module));

    [Fact]
    public void A_view_over_a_refused_table_may_not_be_there_either() =>
        Assert.Contains(
            "if it meets shop.v, which SQL Server may not have created, first in the statement",
            Said(TwoKeys, "CREATE VIEW shop.v AS SELECT id FROM shop.twice;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.v AS v JOIN shop.orders AS o ON o.id = v.id WHERE o.missing = 1;"),
            StringComparison.Ordinal);

    [Fact]
    public void A_table_its_script_creates_after_the_procedure_may_not_be_there() =>
        Assert.Contains(
            "if it meets shop.later, which SQL Server may not have created, first in the statement",
            Assert.Single(Warnings(Run("CREATE PROCEDURE shop.p AS SELECT id FROM shop.later WHERE missing = 1;\nGO\nCREATE TABLE shop.later (id int NOT NULL);"))).Message,
            StringComparison.Ordinal);

    [Fact]
    public void A_statement_over_a_temporary_table_and_a_refused_one_gives_no_warning() =>
        Assert.Empty(Warnings(Run(TwoKeys, "CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); SELECT t.n FROM #t AS t JOIN shop.twice AS w ON w.id = t.n WHERE t.missing = 1; END;")));

    [Fact]
    public void Another_statement_s_refused_table_changes_nothing() =>
        Assert.Equal(
            "SQL Server refuses to create the procedure shop.p: no table in scope has the column missing (error 207).",
            Said(TwoKeys, "CREATE PROCEDURE shop.p AS BEGIN SELECT id FROM shop.twice; SELECT id FROM shop.orders WHERE missing = 1; END;"));

    // ---- what refuses the module for itself ------------------------------------------------------------------------------

    [Theory]
    // A type the server refused isn't there for the module that names it (2715), in whichever statement.
    [InlineData("procedure shop.p", "shop.pairs", "CREATE PROCEDURE shop.p AS BEGIN DECLARE @t shop.pairs; SELECT id FROM shop.orders WHERE missing = 1; END;")]
    // Without its schema it is the same type.
    [InlineData("procedure shop.p", "wide", "CREATE PROCEDURE shop.p AS BEGIN DECLARE @v wide; SELECT id FROM shop.orders WHERE missing = 1; END;")]
    [InlineData("procedure shop.p", "pairs", "CREATE PROCEDURE shop.p AS BEGIN DECLARE @t pairs; SELECT id FROM shop.orders WHERE missing = 1; END;")]
    [InlineData("procedure shop.p", "wide", "CREATE PROCEDURE shop.p AS BEGIN DECLARE @t TABLE (a wide); SELECT id FROM shop.orders WHERE missing = 1; END;")]
    [InlineData("procedure shop.p", "wide", "CREATE PROCEDURE shop.p @w wide AS SELECT id FROM shop.orders WHERE missing = 1;")]
    [InlineData("procedure shop.p", "shop.wide", "CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE missing = 1 AND CAST(id AS shop.wide) = '1';")]
    [InlineData("procedure shop.p", "shop.pairs", "CREATE PROCEDURE shop.p @t shop.pairs READONLY AS SELECT id FROM shop.orders WHERE missing = 1;")]
    [InlineData("function shop.f", "shop.wide", "CREATE FUNCTION shop.f (@w shop.wide) RETURNS TABLE AS RETURN SELECT id FROM shop.orders WHERE missing = 1;\nGO\nCREATE PROCEDURE shop.p AS SELECT id FROM shop.f('a');")]
    [InlineData("function shop.f", "shop.wide", "CREATE FUNCTION shop.f () RETURNS @r TABLE (c shop.wide) AS BEGIN INSERT @r SELECT id FROM shop.orders WHERE missing = 1; RETURN; END;\nGO\nCREATE PROCEDURE shop.p AS SELECT c FROM shop.f();")]
    [InlineData("view shop.v", "shop.wide", "CREATE VIEW shop.v AS SELECT id FROM shop.orders WHERE missing = 1 AND CAST(id AS shop.wide) = '1';\nGO\nCREATE PROCEDURE shop.p AS SELECT id FROM shop.v;")]
    public void A_module_that_names_a_type_the_server_refuses_is_refused_for_the_column_or_for_that(string named, string type, string module) =>
        Assert.Equal(
            $"SQL Server refuses to create the {named}: no table in scope has the column missing (error 207), or, if it meets {type}, which SQL Server may not have created, first and can't find it, for that.",
            Said(RefusedTypes, module));

    [Theory]
    // The statement may wait for its table, or the module be refused for its type: which isn't said.
    [InlineData("CREATE PROCEDURE shop.p @t shop.pairs READONLY AS SELECT o.id FROM shop.nowhere AS x JOIN shop.orders AS o ON o.id = x.id WHERE o.missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p @t shop.pairs READONLY AS BEGIN CREATE TABLE #t (n int); SELECT n FROM #t WHERE missing = 1; END;")]
    // A type the project lacks refuses the module for itself in a declaration as in the body (2715).
    [InlineData("CREATE PROCEDURE shop.p @t shop.no_such_type AS SELECT id FROM shop.orders WHERE missing = 1;")]
    // So it does after one that the server may have created.
    [InlineData("CREATE PROCEDURE shop.p @t shop.pairs READONLY, @n shop.no_such_type AS SELECT id FROM shop.orders WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p @t shop.pairs READONLY AS BEGIN DECLARE @n no_such_type; SELECT id FROM shop.orders WHERE missing = 1; END;")]
    [InlineData("CREATE FUNCTION shop.f () RETURNS @r TABLE (c shop.no_such_type) AS BEGIN INSERT @r SELECT id FROM shop.orders WHERE missing = 1; RETURN; END;\nGO\nCREATE PROCEDURE shop.p AS SELECT c FROM shop.f();")]
    public void A_module_that_may_be_refused_for_a_type_first_gives_no_warning_where_its_outcome_is_not_one_of_two(string module) =>
        Assert.Empty(Warnings(Run(RefusedTypes, module)));

    [Theory]
    [InlineData("DECLARE @c code;")]
    [InlineData("DECLARE @t TABLE (c code);")]
    [InlineData("DECLARE @s sysname;")]
    public void A_type_named_without_its_schema_that_the_server_creates_changes_nothing(string declares) =>
        Assert.Equal(
            "SQL Server refuses to create the procedure shop.p: no table in scope has the column missing (error 207).",
            Said("CREATE TYPE shop.code FROM int NOT NULL;", $"CREATE PROCEDURE shop.p AS BEGIN {declares} SELECT id FROM shop.orders WHERE missing = 1; END;"));

    [Theory]
    // It is the type of the module's schema, not dbo's.
    [InlineData("CREATE TYPE shop.code FROM int NOT NULL;\nGO\nCREATE TYPE dbo.code FROM varchar(9000);", ".")]
    [InlineData("CREATE TYPE dbo.code FROM int NOT NULL;\nGO\nCREATE TYPE shop.code FROM varchar(9000);", ", or, if it meets code, which SQL Server may not have created, first and can't find it, for that.")]
    public void A_type_named_without_its_schema_is_the_one_of_the_modules_schema(string types, string ends) =>
        Assert.Equal(
            $"SQL Server refuses to create the procedure shop.p: no table in scope has the column missing (error 207){ends}",
            Said($"CREATE SCHEMA shop;\nGO\n{types}", "CREATE PROCEDURE shop.p AS BEGIN DECLARE @c code; SELECT id FROM shop.orders WHERE missing = 1; END;"));

    [Fact]
    public void A_query_file_that_names_a_type_the_server_refuses_without_its_schema_is_refused_for_the_column_or_for_that() =>
        Assert.Equal(
            "SQL Server refuses the file queries/q.sql before any of it runs: no table in scope has the column missing (error 207), or, if it meets wide, which SQL Server may not have created, first and can't find it, for that.",
            Assert.Single(Warnings(InferQuery.Inferred(
                FileTables + "\nGO\nCREATE TYPE dbo.wide FROM varchar(9000);", "DECLARE @w wide; SELECT order_id FROM shop.orders WHERE missing = 1;"))).Message);

    // ---- several in doubt ------------------------------------------------------------------------------------------------

    /// <summary>A sound table and table type of a form that isn't on the list of those surely created, beside the refused ones.</summary>
    private const string Doubtful = "CREATE TABLE shop.odd (id int NOT NULL, v varchar(9) NOT NULL CHECK (SOUNDEX(v) = 'x'));\nGO\nCREATE TYPE shop.odds AS TABLE (id int NOT NULL, v varchar(9) NOT NULL CHECK (SOUNDEX(v) = 'x'));\nGO\n" + TwoKeys + "\nGO\n" + RefusedTypes;

    private const string OddAndTwice = "SELECT o.id FROM shop.odd AS a JOIN shop.twice AS b ON b.id = a.id JOIN shop.orders AS o ON o.missing = a.id";

    // The first in doubt may be sound and a later one what the server refused, so each is named (observed:
    // Any_of_several_names_the_server_did_not_create_may_decide).
    [Theory]
    [InlineData(OddAndTwice + ";", "shop.odd or shop.twice, which SQL Server may not have created,")]
    [InlineData("SELECT o.id FROM shop.odd AS a JOIN shop.odd AS c ON c.id = a.id JOIN shop.twice AS b ON b.id = a.id JOIN shop.orders AS o ON o.missing = a.id;", "shop.odd or shop.twice, which SQL Server may not have created,")]
    [InlineData("SELECT o.id FROM shop.odd AS a JOIN shop.nowhere AS n ON n.id = a.id JOIN shop.twice AS b ON b.id = a.id JOIN shop.orders AS o ON o.missing = a.id;", "shop.odd or shop.twice, which SQL Server may not have created, or shop.nowhere, which the project doesn't define,")]
    [InlineData("BEGIN CREATE TABLE #t (n int); SELECT o.id FROM #t AS t JOIN shop.order_lines AS l ON l.id = t.n JOIN shop.odd AS a ON a.id = t.n JOIN shop.orders AS o ON o.missing = a.id; END;", "the temporary table #t or the synonym shop.order_lines or shop.odd, which SQL Server may not have created,")]
    public void A_statement_names_every_object_that_may_not_be_there(string body, string names) =>
        Assert.Equal(HedgedFor(names), Said(Doubtful, $"CREATE PROCEDURE shop.p AS {body}"));

    [Theory]
    [InlineData("view shop.v", "shop.odd or shop.twice", "CREATE VIEW shop.v AS " + OddAndTwice + ";\nGO\nCREATE PROCEDURE shop.p AS SELECT id FROM shop.v;")]
    [InlineData("procedure shop.p", "shop.odds or shop.wide", "CREATE PROCEDURE shop.p @a shop.odds READONLY, @b shop.wide AS SELECT o.id FROM shop.orders AS o WHERE o.missing = 1;")]
    [InlineData("procedure shop.p", "shop.odds or wide", "CREATE PROCEDURE shop.p @a shop.odds READONLY AS BEGIN DECLARE @b wide; SELECT o.id FROM shop.orders AS o WHERE o.missing = 1; END;")]
    [InlineData("procedure shop.p", "shop.odds, shop.pairs or shop.wide", "CREATE PROCEDURE shop.p AS BEGIN DECLARE @a shop.odds; DECLARE @b shop.pairs; DECLARE @c shop.wide; SELECT o.id FROM shop.orders AS o WHERE o.missing = 1; END;")]
    // An inline function waits for nothing, so its types and the objects of its query are named together.
    [InlineData("function shop.f", "shop.odds or shop.twice", "CREATE FUNCTION shop.f (@a shop.odds READONLY) RETURNS TABLE AS RETURN SELECT o.id FROM shop.twice AS b JOIN shop.orders AS o ON o.missing = b.id;\nGO\nCREATE PROCEDURE shop.p @a shop.odds READONLY AS SELECT id FROM shop.f(@a);")]
    public void A_module_refused_whatever_waits_names_every_type_and_object_that_may_not_be_there(string named, string names, string module) =>
        Assert.Equal(
            $"SQL Server refuses to create the {named}: the table shop.orders has no column missing (error 207), or, if it meets {names}, which SQL Server may not have created, first and can't find it, for that.",
            Said(Doubtful, module));

    [Fact]
    public void A_query_file_over_a_refused_table_may_wait_until_the_statement_runs()
    {
        var run = InferQuery.Inferred(
            InferQuery.Shop + "\nGO\nCREATE TABLE dbo.twice (id int NOT NULL PRIMARY KEY, n int NOT NULL, PRIMARY KEY (n));",
            "SELECT id FROM dbo.twice WHERE missing = 1;");
        Assert.Equal(
            "SQL Server refuses the file queries/q.sql: no table in scope has the column missing (error 207). It does so before any of it runs, or, if it meets dbo.twice, which SQL Server may not have created, first in the statement and can't find it, only when the statement runs.",
            Assert.Single(Warnings(run)).Message);
    }
}

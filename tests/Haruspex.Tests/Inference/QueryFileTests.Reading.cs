using Haruspex.Diagnostics;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Inference;

/// <summary>Reading a query file: one batch, and declaration comments that each name a parameter the file uses, once.</summary>
public partial class QueryFileTests
{
    private static IReadOnlyList<string> Refused(string text) =>
        [.. Assert.IsType<Failed<SqlServer.Model.QueryFile>>(QueryFileReader.Parse(text, "q.sql")).Diagnostics.Select(d => d.ToString())];

    [Fact]
    public void A_file_split_by_go_is_refused_since_a_query_runs_as_one_batch() =>
        Assert.Equal(
            ["q.sql:1:1: error HAR1014: q.sql isn't one batch: GO splits it into 2 batches; GO is no part of SQL, but a client's separator, and a query file is run as one batch."],
            Refused("SELECT 1 AS one;\nGO\nSELECT 2 AS two;\n"));

    [Theory]
    [InlineData("SELECT 1 AS one;\nGO\n", "SELECT 1 AS one;\n")]
    [InlineData("SELECT 1 AS one;\nGO", "SELECT 1 AS one;\n")]
    [InlineData("SELECT 1 AS one;\n  go -- the end\n\n/* and\nmore */\n", "SELECT 1 AS one;\n  ")]
    [InlineData("SELECT 1 AS one; -- kept\nGO\nGO\n-- not\nGO 1\n", "SELECT 1 AS one; -- kept\n")]
    [InlineData("SELECT 1 AS one;\nGO;\n", "SELECT 1 AS one;\n")]
    [InlineData("SELECT o.qty FROM shop.orders\nGO\n", "SELECT o.qty FROM shop.orders\n")]
    [InlineData("GO\nSELECT 1 AS one;\n", "  \nSELECT 1 AS one;\n")]
    [InlineData("-- a note\nGO 1 -- why\nGO\nSELECT 1 AS one;\nGO\n", "-- a note\n     -- why\n  \nSELECT 1 AS one;\n")]
    // No separator to sqlcmd, but the parser takes it for one, and what is typed is what is sent.
    [InlineData("GO shop.touch\n", "   shop.touch\n")]
    [InlineData("SELECT 'a\nGO\n' AS one; /*\nGO\n*/", "SELECT 'a\nGO\n' AS one; /*\nGO\n*/")]
    public void A_separator_around_the_one_batch_is_left_out_of_what_is_sent(string text, string sent)
    {
        var file = QueryFileReader.Parse(text, "q.sql").Expected();
        Assert.Equal(sent, file.Text);
        // A position in what is sent is the file's.
        var first = file.Statements.Statements[0];
        var at = first.StartOffset..(first.StartOffset + first.FragmentLength);
        Assert.Equal(text[at], sent[at]);
    }

    [Fact]
    public void A_declaration_after_the_last_separator_is_still_read() =>
        Assert.Equal(["@id"], QueryFileReader.Parse("SELECT @id AS id;\nGO\n-- @param @id int\n", "q.sql").Expected().Declared.Select(p => p.Name));

    [Theory]
    [InlineData("SELECT 1 AS one;\nGO 2\n", 2)]
    [InlineData("SELECT 1 AS one;\nGO\nGO 5 -- times\n", 3)]
    public void A_file_whose_go_has_a_count_is_refused_since_a_query_runs_once(string text, int line) =>
        Assert.Equal(
            [$"q.sql:{line}:1: error HAR1014: q.sql isn't one batch: this GO has a count, which runs the batch several times; GO is no part of SQL, but a client's separator, and a query file is run once."],
            Refused(text));

    [Fact]
    public void A_count_of_none_is_refused_by_the_parser() => Assert.StartsWith("q.sql:2:4: error HAR1001:", Assert.Single(Refused("SELECT 1 AS one;\nGO 0\n")), StringComparison.Ordinal);

    [Fact]
    public void A_file_with_no_statement_is_refused() =>
        Assert.Equal(["q.sql:1:1: error HAR1014: q.sql isn't one batch: it holds no statement, so it runs nothing."], Refused("-- nothing yet\n"));

    [Fact]
    public void A_file_that_does_not_parse_is_refused_where_the_parser_stops() =>
        Assert.StartsWith("q.sql:1:8: error HAR1001:", Assert.Single(Refused("SELECT FROM;")), StringComparison.Ordinal);

    [Theory]
    [InlineData("-- @param @id", "-- @param @id: a declaration is written -- @param @name type, such as -- @param @order_id int.")]
    [InlineData("-- @param @id integer please", "-- @param @id integer please: \"integer please\" doesn't read as a type of @id; write it as DECLARE would.")]
    [InlineData("-- @param @id int = 1", "-- @param @id int = 1: \"int = 1\" doesn't read as a type of @id; write it as DECLARE would.")]
    [InlineData("-- @param @@id int", "-- @param @@id int: \"int\" doesn't read as a type of @@id; write it as DECLARE would.")]
    [InlineData("-- @param @other int", "-- @param @other int: the file doesn't use @other, so it isn't a parameter; check its spelling.")]
    [InlineData("-- @param @limit int", "-- @param @limit int: the file declares @limit itself, with DECLARE, so it is a variable of the batch, not a parameter.")]
    public void A_declaration_that_can_not_be_taken_is_refused_saying_why(string comment, string why) =>
        Assert.Equal(
            [$"q.sql:1:1: error HAR1015: {why}"],
            Refused(comment + "\nDECLARE @limit int = 1; SELECT TOP (@limit) 1 AS one WHERE @id = 1;\n"));

    [Fact]
    public void A_parameter_declared_twice_is_refused_at_the_second() =>
        Assert.Equal(
            ["q.sql:2:1: error HAR1015: -- @param @ID bigint: @ID is declared already; declare a parameter once."],
            Refused("-- @param @id int\n-- @param @ID bigint\nSELECT @id AS id;\n"));

    [Fact]
    public void A_variable_used_before_its_declare_is_refused_as_the_server_refuses_it() =>
        Assert.Equal(
            ["q.sql:1:8: error HAR1016: @x is used before the DECLARE of it, which SQL Server refuses (error 137); declare it first, or rename one of them."],
            Refused("SELECT @x AS v; DECLARE @x int = 1; SELECT @x AS w;\n"));

    [Theory]
    [InlineData("SELECT 1 AS one;\nRETURN 5;\n", 2)]
    [InlineData("IF 1 = 0 BEGIN\n  RETURN NULL;\nEND\nSELECT 1 AS one;\n", 2)]
    public void A_return_with_a_value_is_refused_since_the_server_refuses_it_in_such_a_batch(string text, int line) =>
        Assert.Equal(
            [$"q.sql:{line}:{(line == 2 && text.StartsWith("IF", StringComparison.Ordinal) ? 3 : 1)}: error HAR1017: a batch run through sp_executesql may RETURN, but SQL Server refuses RETURN with a value there (error 178), so every call would fail; write RETURN alone."],
            Refused(text));

    [Theory]
    [InlineData("CREATE VIEW shop.recent AS SELECT 1 AS one;", "CREATE VIEW", 1, 1)]
    [InlineData("CREATE OR ALTER VIEW shop.recent AS SELECT 1 AS one;", "CREATE OR ALTER VIEW", 1, 1)]
    [InlineData("ALTER VIEW shop.recent AS SELECT 1 AS one;", "ALTER VIEW", 1, 1)]
    [InlineData("CREATE PROC shop.p AS SELECT 1 AS one;", "CREATE PROC", 1, 1)]
    [InlineData("-- the order's lines\ncreate procedure shop.p AS SELECT 1 AS one;", "CREATE PROCEDURE", 2, 1)]
    [InlineData("CREATE OR ALTER PROCEDURE shop.p AS SELECT 1 AS one;", "CREATE OR ALTER PROCEDURE", 1, 1)]
    [InlineData("CREATE FUNCTION shop.f() RETURNS TABLE AS RETURN SELECT 1 AS one;", "CREATE FUNCTION", 1, 1)]
    [InlineData("CREATE TRIGGER shop.t ON shop.customers AFTER INSERT AS SELECT 1 AS one;", "CREATE TRIGGER", 1, 1)]
    [InlineData("CREATE TRIGGER t ON DATABASE FOR CREATE_TABLE AS SELECT 1 AS one;", "CREATE TRIGGER", 1, 1)]
    [InlineData("/* a schema */ CREATE SCHEMA archive;", "CREATE SCHEMA", 1, 16)]
    [InlineData("CREATE DEFAULT shop.zero AS 0;", "CREATE DEFAULT", 1, 1)]
    [InlineData("CREATE RULE shop.positive AS @x > 0;", "CREATE RULE", 1, 1)]
    public void A_file_that_begins_with_a_statement_that_must_start_a_batch_is_refused_with_what_to_do(string text, string starts, int line, int column) =>
        // Its function sends it after SET ANSI_NULLS ON and SET QUOTED_IDENTIFIER ON, after which the server refuses each of these
        // (A_statement_that_must_start_a_batch_is_refused_after_the_options, error 111). Such a file used to be read, and its function ran.
        Assert.Equal(
            [$"q.sql:{line}:{column}: error HAR1027: q.sql begins with {starts}, which SQL Server runs only as the first statement of a batch (error 111), but a query file's function sends the file after SET ANSI_NULLS ON and SET QUOTED_IDENTIFIER ON, so every call would fail. Move the definition into the project, or run it some other way than as a query file."],
            Refused(text));

    [Theory]
    [InlineData("CREATE TABLE #recent (id int NOT NULL); SELECT r.id FROM #recent AS r;")]
    [InlineData("CREATE TYPE shop.code FROM char(4); SELECT 1 AS one;")]
    [InlineData("CREATE SYNONYM shop.clients FOR shop.customers; SELECT 1 AS one;")]
    public void A_file_that_begins_with_a_definition_the_server_runs_anywhere_in_a_batch_is_read(string text) =>
        // Observed by hand: after the two SET statements each of these runs.
        Assert.IsType<Succeeded<SqlServer.Model.QueryFile>>(QueryFileReader.Parse(text, "q.sql"));

    [Fact]
    public void A_bare_return_is_read() =>
        Assert.Equal(["@id int"], InferQuery.Infer(Shop, "SELECT 1 AS one FROM shop.customers AS c WHERE c.customer_id = @id; RETURN;").Parameters());

    [Fact]
    public void A_comment_that_only_mentions_a_parameter_is_not_a_declaration() =>
        Assert.Equal(
            ["@id int"],
            InferQuery.Infer(Shop, "-- @parameters, and @param in a sentence\nSELECT 1 AS one FROM shop.customers AS c WHERE c.customer_id = @id; -- @id: the customer\n").Parameters());

    [Fact]
    public void A_name_passed_to_a_procedure_is_the_callee_s_not_a_parameter_of_the_file() =>
        Assert.Equal(["@w nvarchar(20)"], Parameters("EXEC shop.touch @customer_id = 1, @why = @w;"));

    /// <summary>The characters .NET's <c>ReplaceLineEndings</c> also takes for a line's end, which neither the parser nor SQL Server does.</summary>
    private const string NotLineEnds = "\f\u2028\u2029\u0085";

    [Fact]
    public void A_query_file_s_text_is_kept_as_written_but_for_cr_and_crlf_which_become_lf()
    {
        // The reader once turned each into LF with ReplaceLineEndings, so the function sent another literal than the file's. SQL Server
        // keeps each in a literal and ends neither a comment nor a line at one (QueryTextObservationTests).
        using var dir = new TempDirectory();
        var path = dir.File("q.sql", $"-- a{NotLineEnds}b\r\nSELECT N'c{NotLineEnds}d' AS label;\rSELECT 1 AS one;\n");

        var file = QueryFileReader.Read(path, "q.sql").Expected();

        Assert.Equal($"-- a{NotLineEnds}b\nSELECT N'c{NotLineEnds}d' AS label;\nSELECT 1 AS one;\n", file.Text);
    }

    [Fact]
    public void A_parse_error_after_a_character_that_ends_no_line_is_reported_on_the_line_an_editor_shows()
    {
        using var dir = new TempDirectory();
        var path = dir.File("q.sql", $"-- a{NotLineEnds}b\nSELECT N'{NotLineEnds}' AS label;\nSELECT FROM;\n");

        var refused = Assert.IsType<Failed<SqlServer.Model.QueryFile>>(QueryFileReader.Read(path, "q.sql"));

        Assert.StartsWith("q.sql:3:8: error HAR1001:", Assert.Single(refused.Diagnostics).ToString(), StringComparison.Ordinal);
    }
}

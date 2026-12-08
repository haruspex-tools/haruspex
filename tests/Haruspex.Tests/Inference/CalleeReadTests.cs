using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A JSON parameter passed whole to a procedure or function of the project takes what the callee reads of it (6n-b): the keys and
/// kinds it keeps, and, only where the call and the callee's read are both certain to run, what it fails on. What stays a string,
/// and why. Each rule rests on an observation in <c>CalleeReadObservationTests</c>. Why: decision 0181, as 6n-b amended it.
/// </summary>
public class CalleeReadTests
{
    /// <summary>The callee of most cases: <c>dbo.place_lines</c>, whose rows require <c>sku</c> and read <c>qty</c>.</summary>
    private const string PlaceLines = """
        CREATE PROCEDURE dbo.place_lines @lines nvarchar(max) AS
        SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty');
        """;

    /// <summary><c>dbo.p</c> of the parameters <c>@p</c> and <c>@f</c>, whose body is <paramref name="body"/>, beside <paramref name="others"/>.</summary>
    private static IrDocument Infer(string body, params string[] others) => InferWith(body, "@p nvarchar(max), @f bit", others);

    private static IrDocument InferWith(string body, string parameters, params string[] others) =>
        InferProcedure.Infer("dbo.p", [.. others.Select((sql, i) => ($"other{i}.sql", sql)), ("p.sql", $"CREATE PROCEDURE dbo.p {parameters} AS\n{body}")]);

    private static IrParameter Parameter(IrDocument document, string name = "@p") =>
        document.Objects.Single(o => o.Id == "dbo.p").Parameters.Single(p => p.Name == name);

    /// <summary>The object a parameter's content is, or holds as its first variant, or holds as its array's items.</summary>
    private static IrObjectType Root(IrDocument document, string name = "@p") => Parameter(document, name).InferredContent switch
    {
        IrRef reference => document.Types[reference.Name],
        IrUnion { Variants: [IrRef reference, ..] } => document.Types[reference.Name],
        IrArray { Items: IrRef reference } => document.Types[reference.Name],
        var other => throw new InvalidOperationException($"Not an object: {other}"),
    };

    private static IrPresence Presence(IrDocument document, string key) => Root(document).Fields.Single(f => f.Name == key).Presence;

    private static IrContentNotInferred Why(IrDocument document)
    {
        var parameter = Parameter(document);
        Assert.Null(parameter.InferredContent);
        return Assert.IsType<IrContentNotInferred>(parameter.ContentNotInferred);
    }

    // ---- what a caller takes ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("EXEC dbo.place_lines @lines = @p;")]
    [InlineData("EXEC dbo.place_lines @p;")]
    [InlineData("EXEC dbo.place_lines @LINES = @p;")]
    [InlineData("DECLARE @rc int; EXEC @rc = dbo.place_lines @lines = @p;")]
    [InlineData("DECLARE @t TABLE (sku varchar(20), qty int); INSERT @t EXEC dbo.place_lines @lines = @p;")]
    [InlineData("EXEC dbo.middle @lines = @p;")]
    public void A_parameter_passed_whole_takes_the_callee_s_reads_and_a_strict_key_both_run_is_required(string body)
    {
        var document = Infer(body, PlaceLines, "CREATE PROCEDURE dbo.middle @lines nvarchar(max) AS EXEC dbo.place_lines @lines = @lines;");

        Assert.Equal(["sku", "qty"], Root(document).Fields.Select(f => f.Name));
        Assert.False(Root(document).Open);
        Assert.Equal(IrPresence.Always, Presence(document, "sku"));
        Assert.Equal(IrPresence.Optional, Presence(document, "qty"));
        Assert.Null(Parameter(document).ContentNotInferred);
    }

    /// <summary>Condition 1: each link of the chain must be certain to run, or the key stays optional.</summary>
    [Theory]
    [InlineData("IF @f = 1 EXEC dbo.place_lines @lines = @p;")]
    [InlineData("WHILE @f = 1 BEGIN EXEC dbo.place_lines @lines = @p; BREAK; END")]
    [InlineData("BEGIN TRY EXEC dbo.place_lines @lines = @p; END TRY BEGIN CATCH SELECT 1 AS caught; END CATCH")]
    [InlineData("SET ROWCOUNT 1; EXEC dbo.place_lines @lines = @p;")]
    [InlineData("IF @f = 1 RETURN; EXEC dbo.place_lines @lines = @p;")]
    [InlineData("EXEC dbo.branchy @lines = @p, @f = @f;")]
    [InlineData("EXEC dbo.middle_if @lines = @p, @f = @f;")]
    public void A_strict_key_of_a_callee_is_optional_where_any_link_may_not_run(string body)
    {
        var document = Infer(
            body,
            PlaceLines,
            "CREATE PROCEDURE dbo.branchy @lines nvarchar(max), @f bit AS IF @f = 1 SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');",
            "CREATE PROCEDURE dbo.middle_if @lines nvarchar(max), @f bit AS IF @f = 1 EXEC dbo.place_lines @lines = @lines;");

        Assert.Equal(IrPresence.Optional, Presence(document, "sku"));
    }

    [Fact]
    public void The_caller_s_own_reads_and_the_callee_s_merge_and_the_object_is_closed()
    {
        var document = Infer("DECLARE @mode nvarchar(10) = JSON_VALUE(@p, '$.mode'); SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) '$.sku', note nvarchar(50) '$.note'); EXEC dbo.place_lines @lines = @p;", PlaceLines);

        Assert.Equal(["mode", "sku", "note", "qty"], Root(document).Fields.Select(f => f.Name));
        Assert.False(Root(document).Open);
        Assert.Equal(IrPresence.Always, Presence(document, "sku"));
    }

    [Fact]
    public void A_callee_that_keeps_the_value_whole_leaves_the_caller_s_object_open()
    {
        var document = Infer(
            "SELECT JSON_VALUE(@p, '$.mode') AS mode; EXEC dbo.keeps @doc = @p;",
            "CREATE PROCEDURE dbo.keeps @doc nvarchar(max) AS SELECT JSON_QUERY(@doc) AS whole;");

        Assert.True(Root(document).Open);
    }

    [Fact]
    public void A_callee_that_never_uses_the_value_loses_it()
    {
        var document = Infer("SELECT JSON_VALUE(@p, '$.mode') AS mode; EXEC dbo.ignores @doc = @p;", "CREATE PROCEDURE dbo.ignores @doc nvarchar(max) AS SELECT 1 AS one;");

        Assert.Equal(["mode"], Root(document).Fields.Select(f => f.Name));
        Assert.False(Root(document).Open);
    }

    [Theory]
    [InlineData("@p varchar(max), @f bit", "nvarchar(max)")]
    [InlineData("@p nvarchar(max), @f bit", "json")]
    [InlineData("@p nvarchar(max), @f bit", "nvarchar(4000)")]
    [InlineData("@p varchar(max), @f bit", "varchar(100)")]
    public void A_callee_whose_type_keeps_the_text_is_taken(string parameters, string callee)
    {
        var document = InferWith(
            "EXEC dbo.typed @lines = @p;",
            parameters,
            $"CREATE PROCEDURE dbo.typed @lines {callee} AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');");

        Assert.Equal(IrPresence.Always, Presence(document, "sku"));
    }

    [Fact]
    public void A_self_call_with_the_same_parameter_adds_nothing()
    {
        var document = Infer("SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku'); IF @f = 1 EXEC dbo.p @p = @p, @f = 0;");

        Assert.Equal(IrPresence.Always, Presence(document, "sku"));
        Assert.Null(Parameter(document).ContentNotInferred);
    }

    [Fact]
    public void A_self_call_that_swaps_parameters_is_a_cycle()
    {
        var stop = Why(InferWith("SELECT JSON_VALUE(@p, '$.a') AS a, JSON_VALUE(@q, '$.b') AS b; IF @f = 1 EXEC dbo.p @p = @q, @q = @p, @f = 0;", "@p nvarchar(max), @q nvarchar(max), @f bit"));

        Assert.Equal(IrNotInferredBecause.Callee, stop.Because);
        Assert.Contains("calls back to dbo.p", stop.Detail, StringComparison.Ordinal);
    }

    // ---- functions ------------------------------------------------------------------------------------------------------

    private const string Functions = """
        CREATE FUNCTION dbo.line_count (@lines nvarchar(max)) RETURNS int AS
        BEGIN RETURN (SELECT COUNT(*) FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku')); END
        GO
        CREATE FUNCTION dbo.sku_of (@line nvarchar(max)) RETURNS varchar(20) AS BEGIN RETURN JSON_VALUE(@line, 'strict $.sku'); END
        GO
        CREATE FUNCTION dbo.sku_if (@line nvarchar(max), @g bit) RETURNS varchar(20) AS
        BEGIN IF @g = 1 RETURN JSON_VALUE(@line, 'strict $.sku'); RETURN NULL; END
        GO
        CREATE FUNCTION dbo.sku_after_if (@line nvarchar(max), @g bit) RETURNS varchar(20) AS
        BEGIN IF @g = 1 SET @g = 0; RETURN JSON_VALUE(@line, 'strict $.sku'); END
        GO
        CREATE FUNCTION dbo.unused (@line nvarchar(max)) RETURNS int AS
        BEGIN DECLARE @s varchar(20) = JSON_VALUE(@line, 'strict $.sku'); RETURN 1; END
        GO
        CREATE FUNCTION dbo.lines_of (@lines nvarchar(max)) RETURNS TABLE AS
        RETURN SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku')
        GO
        CREATE FUNCTION dbo.lines_where (@lines nvarchar(max)) RETURNS TABLE AS
        RETURN SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', q int '$.q') WHERE q = 1
        GO
        CREATE FUNCTION dbo.value_of (@line nvarchar(max)) RETURNS TABLE AS RETURN SELECT JSON_VALUE(@line, 'strict $.sku') AS sku
        GO
        CREATE FUNCTION dbo.lines_ms (@lines nvarchar(max)) RETURNS @t TABLE (sku varchar(20)) AS
        BEGIN INSERT @t SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku'); RETURN; END
        GO
        CREATE FUNCTION dbo.outer_count (@o nvarchar(max)) RETURNS int AS BEGIN RETURN dbo.line_count(@o); END
        GO
        CREATE FUNCTION dbo.count_having (@lines nvarchar(max), @g bit) RETURNS int AS
        BEGIN RETURN (SELECT COUNT(*) FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku') HAVING @g = 1); END
        GO
        CREATE FUNCTION dbo.lines_having (@lines nvarchar(max), @g bit) RETURNS TABLE AS
        RETURN SELECT COUNT(*) AS n FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku') HAVING @g = 1
        """;

    [Theory]
    [InlineData("DECLARE @n int; SET @n = dbo.line_count(@p);")]
    [InlineData("DECLARE @n int = dbo.line_count(@p);")]
    [InlineData("SELECT dbo.line_count(@p) AS n;")]
    [InlineData("DECLARE @n int; SET @n = dbo.outer_count(@p);")]
    [InlineData("DECLARE @s varchar(20) = dbo.sku_of(@p);")]
    [InlineData("SELECT * FROM dbo.lines_of(@p);")]
    [InlineData("INSERT dbo.stock (sku) SELECT sku FROM dbo.lines_of(@p);")]
    [InlineData("SELECT * FROM dbo.lines_ms(@p);")]
    public void A_function_s_strict_read_is_required_where_its_value_is_needed_and_it_reads_certainly(string body) =>
        Assert.Equal(IrPresence.Always, Presence(Infer(body, "CREATE TABLE dbo.stock (sku varchar(20));\nGO\n" + Functions), "sku"));

    /// <summary>Conditions 2 to 4: a call whose value may not be needed, or a read inside the function that may be skipped.</summary>
    [Theory]
    [InlineData("SELECT dbo.line_count(@p) AS n FROM dbo.stock;")]
    [InlineData("SELECT CASE WHEN @f = 1 THEN dbo.line_count(@p) END AS n;")]
    [InlineData("DECLARE @n int; SET @n = 1 + dbo.line_count(@p);")]
    [InlineData("DECLARE @s varchar(20) = dbo.sku_if(@p, @f);")]
    [InlineData("DECLARE @s varchar(20) = dbo.sku_after_if(@p, @f);")]
    [InlineData("DECLARE @n int = dbo.unused(@p);")]
    [InlineData("SELECT * FROM dbo.lines_where(@p);")]
    [InlineData("SELECT * FROM dbo.value_of(@p);")]
    [InlineData("SELECT * FROM dbo.lines_of(@p) WHERE sku = 'x';")]
    [InlineData("SELECT TOP (1) * FROM dbo.lines_of(@p);")]
    [InlineData("SELECT l.sku FROM dbo.stock AS s CROSS JOIN dbo.lines_of(@p) AS l;")]
    [InlineData("SELECT * FROM dbo.lines_ms(@p) WHERE 1 = 0;")]
    [InlineData("IF @f = 1 SELECT * FROM dbo.lines_ms(@p);")]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.lines_of(@p) HAVING @f = 1;")]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.lines_ms(@p) HAVING 1 = 0;")]
    [InlineData("SELECT * FROM dbo.lines_having(@p, @f);")]
    [InlineData("DECLARE @n int = dbo.count_having(@p, @f);")]
    [InlineData("SELECT dbo.line_count(@p) AS n HAVING @f = 1;")]
    [InlineData("DECLARE @n int; SELECT @n = dbo.line_count(@p) HAVING @f = 1;")]
    public void A_function_s_strict_read_that_may_be_skipped_requires_nothing(string body) =>
        Assert.Equal(IrPresence.Optional, Presence(Infer(body, "CREATE TABLE dbo.stock (sku varchar(20));\nGO\n" + Functions), "sku"));

    /// <summary>
    /// A value built from the parameter is not the parameter: a function given one reads other text, so its reads say nothing of
    /// what the caller may send, and the parameter stays a string, with a note where the body reads it as JSON too. (<c>EXEC</c> takes only a variable or a constant.)
    /// </summary>
    [Theory]
    [InlineData("DECLARE @n int = dbo.line_count(REPLACE(@p, N'\"code\"', N'\"sku\"'));")]
    [InlineData("DECLARE @n int; SET @n = dbo.line_count(@p + N'');")]
    [InlineData("SELECT * FROM dbo.lines_of(REPLACE(@p, N'\"code\"', N'\"sku\"'));")]
    [InlineData("SELECT * FROM dbo.lines_ms(CONCAT(@p, N''));")]
    public void A_function_given_a_value_built_from_the_parameter_leaves_it_a_string(string body) =>
        Assert.Equal(IrNotInferredBecause.OtherUse, Why(Infer("SELECT JSON_VALUE(@p, '$.a') AS a;\n" + body, Functions)).Because);

    // ---- what stays a string --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("EXEC dbo.not_there @lines = @p;", "not a procedure of the project")]
    [InlineData("EXEC other_db.dbo.place_lines @lines = @p;", "another database")]
    [InlineData("EXEC sys.sp_executesql N'SELECT 1', N'@d nvarchar(max)', @d = @p;", "dynamic SQL")]
    [InlineData("EXEC dbo.place_lines @lines = @p OUTPUT;", "passed as OUTPUT")]
    [InlineData("EXEC dbo.changes @lines = @p;", "an OUTPUT parameter")]
    [InlineData("EXEC dbo.narrow @lines = @p;", "replaces each character outside it")]
    [InlineData("EXEC dbo.stores @lines = @p;", "dbo.stores's @lines, whose JSON isn't inferred: @lines is used here other than by a JSON read")]
    [InlineData("EXEC dbo.ping @lines = @p;", "calls back to dbo.p")]
    [InlineData("DECLARE @n int; SET @n = dbo.missing_fn(@p);", "isn't a scalar function of the project")]
    public void A_callee_whose_json_can_t_be_taken_leaves_a_string_that_names_it(string call, string why)
    {
        var document = Infer(
            $"SELECT JSON_VALUE(@p, '$.mode') AS mode; {call}",
            PlaceLines,
            "CREATE PROCEDURE dbo.changes @lines nvarchar(max) OUTPUT AS SELECT JSON_VALUE(@lines, '$.a') AS a;",
            "CREATE PROCEDURE dbo.narrow @lines varchar(max) AS SELECT JSON_VALUE(@lines, '$.a') AS a;",
            "CREATE TABLE dbo.docs (doc nvarchar(max));\nGO\nCREATE PROCEDURE dbo.stores @lines nvarchar(max) AS SELECT JSON_VALUE(@lines, '$.a') AS a; INSERT dbo.docs (doc) VALUES (@lines);",
            "CREATE PROCEDURE dbo.ping @lines nvarchar(max) AS EXEC dbo.pong @lines = @lines;",
            "CREATE PROCEDURE dbo.pong @lines nvarchar(max) AS EXEC dbo.p @p = @lines, @f = 0;");

        var stop = Why(document);
        Assert.Equal(IrNotInferredBecause.Callee, stop.Because);
        Assert.Contains(why, stop.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_json_parameter_passed_to_a_string_one_fails_every_call_and_stays_a_string() =>
        Assert.Contains("257", Why(InferWith(
            "SELECT JSON_VALUE(@p, '$.mode') AS mode; EXEC dbo.place_lines @lines = @p;",
            "@p json, @f bit",
            PlaceLines)).Detail, StringComparison.Ordinal);

    [Fact]
    public void A_caller_that_only_passes_it_to_a_callee_whose_json_is_not_inferred_says_so_where_the_callee_reads_it_as_json()
    {
        var stop = Why(Infer("EXEC dbo.narrow @lines = @p;", "CREATE PROCEDURE dbo.narrow @lines varchar(max) AS SELECT JSON_VALUE(@lines, '$.a') AS a;"));

        Assert.Equal(IrNotInferredBecause.Callee, stop.Because);
        Assert.Equal("p.sql:2:26", stop.At);
    }

    [Fact]
    public void A_caller_that_only_passes_it_to_a_procedure_reading_no_json_says_nothing()
    {
        var parameter = Parameter(Infer("EXEC dbo.stores @lines = @p;", "CREATE TABLE dbo.docs (doc nvarchar(max));\nGO\nCREATE PROCEDURE dbo.stores @lines nvarchar(max) AS INSERT dbo.docs (doc) VALUES (@lines);"));

        Assert.Null(parameter.InferredContent);
        Assert.Null(parameter.ContentNotInferred);
    }
}

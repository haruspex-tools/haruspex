using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A <c>vector(n)</c> column of <c>OPENJSON … WITH</c> over a value of the type <c>json</c>, which SQL Server may give an empty
/// array or one of another length (decision 0184), and every place its value goes: none is claimed to hold n numbers. A place whose
/// value was checked, as text, <c>json</c> converted, NULL and a stored column's are, keeps the claim.
/// </summary>
public class VectorFromJsonTests
{
    private const string Read = "OPENJSON(@p) WITH (x vector(2) '$.x')";

    private const string Module = """
        CREATE TABLE shop.product (product_id int NOT NULL PRIMARY KEY, place vector(2) NOT NULL, note nvarchar(max) NULL);
        GO
        CREATE TABLE shop.note (kept json NULL, body nvarchar(max) NULL, parsed AS CAST(body AS json));
        GO
        CREATE TABLE shop.spot (id int NOT NULL PRIMARY KEY, v vector(2) NULL, w vector(2) NULL DEFAULT ('[1,2]'), again AS v);
        GO
        CREATE TABLE shop.pin (id int NOT NULL IDENTITY PRIMARY KEY, w vector(2) NULL, v vector(2) NULL);
        GO
        CREATE TABLE shop.wide (far vector(3) NULL);
        GO
        CREATE TYPE shop.places AS TABLE (n int NOT NULL, x vector(2) NULL);
        GO
        CREATE PROCEDURE shop.echo @x vector(2) AS SELECT @x AS x;
        GO
        CREATE PROCEDURE shop.pass_on @y vector(2) AS EXEC shop.echo @x = @y;
        GO
        CREATE PROCEDURE shop.fetch_place @p json, @x vector(2) OUTPUT AS SELECT @x = x FROM OPENJSON(@p) WITH (x vector(2) '$.x');
        GO
        CREATE PROCEDURE shop.make_place @x vector(2) OUTPUT AS SET @x = '[1,2]';
        GO
        CREATE PROCEDURE shop.text_place @x nvarchar(100) OUTPUT AS SET @x = N'[1,2]';
        GO
        CREATE PROCEDURE shop.hidden_place @sql nvarchar(max), @x vector(2) OUTPUT AS EXEC (@sql);
        GO
        CREATE PROCEDURE shop.clr_text @x nvarchar(100) OUTPUT AS EXTERNAL NAME places.Reader.Text;
        GO
        CREATE PROCEDURE shop.clr_place @x vector(2) OUTPUT AS EXTERNAL NAME places.Reader.Place;
        GO
        CREATE PROCEDURE shop.again @depth int, @x vector(2) OUTPUT AS IF @depth > 0 EXEC shop.again 0, @x OUTPUT;
        GO
        CREATE PROCEDURE shop.descend @depth int, @p json, @x vector(2) AS
        BEGIN
            DECLARE @y vector(2) = (SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x'));
            IF @depth > 0 EXEC shop.descend 0, @p, @y; ELSE SELECT @x AS x;
        END;
        GO
        CREATE TYPE shop.marked AS TABLE (doc json NULL, spot geography NULL, x vector(2) NULL);
        GO
        CREATE FUNCTION shop.marks(@rows shop.marked READONLY) RETURNS TABLE AS RETURN SELECT x FROM @rows;
        GO
        CREATE PROCEDURE shop.list_marks @rows shop.marked READONLY AS SELECT x FROM @rows;
        GO
        CREATE PROCEDURE shop.pass_places @given shop.places READONLY AS EXEC shop.list_places @rows = @given;
        GO
        CREATE FUNCTION shop.called(@p json) RETURNS @r TABLE (x vector(2) NULL) AS BEGIN INSERT @r (x) VALUES ('[1,2]'); EXEC shop.echo NULL; RETURN; END;
        GO
        CREATE PROCEDURE shop.list_places @rows shop.places READONLY AS SELECT x FROM @rows;
        GO
        CREATE PROCEDURE shop.read_places @p json AS SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x');
        GO
        CREATE FUNCTION shop.places_in(@p json) RETURNS TABLE AS RETURN SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x');
        GO
        CREATE FUNCTION shop.filled(@p json) RETURNS @r TABLE (x vector(2) NULL, y vector(2) NULL) AS
        BEGIN INSERT @r (x, y) SELECT x, '[1,2]' FROM OPENJSON(@p) WITH (x vector(2) '$.x'); RETURN; END;
        GO
        CREATE FUNCTION shop.copied(@rows shop.places READONLY) RETURNS TABLE AS RETURN SELECT x FROM @rows;
        GO
        CREATE FUNCTION shop.as_text(@rows shop.places READONLY) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT x FROM @rows FOR JSON PATH); END;
        GO
        CREATE FUNCTION shop.one(@p json) RETURNS vector(2) AS BEGIN RETURN (SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x')); END;
        GO

        """;

    private static IrDocument Procedure(string body, string parameters = "@p json") =>
        InferProcedure.Infer("shop.p", ("module.sql", Module), ("p.sql", $"CREATE PROCEDURE shop.p {parameters} AS\nBEGIN\n{body}\nEND"));

    /// <summary>What the column is: <c>n</c> for JSON text of n reals, <c>unknown</c>, naming its reasons, or its type.</summary>
    private static string Typed(IrDocument doc, string name) => Field(doc, name).Type switch
    {
        IrJsonText { Content: IrArray { MinItems: { } least, MaxItems: { } most, Items: IrScalar { Sql: "real" } } } when least == most => least.ToString(System.Globalization.CultureInfo.InvariantCulture),
        IrUnknownType => "unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail).Distinct()),
        var other => other.ToString(),
    };

    private const string Unchecked =
        "unknown: This vector(2) column of OPENJSON is read from a document of the type json, from which SQL Server may give an empty array, or one of another length than 2, so what it holds is not known. "
        + "Read from the document converted to nvarchar(max), it is checked.";

    /// <summary>The column itself, and each query that passes its value on.</summary>
    [Theory]
    [InlineData("SELECT x FROM " + Read + ";")]
    [InlineData("SELECT x FROM OPENJSON(@p, '$.rows') WITH (x vector(2) 'strict $.x');")]
    [InlineData("SELECT x FROM OPENJSON(CAST(N'{\"x\":[]}' AS json)) WITH (x vector(2) '$.x');")]
    [InlineData("SELECT d.x FROM (SELECT x FROM " + Read + ") AS d;")]
    [InlineData("WITH c AS (SELECT x FROM " + Read + ") SELECT x FROM c;")]
    [InlineData("SELECT x FROM shop.places_in(@p);")]
    [InlineData("SELECT r.x FROM (SELECT @p AS p) AS d CROSS APPLY OPENJSON(d.p) WITH (x vector(2) '$.x') AS r;")]
    [InlineData("SELECT r.x FROM shop.note AS t CROSS APPLY OPENJSON(t.parsed) WITH (x vector(2) '$.x') AS r;")]
    [InlineData("SELECT r.x FROM shop.note AS t CROSS APPLY OPENJSON(t.kept) WITH (x vector(2) '$.x') AS r;")]
    [InlineData("SELECT x FROM OPENJSON(JSON_QUERY(@p, '$.a')) WITH (x vector(2) '$.x');")]
    [InlineData("SELECT x FROM OPENJSON(JSON_OBJECT('x': '[1,2]' RETURNING json)) WITH (x vector(2) '$.x');")]
    [InlineData("SELECT x FROM " + Read + " UNION ALL SELECT place FROM shop.product;")]
    [InlineData("SELECT ISNULL(x, CAST('[1,2]' AS vector(2))) AS x FROM " + Read + ";")]
    [InlineData("SELECT COALESCE(x, CAST('[1,2]' AS vector(2))) AS x FROM " + Read + ";")]
    [InlineData("SELECT CASE WHEN 1 = (SELECT COUNT(*) FROM shop.product) THEN x ELSE CAST('[1,2]' AS vector(2)) END AS x FROM " + Read + ";")]
    [InlineData("SELECT CAST(x AS vector(2)) AS x FROM " + Read + ";")]
    [InlineData("SELECT TRY_CONVERT(vector(2), x) AS x FROM " + Read + ";")]
    [InlineData("SELECT VECTOR_NORMALIZE(x, 'norm2') AS x FROM " + Read + ";")]
    public void A_vector_column_of_a_json_document_is_unknown_wherever_a_query_passes_it_on(string body) =>
        Assert.StartsWith("unknown: This vector(2) column of OPENJSON is read from a document of the type json", Typed(Procedure(body), "x"), StringComparison.Ordinal);

    /// <summary>Read from text the server checks it: exactly n numbers, or NULL (A_vector_column_takes_an_array_of_its_dimensions_or_a_string_that_holds_one).</summary>
    [Theory]
    [InlineData("SELECT x FROM OPENJSON(@t) WITH (x vector(2) '$.x');")]
    [InlineData("SELECT x FROM OPENJSON(CAST(@p AS nvarchar(max))) WITH (x vector(2) '$.x');")]
    [InlineData("SELECT x FROM OPENJSON(N'{\"x\":[1,2]}') WITH (x vector(2) '$.x');")]
    [InlineData("SELECT x FROM OPENJSON(ISNULL(N'{\"x\":[1,2]}', @p)) WITH (x vector(2) '$.x');")]
    [InlineData("DECLARE @x vector(2); SELECT @x = x FROM OPENJSON(@t) WITH (x vector(2) '$.x'); SELECT @x AS x;")]
    public void A_vector_column_of_a_text_document_holds_its_dimensions_or_null(string body)
    {
        var doc = Procedure(body, "@p json, @t nvarchar(max)");

        Assert.Equal("2", Typed(doc, "x"));
        Assert.NotEmpty(Field(doc, "x").NullableBecause);
    }

    /// <summary>A variable holds what it was given, whichever statement gave it.</summary>
    [Theory]
    [InlineData("DECLARE @x vector(2); SELECT @x = x FROM " + Read + "; SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = (SELECT x FROM " + Read + "); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2); SET @x = (SELECT x FROM " + Read + "); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = '[1,2]'; IF @p IS NOT NULL SET @x = (SELECT x FROM " + Read + "); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = (SELECT x FROM " + Read + "), @y vector(2); SET @y = @x; SELECT @y AS x;")]
    [InlineData("DECLARE @x vector(2); UPDATE p SET @x = r.x FROM shop.product AS p CROSS JOIN " + Read + " AS r; SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = (SELECT x FROM " + Read + "), @i int = 0; WHILE @i < 2 BEGIN SET @i += 1; END; SELECT @x AS x;")]
    public void A_vector_variable_given_an_unchecked_column_is_unknown(string body) => Assert.Equal(Unchecked, Typed(Procedure(body), "x"));

    /// <summary>What the server checks on the way in, and a stored column's value, are of the variable's dimensions.</summary>
    [Theory]
    [InlineData("DECLARE @x vector(2) = CAST(@p AS vector(2)); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = @p; SELECT @x AS x;")]
    [InlineData("SELECT CAST(@p AS vector(2)) AS x;")]
    [InlineData("SELECT CAST(JSON_QUERY(@p, '$.x') AS vector(2)) AS x;")]
    [InlineData("DECLARE @x vector(2) = JSON_QUERY(@p, '$.x'); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = CAST(JSON_QUERY(@p, '$.x') AS vector(2)); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = (SELECT TOP (1) place FROM shop.product); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = (SELECT TOP (1) note FROM shop.product); SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = NULL; SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2) = (SELECT x FROM " + Read + "); SET @x = '[1,2]'; SELECT @x AS x;")]
    [InlineData("DECLARE @x vector(2); UPDATE shop.product SET @x = place = '[1,2]' WHERE product_id = 1; SELECT @x AS x;")]
    public void A_vector_made_of_a_value_the_server_checks_has_its_dimensions(string body) => Assert.Equal("2", Typed(Procedure(body), "x"));

    /// <summary>A cursor reads a variable as it was when it was declared, which isn't followed.</summary>
    [Fact]
    public void A_vector_variable_a_cursor_reads_is_unknown()
    {
        var doc = Procedure("""
            DECLARE @x vector(2) = (SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x')), @y vector(2);
            DECLARE c CURSOR LOCAL FOR SELECT @x FROM shop.product;
            SET @x = '[1,2]';
            OPEN c; FETCH NEXT FROM c INTO @y; SELECT @y AS x;
            """);

        Assert.Contains("a cursor's query takes @x as it was when the cursor was declared", Typed(doc, "x"), StringComparison.Ordinal);
    }

    /// <summary>A temporary table's or table variable's column holds what any write put in it.</summary>
    [Theory]
    [InlineData("CREATE TABLE #t (n int NULL, x vector(2) NULL); INSERT #t (x) SELECT x FROM " + Read + "; SELECT x FROM #t;")]
    [InlineData("CREATE TABLE #t (n int NULL, x vector(2) NULL); INSERT #t (x) VALUES ('[1,2]'); UPDATE t SET x = r.x FROM #t AS t CROSS JOIN " + Read + " AS r; SELECT x FROM #t;")]
    [InlineData("CREATE TABLE #t (x vector(2) NULL); INSERT #t EXEC shop.read_places @p; SELECT x FROM #t;")]
    [InlineData("CREATE TABLE #t (x vector(2) NULL); INSERT #t SELECT x FROM " + Read + "; ALTER TABLE #t ALTER COLUMN x vector(2) NULL; SELECT x FROM #t;")]
    [InlineData("CREATE TABLE #t (n int NULL, x vector(2) NULL); MERGE #t AS t USING (SELECT x FROM " + Read + ") AS r ON t.n = 1 WHEN NOT MATCHED THEN INSERT (n, x) VALUES (1, r.x); SELECT x FROM #t;")]
    [InlineData("DECLARE @t TABLE (n int NULL, x vector(2) NULL); INSERT @t (x) SELECT x FROM " + Read + "; SELECT x FROM @t;")]
    [InlineData("DECLARE @t TABLE (n int NULL, x vector(2) NULL); INSERT @t (x) VALUES ('[1,2]'); UPDATE t SET x = r.x FROM @t AS t CROSS JOIN " + Read + " AS r; SELECT x FROM @t;")]
    [InlineData("DECLARE @t TABLE (x vector(2) NULL); INSERT @t EXEC shop.read_places @p; SELECT x FROM @t;")]
    [InlineData("DECLARE @t TABLE (x vector(2) NULL); INSERT @t OUTPUT inserted.x SELECT x FROM " + Read + ";")]
    [InlineData("DECLARE @s TABLE (x vector(2) NULL); DECLARE @t TABLE (x vector(2) NULL); INSERT @s OUTPUT inserted.x INTO @t (x) SELECT x FROM " + Read + "; SELECT x FROM @t;")]
    [InlineData("DECLARE @t shop.places; INSERT @t (n, x) SELECT 1, x FROM " + Read + "; SELECT x FROM @t;")]
    public void A_vector_column_of_a_body_s_own_table_given_an_unchecked_one_is_unknown(string body) => Assert.Equal(Unchecked, Typed(Procedure(body), "x"));

    /// <summary>A write whose values aren't read may put an unchecked one in a table variable.</summary>
    [Fact]
    public void A_vector_column_of_a_table_variable_written_by_what_is_not_followed_is_unknown()
    {
        var doc = Procedure("DECLARE @t TABLE (x vector(2) NULL); INSERT @t EXEC (@sql); SELECT x FROM @t;", "@sql nvarchar(max)");

        Assert.StartsWith("unknown: @t.x is written", Typed(doc, "x"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE TABLE #t (n int NULL, x vector(2) NULL); INSERT #t (x) VALUES ('[1,2]'), (NULL); INSERT #t (x) SELECT place FROM shop.product; INSERT #t (n) VALUES (1); SELECT x FROM #t;")]
    [InlineData("DECLARE @t TABLE (n int NULL, x vector(2) NULL); INSERT @t (x) SELECT note FROM shop.product; INSERT @t (n) VALUES (1); SELECT x FROM @t;")]
    public void A_vector_column_of_a_body_s_own_table_given_checked_values_keeps_its_dimensions(string body) => Assert.Equal("2", Typed(Procedure(body), "x"));

    /// <summary>A multi-statement function's rows are what its body put in its table, column by column.</summary>
    [Fact]
    public void A_multi_statement_function_s_vector_column_is_unknown_where_its_body_writes_it_an_unchecked_one()
    {
        var doc = Procedure("SELECT x, y FROM shop.filled(@p);");

        Assert.Equal(Unchecked, Typed(doc, "x"));
        Assert.Equal("2", Typed(doc, "y"));

        // A body that isn't followed to its end may have written it anything.
        Assert.StartsWith("unknown: EXEC shop.echo", Typed(Procedure("SELECT x FROM shop.called(@p);"), "x"), StringComparison.Ordinal);
    }

    /// <summary>A function given a table variable that holds one gives what isn't known, since its body is read for any argument.</summary>
    [Theory]
    [InlineData("SELECT x FROM shop.copied(@t);")]
    [InlineData("SELECT shop.as_text(@t) AS x;")]
    public void A_function_given_a_table_of_unchecked_vectors_is_unknown(string read)
    {
        const string Filled = "DECLARE @t shop.places; INSERT @t (n, x) SELECT 1, x FROM " + Read + "; ";

        Assert.Equal(Unchecked, Typed(Procedure(Filled + read), "x"));
        Assert.DoesNotContain("unknown", Typed(Procedure("DECLARE @t shop.places; INSERT @t (n, x) VALUES (1, '[1,2]'); " + read), "x"), StringComparison.Ordinal);
    }

    /// <summary>A column of another type that isn't modelled says nothing of the table's vectors.</summary>
    [Fact]
    public void A_function_given_a_table_with_another_unmodelled_column_keeps_its_vectors_dimensions()
    {
        const string Filled = "DECLARE @t shop.marked; INSERT @t (doc, spot, x) VALUES (@p, NULL, '[1,2]'); ";

        Assert.Equal("2", Typed(Procedure(Filled + "SELECT x FROM shop.marks(@t);"), "x"));
        Assert.Equal("2", Typed(Procedure(Filled + "EXEC shop.list_marks @t;"), "x"));
    }

    /// <summary>A document whose type isn't known may be of the type json.</summary>
    [Theory]
    [InlineData("CASE WHEN @t IS NULL THEN JSON_QUERY(@p, '$.a') ELSE JSON_QUERY(@t, '$.a') END")]
    [InlineData("IIF(@t IS NULL, @p, JSON_QUERY(@p, '$'))")]
    [InlineData("ISNULL(JSON_QUERY(@p, '$.a'), @t)")]
    [InlineData("COALESCE(JSON_QUERY(@p, '$.a'), @t)")]
    [InlineData("JSON_OBJECT('x': shop.missing())")]
    [InlineData("CASE WHEN @t IS NULL THEN JSON_OBJECT('x': shop.missing()) ELSE (SELECT 1 AS x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) END")]
    [InlineData("COALESCE(JSON_OBJECT('x': shop.missing()), (SELECT 1 AS x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER))")]
    [InlineData("COALESCE(JSON_OBJECT('x': shop.missing()), N'{\"x\":[]}')")]
    public void A_vector_column_of_a_document_that_may_be_of_the_type_json_is_unknown(string document) =>
        Assert.StartsWith(
            "unknown: This vector(2) column of OPENJSON is read from a document that may be of the type json",
            Typed(Procedure($"SELECT r.x FROM OPENJSON({document}) WITH (x vector(2) '$.x') AS r;", "@p json, @t nvarchar(max)"), "x"),
            StringComparison.Ordinal);

    /// <summary>So too in an inline function, whose parameter of the type json is one there.</summary>
    [Theory]
    [InlineData("@p")]
    [InlineData("(@p)")]
    [InlineData("ISNULL(@p, N'{}')")]
    [InlineData("ISNULL(@p, @p)")]
    [InlineData("COALESCE(@p, N'{}')")]
    [InlineData("CASE WHEN @t IS NULL THEN @p END")]
    [InlineData("CASE WHEN @t IS NULL THEN @p ELSE @t END")]
    [InlineData("IIF(@t IS NULL, @p, NULL)")]
    [InlineData("JSON_QUERY(@p, '$.a')")]
    [InlineData("JSON_MODIFY(@p, '$.a', 1)")]
    [InlineData("JSON_OBJECT('x': @p)")]
    [InlineData("JSON_OBJECT('x': JSON_QUERY(@p, '$.a'))")]
    [InlineData("(SELECT @p)")]
    [InlineData("(SELECT MAX(d.p) FROM (SELECT ISNULL(@p, @p) AS p) AS d)")]
    public void A_vector_column_of_an_inline_function_s_json_parameter_is_unknown(string document)
    {
        var function = $"CREATE FUNCTION shop.opened(@p json, @t nvarchar(max)) RETURNS TABLE AS RETURN SELECT r.x FROM OPENJSON({document}) WITH (x vector(2) '$.x') AS r;\nGO\n";

        Assert.StartsWith("unknown: ", Typed(InferProcedure.Infer("shop.p", ("module.sql", Module), ("function.sql", function), ("p.sql", "CREATE PROCEDURE shop.p @p json AS SELECT x FROM shop.opened(@p, NULL);")), "x"), StringComparison.Ordinal);
    }

    /// <summary>A json parameter of an inline function nests as JSON of its own, not as a string that holds it.</summary>
    [Fact]
    public void An_inline_function_s_json_parameter_nests_as_json()
    {
        const string Function = "CREATE FUNCTION shop.wrapped(@p json) RETURNS TABLE AS RETURN SELECT (SELECT @p AS inner_doc FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS doc;\nGO\n";
        var doc = InferProcedure.Infer("shop.p", ("function.sql", Function), ("p.sql", "CREATE PROCEDURE shop.p @p json AS SELECT doc FROM shop.wrapped(@p);"));

        var inner = Assert.Single(Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "doc").Type).Content!));
        Assert.IsType<IrUnknownType>(inner.Type);
    }

    /// <summary>A callee's parameter holds what the call passes, for the results its caller returns.</summary>
    [Theory]
    [InlineData("DECLARE @x vector(2) = (SELECT x FROM " + Read + "); EXEC shop.echo @x;")]
    [InlineData("DECLARE @x vector(2) = (SELECT x FROM " + Read + "); EXEC shop.pass_on @x;")]
    [InlineData("DECLARE @t shop.places; INSERT @t (n, x) SELECT 1, x FROM " + Read + "; EXEC shop.list_places @t;")]
    [InlineData("DECLARE @t shop.places; INSERT @t (n, x) SELECT 1, x FROM " + Read + "; EXEC shop.pass_places @t;")]
    public void A_callee_s_vector_parameter_is_what_the_call_passes(string body) => Assert.Equal(Unchecked, Typed(Procedure(body), "x"));

    [Theory]
    [InlineData("DECLARE @x vector(2) = '[1,2]'; EXEC shop.echo @x;")]
    [InlineData("EXEC shop.echo '[1,2]';")]
    [InlineData("DECLARE @t shop.places; INSERT @t (n, x) VALUES (1, '[1,2]'); EXEC shop.list_places @t;")]
    public void A_callee_s_vector_parameter_given_a_checked_value_keeps_its_dimensions(string body) => Assert.Equal("2", Typed(Procedure(body), "x"));

    /// <summary>A procedure that passes one to itself holds it at the next depth, so its own rows aren't known.</summary>
    [Fact]
    public void A_recursive_procedure_s_vector_parameter_is_what_any_of_its_calls_passes() =>
        Assert.Equal(Unchecked, Typed(InferProcedure.Infer("shop.descend", ("module.sql", Module)), "x"));

    /// <summary>A variable passed OUTPUT holds what the callee left in its parameter.</summary>
    [Fact]
    public void A_vector_variable_passed_output_holds_what_the_callee_left_in_it()
    {
        Assert.Equal(Unchecked, Typed(Procedure("DECLARE @x vector(2); EXEC shop.fetch_place @p, @x OUTPUT; SELECT @x AS x;"), "x"));
        Assert.Equal(Unchecked, Typed(Procedure("DECLARE @y vector(2); EXEC shop.fetch_place @x = @y OUTPUT, @p = @p; SELECT @y AS x;"), "x"));
        Assert.Equal("2", Typed(Procedure("DECLARE @x vector(2); EXEC shop.make_place @x OUTPUT; SELECT @x AS x;"), "x"));
        Assert.Equal("2", Typed(Procedure("DECLARE @x vector(2); EXEC shop.text_place @x OUTPUT; SELECT @x AS x;"), "x"));
    }

    /// <summary>Where the callee isn't followed, only a parameter whose value is converted on the way back says what the variable holds.</summary>
    [Fact]
    public void A_vector_variable_passed_output_to_a_call_not_followed_is_unknown()
    {
        static string Call(string callee) => Typed(Procedure($"DECLARE @x vector(2); DECLARE @t TABLE (n int); INSERT @t EXEC {callee} @x OUTPUT; SELECT @x AS x;"), "x");

        Assert.Contains("@x is passed OUTPUT", Call("shop.elsewhere"), StringComparison.Ordinal);
        Assert.Contains("@x is passed OUTPUT", Call("shop.clr_place"), StringComparison.Ordinal);
        Assert.Equal("2", Call("shop.clr_text"));

        // Dynamic SQL can't reach its caller's variables, so what isn't known of its rows says nothing of the parameter.
        Assert.Equal("2", Call("shop.hidden_place N'SELECT 1',"));
        Assert.Contains("@x is passed OUTPUT", Typed(Procedure("DECLARE @x vector(2); EXEC shop.again 1, @x OUTPUT; SELECT @x AS x;"), "x"), StringComparison.Ordinal);
    }

    /// <summary>
    /// A procedure's OUTPUT parameter comes back as its variable was left. An input one is what a caller sends, as text the server checks.
    /// </summary>
    [Fact]
    public void A_procedure_s_vector_output_parameter_is_what_its_body_leaves_in_it()
    {
        static IrType Parameter(string procedure, string name) =>
            Assert.Single(InferProcedure.Infer(procedure, ("module.sql", Module)).Objects[0].Parameters, p => p.Name == name).Type;

        Assert.IsType<IrUnknownType>(Parameter("shop.fetch_place", "@x"));
        Assert.IsType<IrUnknownType>(Parameter("shop.hidden_place", "@x"));
        Assert.IsType<IrJsonText>(Parameter("shop.make_place", "@x"));
        Assert.IsType<IrJsonText>(Parameter("shop.echo", "@x"));
        Assert.IsType<IrJsonText>(Parameter("shop.descend", "@x"));
    }

    /// <summary>
    /// A write's OUTPUT gives back what the statement stored, so a vector it stored without a check is unknown there, in whatever takes
    /// the OUTPUT's rows too. The column itself keeps its claim (decision 0184).
    /// </summary>
    [Theory]
    [InlineData("INSERT shop.spot (id, v) OUTPUT inserted.v AS x SELECT 1, x FROM " + Read + ";")]
    [InlineData("INSERT shop.spot OUTPUT inserted.v AS x SELECT 1, x, NULL FROM " + Read + ";")]
    [InlineData("INSERT shop.pin OUTPUT inserted.v AS x SELECT '[1,2]', x FROM " + Read + ";")]
    [InlineData("INSERT shop.spot (id, v) OUTPUT inserted.v AS x VALUES (1, '[1,2]'), (2, (SELECT x FROM " + Read + "));")]
    [InlineData("INSERT shop.spot (id, v) OUTPUT CAST(inserted.v AS vector(2)) AS x SELECT 1, x FROM " + Read + ";")]
    [InlineData("WITH r AS (SELECT x FROM " + Read + ") INSERT shop.spot (id, v) OUTPUT inserted.v AS x SELECT 1, x FROM r;")]
    [InlineData("WITH s AS (SELECT id AS n, v AS place FROM shop.spot) INSERT s (n, place) OUTPUT inserted.place AS x SELECT 1, x FROM " + Read + ";")]
    [InlineData("DECLARE @x vector(2) = (SELECT x FROM " + Read + "); UPDATE shop.spot SET v = @x OUTPUT inserted.v AS x;")]
    [InlineData("UPDATE s SET v = r.x OUTPUT inserted.v AS x FROM shop.spot AS s CROSS JOIN " + Read + " AS r;")]
    [InlineData("DECLARE @y vector(2); UPDATE s SET @y = v = r.x OUTPUT inserted.v AS x FROM shop.spot AS s CROSS JOIN " + Read + " AS r;")]
    [InlineData("WITH s AS (SELECT id, v AS place FROM shop.spot) UPDATE s SET place = r.x OUTPUT inserted.place AS x FROM s CROSS JOIN " + Read + " AS r;")]
    [InlineData("MERGE shop.spot AS s USING " + Read + " AS r ON s.id = 1 WHEN MATCHED THEN UPDATE SET v = r.x OUTPUT inserted.v AS x;")]
    [InlineData("MERGE shop.spot AS s USING " + Read + " AS r ON s.id = 1 WHEN MATCHED THEN UPDATE SET v = '[1,2]' WHEN NOT MATCHED THEN INSERT (id, v) VALUES (1, r.x) OUTPUT inserted.v AS x;")]
    [InlineData("DECLARE @t TABLE (x vector(2) NULL); INSERT shop.spot (id, v) OUTPUT inserted.v INTO @t SELECT 1, x FROM " + Read + "; SELECT x FROM @t;")]
    [InlineData("CREATE TABLE #t (x vector(2) NULL); INSERT shop.spot (id, v) OUTPUT inserted.v INTO #t (x) SELECT 1, x FROM " + Read + "; SELECT x FROM #t;")]
    [InlineData("CREATE TABLE #t (x vector(2) NULL); MERGE shop.spot AS s USING " + Read + " AS r ON s.id = 1 WHEN MATCHED THEN UPDATE SET v = r.x OUTPUT inserted.v INTO #t (x); SELECT x FROM #t;")]
    public void A_vector_an_output_gives_back_as_its_statement_stored_it_is_unknown_where_it_was_not_checked(string body) => Assert.Equal(Unchecked, Typed(Procedure(body), "x"));

    /// <summary>
    /// A CTE or derived table may give one column of the table two names, and a write to either is given back by both. A name of another
    /// column keeps its claim.
    /// </summary>
    [Theory]
    [InlineData("WITH s AS (SELECT id, v AS a, v AS b FROM shop.spot) UPDATE s SET a = r.x OUTPUT inserted.b AS x FROM s CROSS JOIN " + Read + " AS r;")]
    [InlineData("WITH s AS (SELECT id, v AS a, v AS b FROM shop.spot) INSERT s (id, a) OUTPUT inserted.b AS x SELECT 1, x FROM " + Read + ";")]
    [InlineData("WITH s AS (SELECT id, v AS a, v AS b FROM shop.spot) MERGE s USING " + Read + " AS r ON s.id = 1 WHEN MATCHED THEN UPDATE SET a = r.x OUTPUT inserted.b AS x;")]
    [InlineData("UPDATE s SET a = r.x OUTPUT inserted.b AS x FROM (SELECT id, v AS a, v AS b FROM shop.spot) AS s CROSS JOIN " + Read + " AS r;")]
    public void A_vector_an_output_gives_back_by_another_name_of_the_column_written_is_unknown(string body) => Assert.Equal(Unchecked, Typed(Procedure(body), "x"));

    /// <inheritdoc cref="A_vector_an_output_gives_back_by_another_name_of_the_column_written_is_unknown"/>
    [Theory]
    [InlineData("WITH s AS (SELECT id, v AS a, w AS b FROM shop.spot) UPDATE s SET a = r.x OUTPUT inserted.b AS x FROM s CROSS JOIN " + Read + " AS r;")]
    [InlineData("WITH s AS (SELECT id, v AS a, w AS b FROM shop.spot) INSERT s (id, a) OUTPUT inserted.b AS x SELECT 1, x FROM " + Read + ";")]
    [InlineData("WITH s AS (SELECT id, v AS a, w AS b FROM shop.spot) MERGE s USING " + Read + " AS r ON s.id = 1 WHEN MATCHED THEN UPDATE SET a = r.x OUTPUT inserted.b AS x;")]
    [InlineData("UPDATE s SET a = r.x OUTPUT inserted.b AS x FROM (SELECT id, v AS a, w AS b FROM shop.spot) AS s CROSS JOIN " + Read + " AS r;")]
    public void A_vector_an_output_gives_back_of_another_column_than_the_one_written_keeps_its_dimensions(string body) => Assert.Equal("2", Typed(Procedure(body), "x"));

    /// <summary>An INSERT of the rows a nested write's OUTPUT gives isn't followed, so nothing is claimed of a procedure with one.</summary>
    [Theory]
    [InlineData("INSERT @t (x) SELECT d.v")]
    [InlineData("INSERT shop.spot (id, v) OUTPUT inserted.v INTO @t (x) SELECT 1, d.v")]
    public void A_procedure_that_inserts_a_nested_write_s_unchecked_vector_has_unknown_results(string insert) =>
        Assert.Null(Procedure($"DECLARE @t TABLE (x vector(2) NULL); {insert} FROM (UPDATE s SET v = r.x OUTPUT inserted.v FROM shop.spot AS s CROSS JOIN {Read} AS r) AS d; SELECT x FROM @t;").Objects[0].Results);

    /// <summary>Where which value goes to which column isn't known, any vector column may hold an unchecked one.</summary>
    [Theory]
    [InlineData("INSERT shop.spot OUTPUT inserted.v AS x SELECT * FROM shop.elsewhere;")]
    [InlineData("INSERT shop.spot (id, v) OUTPUT inserted.v AS x SELECT 1, x, 2 FROM " + Read + ";")]
    public void A_vector_an_output_gives_back_is_unknown_where_what_its_statement_writes_is_not_followed(string body) =>
        Assert.StartsWith("unknown", Typed(Procedure(body), "x"), StringComparison.Ordinal);

    /// <summary>A computed column that holds a vector is unknown wherever it is read, so an OUTPUT claims nothing of one either.</summary>
    [Fact]
    public void A_computed_vector_column_an_output_gives_back_is_unknown() =>
        Assert.StartsWith("unknown", Typed(Procedure("INSERT shop.spot (id, v) OUTPUT inserted.again AS x SELECT 1, x FROM " + Read + ";"), "x"), StringComparison.Ordinal);

    /// <summary>A vector the statement checked, didn't write, or read before it wrote is still claimed.</summary>
    [Theory]
    [InlineData("INSERT shop.spot (id, v) OUTPUT inserted.v AS x VALUES (1, '[1,2]'), (2, NULL), (3, @p), (4, DEFAULT);")]
    [InlineData("INSERT shop.spot (id, v) OUTPUT inserted.v AS x SELECT 1, place FROM shop.product;")]
    [InlineData("INSERT shop.spot (id, v) OUTPUT inserted.w AS x SELECT 1, x FROM " + Read + ";")]
    [InlineData("INSERT shop.spot OUTPUT inserted.v AS x DEFAULT VALUES;")]
    [InlineData("INSERT shop.pin OUTPUT inserted.w AS x SELECT '[1,2]', x FROM " + Read + ";")]
    [InlineData("UPDATE shop.spot SET v = DEFAULT, id = 2 OUTPUT inserted.v AS x;")]
    [InlineData("UPDATE s SET w = r.x OUTPUT inserted.v AS x FROM shop.spot AS s CROSS JOIN " + Read + " AS r;")]
    [InlineData("UPDATE s SET v = r.x OUTPUT deleted.v AS x FROM shop.spot AS s CROSS JOIN " + Read + " AS r;")]
    [InlineData("MERGE shop.spot AS s USING " + Read + " AS r ON s.id = 1 WHEN MATCHED THEN UPDATE SET v = r.x OUTPUT deleted.v AS x;")]
    [InlineData("DELETE s OUTPUT deleted.v AS x FROM shop.spot AS s CROSS JOIN " + Read + " AS r;")]
    [InlineData("INSERT shop.spot (id, v) SELECT 1, x FROM " + Read + "; SELECT v AS x FROM shop.spot;")]
    public void A_vector_an_output_gives_back_keeps_its_dimensions_where_its_statement_did_not_store_an_unchecked_one(string body) => Assert.Equal("2", Typed(Procedure(body), "x"));

    /// <summary>A module whose body isn't in the source may give back a vector it was given without a check.</summary>
    [Fact]
    public void A_vector_from_a_module_whose_body_the_source_lacks_is_unknown()
    {
        using var dir = new TempDirectory();
        dir.File("module.sql", Module);
        dir.File("p.sql", "CREATE PROCEDURE shop.p @p json AS SELECT x, y FROM shop.filled(@p);");
        dir.File("q.sql", "CREATE PROCEDURE shop.q AS SELECT x FROM shop.clr_filled();");
        dir.File("r.sql", "CREATE FUNCTION shop.clr_filled() RETURNS TABLE (x vector(2) NULL, n int NULL) AS EXTERNAL NAME places.Reader.Filled;");
        var model = SqlScriptFolder.Read(dir.Path).Model;
        var hidden = new DatabaseModel(
            model.Tables,
            model.UserTypes,
            model.Procedures.Select(p => p.Name.Name is "make_place" or "echo" ? p with { Body = new EncryptedBody() } : p),
            model.Functions.Select(f => f is TableFunction { Name.Name: "filled" } filled ? filled with { Body = new EncryptedBody() } : f),
            model.Views,
            model.Synonyms,
            model.Triggers,
            model.CascadingKeys,
            model.TableRedefinitions);
        IrDocument Of(string procedure) => IrInference.Infer(hidden, [hidden.Procedures.Single(p => p.Name.Name == procedure).Name]).Value;
        static IrType Parameter(IrDocument doc) => Assert.Single(doc.Objects[0].Parameters, p => p.Name == "@x").Type;

        Assert.IsType<IrUnknownType>(Parameter(Of("make_place")));
        Assert.Contains(Of("make_place").Unknowns, u => u.Detail.StartsWith("@x may come back as a vector of another length", StringComparison.Ordinal));
        Assert.IsType<IrUnknownType>(Parameter(Of("clr_place")));
        Assert.IsType<IrJsonText>(Parameter(Of("echo")));
        Assert.Contains("is encrypted", Typed(Of("p"), "x"), StringComparison.Ordinal);
        Assert.Contains("is encrypted", Typed(Of("p"), "y"), StringComparison.Ordinal);
        Assert.StartsWith("unknown", Typed(Of("q"), "x"), StringComparison.Ordinal);
    }

    /// <summary>A scalar function that returns a vector isn't modelled, so what a variable takes from one isn't known either.</summary>
    [Fact]
    public void A_vector_a_scalar_function_returns_is_unknown() =>
        Assert.StartsWith("unknown", Typed(Procedure("DECLARE @x vector(2) = shop.one(@p); SELECT @x AS x;"), "x"), StringComparison.Ordinal);

    /// <summary>So is one of a document whose content is known, wherever its type is <c>json</c> or may be.</summary>
    [Theory]
    [InlineData("CAST(N'{\"x\":[]}' AS json)")]
    [InlineData("@j")]
    [InlineData("ISNULL(@j, N'{\"x\":[]}')")]
    [InlineData("COALESCE(@j, N'{\"x\":[]}')")]
    [InlineData("COALESCE(@s, @j)")]
    [InlineData("COALESCE(@s, CAST(N'{\"x\":[]}' AS json))")]
    [InlineData("CASE WHEN @p IS NULL THEN @s ELSE @j END")]
    [InlineData("IIF(@p IS NULL, CAST(N'{\"x\":[]}' AS json), N'{\"x\":[]}')")]
    [InlineData("CASE WHEN @p IS NULL THEN CAST(N'{\"x\":[]}' AS json) ELSE @s END")]
    [InlineData("JSON_OBJECT('x': JSON_ARRAY(1, 2), 'y': @p)")]
    [InlineData("JSON_OBJECT('x': JSON_ARRAY(1, 2) RETURNING json)")]
    [InlineData("CAST(JSON_OBJECT('x': JSON_ARRAY(1, 2)) AS json)")]
    [InlineData("JSON_QUERY(@j, '$')")]
    [InlineData("JSON_MODIFY(@j, '$.y', 1)")]
    [InlineData("(SELECT @j)")]
    [InlineData("(SELECT MAX(d.j) FROM (SELECT CAST(@s AS json) AS j) AS d)")]
    [InlineData("(SELECT TOP (1) d.j FROM (SELECT @s AS j UNION ALL SELECT @j) AS d)")]
    [InlineData("CONVERT(json, (SELECT 1 AS x FOR JSON PATH))")]
    [InlineData("NULLIF(@j, NULL)")]
    public void A_vector_column_of_a_json_document_of_known_content_is_unknown(string document) =>
        Assert.StartsWith("unknown", Typed(Procedure($"DECLARE @j json = N'{{\"x\":[]}}', @s nvarchar(max) = N'{{\"x\":[]}}'; SELECT x FROM OPENJSON({document}) WITH (x vector(2) '$.x');"), "x"), StringComparison.Ordinal);

    /// <summary>SQL Server doesn't create a procedure that sets a variable beside a vector column of another length (42204, observed: <c>RefusedObjectObservationTests.Assignments</c>), so nothing is claimed of its results.</summary>
    [Theory]
    [InlineData("'[1,2,3]'")]
    [InlineData("@p")]
    [InlineData("NULL")]
    [InlineData("far")]
    public void A_procedure_that_sets_a_vector_variable_beside_a_column_of_another_length_has_no_known_results(string value)
    {
        var doc = Procedure($"DECLARE @x vector(2); UPDATE shop.wide SET @x = far = {value}; SELECT @x AS x;");

        Assert.Null(doc.Objects[0].Results);
        Assert.Contains("(error 42204), so the procedure cannot be created", Assert.Single(doc.Unknowns, u => u.Path == "results").Detail, StringComparison.Ordinal);
    }

    /// <summary>What nests one in JSON says nothing of its items.</summary>
    [Fact]
    public void An_unchecked_vector_nested_in_json_has_no_claimed_length()
    {
        var doc = Procedure("DECLARE @x vector(2) = (SELECT x FROM " + Read + "); SELECT (SELECT @x AS x, 1 AS n FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j;");

        var fields = Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "j").Type).Content!);
        Assert.IsType<IrUnknownType>(Assert.Single(fields, f => f.Name == "x").Type);
        Assert.IsType<IrScalar>(Assert.Single(fields, f => f.Name == "n").Type);
    }
}

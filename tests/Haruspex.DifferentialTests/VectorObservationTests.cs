using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// SQL Server 2025's <c>vector(n)</c>: what a client receives for one, what <c>FOR JSON</c> and the constructors nest, what its
/// items may be, and its conversions. Decision 0184 rests on these, and inference's README.md, "Vectors", gives the rules. Observed
/// on SQL Server 2025 RTM-CU10 with the mssql driver the emit-check package pins.
/// </summary>
public class VectorObservationTests(SqlServerFixture server)
{
    private const string Table = "CREATE TABLE dbo.obs_vec (id int NOT NULL PRIMARY KEY, place vector(3) NOT NULL, hint vector(2) NULL, spec varchar(100) NULL);";

    private const string Rows = "INSERT INTO dbo.obs_vec VALUES (1, '[1, 2.5, -3e-7]', '[0,0]', '[1,2,3]'), (2, '[3.4e38,-1.17549435e-38,0]', NULL, 'not one');";

    private static readonly bool[] ParseJsonModes = [true, false];

    private Task<CallOutcome> Run(string[] setup, string call) => ObservedCall.Run(server, setup, call);

    private Task<string> Describe(string select, string[]? setup = null) => FirstResultSet.Describe(server, select, setup);

    [Fact]
    public async Task A_vector_reaches_the_driver_as_json_text_of_its_dimensions_finite_reals_and_nests_as_an_array()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        // What a client is told depends on what it negotiates: SqlClient, which these tests run on, negotiates the vector feature and
        // is told vector(n); the mssql driver doesn't, and receives text (below). Stored, a value keeps its declared type.
        Assert.Equal(
            "a vector(3), b vector(2), c vector(1998)",
            await Describe("DECLARE @v vector(1998); SELECT o.place AS a, o.hint AS b, @v AS c FROM dbo.obs_vec AS o", [Table]));
        Assert.Equal(
            "a,b,c,d: vector,3,float32,20;vector,2,float32,16",
            (await Run([Table], """
                DECLARE @v vector(3) = '[1,2,3]';
                SELECT @v AS a, CAST(N'[1,2]' AS vector(2)) AS b INTO dbo.obs_vec_into;
                SELECT TYPE_NAME(c.user_type_id) AS a, c.vector_dimensions AS b, c.vector_base_type_desc AS c, c.max_length AS d
                FROM sys.columns AS c WHERE c.object_id = OBJECT_ID(N'dbo.obs_vec_into') ORDER BY c.column_id;
                """)).ToString());

        // Its items are float32: a number past real's range, NaN, Infinity, null, a string, an object and no items are refused, and
        // so is text of other dimensions; spaces and a value too small for float32 are read (as 0).
        foreach (var (text, error) in new[]
        {
            ("[1e39,1,1]", 42241), ("[NaN,1,1]", 13609), ("[Infinity,1,1]", 13609), ("[-Infinity,1,1]", 13609), ("[null,1,1]", 13670),
            ("[\"1\",2,3]", 13670), ("{\"a\":1}", 13670), ("[]", 13670), ("[1,2]", 42204), ("[1,2,3,4]", 42204),
        })
        {
            Assert.Equal((text, error), (text, (await Run([], $"DECLARE @v vector(3) = '{text}'; SELECT CAST(@v AS varchar(max)) AS a;")).Error));
        }

        Assert.Equal("a: [1.0000000e+000,0.0000000e+000,2.0000000e+000]", (await Run([], "DECLARE @v vector(3) = ' [ 1 , 1e-50, 2 ] '; SELECT CAST(@v AS varchar(max)) AS a;")).ToString());

        // FOR JSON, the constructors, and CASE, COALESCE, ISNULL, IIF, a set operation, VALUES and a table variable over vectors nest
        // the array as JSON.
        Assert.Equal(
            """a: {"c":[1.0000000e+000,2.0000000e+000,3.0000000e+000],"co":[1.0000000e+000,2.0000000e+000,3.0000000e+000],"i":[1.0000000e+000,2.0000000e+000,3.0000000e+000],"ii":[1.0000000e+000,2.0000000e+000,3.0000000e+000],"o":{"v":[1.0000000e+000,2.0000000e+000,3.0000000e+000]},"u":[{"x":[1.0000000e+000,2.0000000e+000,3.0000000e+000]}],"t":[{"x":[1.0000000e+000,2.0000000e+000,3.0000000e+000]}]}""",
            (await Run([], """
                DECLARE @v vector(3) = '[1,2,3]', @n vector(3) = NULL;
                DECLARE @t TABLE (x vector(3) NOT NULL);
                INSERT INTO @t VALUES (@v);
                SELECT (SELECT CASE WHEN 1 = 1 THEN @v END AS c, COALESCE(@n, @v) AS co, ISNULL(@n, @v) AS i, IIF(1 = 0, @n, @v) AS ii,
                               JSON_OBJECT('v': @v) AS o,
                               (SELECT x FROM (SELECT @v UNION ALL SELECT @n) AS d (x) WHERE x IS NOT NULL FOR JSON PATH) AS u,
                               (SELECT x FROM @t FOR JSON PATH) AS t
                        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS a;
                """)).ToString());

        // Through the driver: a string, the array's JSON in the engine's own form, which parses to exactly n numbers, NULL as null;
        // and the generated Zod accepts each, rowset and JSON alike, with parseJSON on and off.
        const string Procedure = """
            CREATE PROCEDURE dbo.obs_vec_read
            AS
            DECLARE @v vector(4) = '[1,2,3,4]';
            SELECT o.place, o.hint, @v AS v, CAST(o.spec AS vector(3)) AS c FROM dbo.obs_vec AS o WHERE o.id = 1;
            SELECT o.place, o.hint, @v AS v FROM dbo.obs_vec AS o ORDER BY o.id FOR JSON PATH;
            """;
        var document = InferProcedure.Infer("dbo.*", [("table.sql", Table), ("procedure.sql", Procedure)]);
        var module = ZodEmitter.Emit(document).Expected();
        var procedure = document.Objects.Single();
        var calls = ParseJsonModes.Select(parseJson => new MssqlDriver.Call(
            $"parseJSON {(parseJson ? "on" : "off")}",
            parseJson,
            Procedure: procedure.Id,
            Check: new(
                procedure.Name + "Schema",
                [.. procedure.Results!.Select(r => r.Encoding == IrEncoding.Json ? "json" : "rowset")],
                parseJson ? "return result.recordset?.[0] ?? null" : "const text = result.recordset?.[0]?.['JSON_F52E2B61-18A1-11d1-B105-00805F49916B'] ?? ''\nreturn text === '' ? null : JSON.parse(text)"))).ToList();
        var responses = await MssqlDriver.RunAsync(server, module, [Table, Rows, Procedure], calls, TestContext.Current.CancellationToken);

        Assert.All(responses, r => Assert.True(r.Error is null && r.Check is { Success: true }, $"{r.Name}: {r.Error?.Message ?? string.Join("; ", r.Check?.Issues ?? [])}"));
        var row = responses[0].Recordsets[0].Rows[0];
        Assert.Equal(
            ("[1.0000000e+000,2.5000000e+000,-3.0000001e-007]", "[0.0000000e+000,0.0000000e+000]", "[1.0000000e+000,2.0000000e+000,3.0000000e+000,4.0000000e+000]", "[1.0000000e+000,2.0000000e+000,3.0000000e+000]"),
            (row.GetProperty("place").GetString(), row.GetProperty("hint").GetString(), row.GetProperty("v").GetString(), row.GetProperty("c").GetString()));
        Assert.Equal(JsonValueKind.String, row.GetProperty("place").ValueKind);
        Assert.Equal([1, 2.5, -3.0000001e-7], JsonSerializer.Deserialize<double[]>(row.GetProperty("place").GetString()!)!);
    }

    [Fact]
    public async Task A_vector_is_null_only_where_its_column_or_variable_holds_null()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        Assert.Equal(
            "a,b,c: null,null,[1.0000000e+000,2.0000000e+000]",
            (await Run([Table], """
                DECLARE @n vector(2);
                INSERT INTO dbo.obs_vec VALUES (1, '[1,2,3]', NULL, NULL);
                SELECT CAST(o.hint AS varchar(max)) AS a, CAST(@n AS varchar(max)) AS b, CAST(CAST('[1,2]' AS vector(2)) AS varchar(max)) AS c FROM dbo.obs_vec AS o;
                """)).ToString());
    }

    [Fact]
    public async Task A_conversion_to_a_vector_is_an_error_for_text_that_is_not_one_and_null_under_try_cast()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        // Text, json and a vector of the same dimensions convert. Text or json that isn't a vector of n is an error under CAST and
        // CONVERT, with the caller's options off too, and NULL under the TRY_ forms; a number past real's range is an error under
        // both, and so is a vector of other dimensions.
        Assert.Equal(
            "a,b,c,d,e,f,g: [1.0000000e+000,2.0000000e+000,3.0000000e+000],[1.0000000e+000,2.0000000e+000],null,null,null,null,[1.0000000e+000,2.0000000e+000,3.0000000e+000]",
            (await Run([], """
                DECLARE @j json = '[1,2]', @o json = '{"a":1}', @v vector(3) = '[1,2,3]';
                SELECT CAST(CAST('[1,2,3]' AS vector(3)) AS varchar(max)) AS a, CAST(CONVERT(vector(2), @j) AS varchar(max)) AS b,
                       CAST(TRY_CAST('[1,x]' AS vector(3)) AS varchar(max)) AS c, CAST(TRY_CONVERT(vector(3), N'[1,2]') AS varchar(max)) AS d,
                       CAST(TRY_CAST(@o AS vector(3)) AS varchar(max)) AS e, CAST(TRY_CAST(N'' AS vector(3)) AS varchar(max)) AS f,
                       CAST(CAST(@v AS vector(3)) AS varchar(max)) AS g;
                """)).ToString());
        const string Off = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";
        Assert.Equal(13609, (await Run([], Off + "SELECT CAST(CAST('[1,x]' AS vector(3)) AS varchar(max)) AS a;")).Error);
        Assert.Equal(42204, (await Run([], Off + "SELECT CAST(CAST('[1,2]' AS vector(3)) AS varchar(max)) AS a;")).Error);
        Assert.Equal(42241, (await Run([], "SELECT CAST(TRY_CAST('[1e39,1,1]' AS vector(3)) AS varchar(max)) AS a;")).Error);
        Assert.Equal(42204, (await Run([], "DECLARE @w vector(4) = '[1,2,3,4]'; SELECT CAST(TRY_CAST(@w AS vector(3)) AS varchar(max)) AS a;")).Error);

        // Nothing else converts (529).
        foreach (var refused in new[] { "CAST(1 AS vector(3))", "CAST(0x01 AS vector(3))", "CAST(GETDATE() AS vector(3))" })
            Assert.Equal((refused, 529), (refused, (await Run([], $"SELECT {refused} AS a;")).Error));
    }

    [Fact]
    public async Task A_vector_converts_to_text_or_json_and_to_nothing_else()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        // To text: its JSON, too long for the string an error under CAST, the caller's options off too, and NULL under TRY_CAST.
        // To json: the array. Nothing else (529).
        Assert.Equal(
            "a,b,c,d: [1.0000000e+000,2.0000000e+000,3.0000000e+000],null,[1.0000000000,2.0000000000,3.0000000000],[1.0000000e+000,2.0000000e+000,3.0000000e+000]",
            (await Run([], """
                DECLARE @v vector(3) = '[1,2,3]';
                SELECT CAST(@v AS nvarchar(max)) AS a, TRY_CAST(@v AS nvarchar(10)) AS b, CAST(CAST(@v AS json) AS nvarchar(max)) AS c,
                       TRY_CONVERT(varchar(100), @v) AS d;
                """)).ToString());
        Assert.Equal(42211, (await Run([], "DECLARE @v vector(3) = '[1,2,3]'; SELECT CAST(@v AS nvarchar(10)) AS a;")).Error);
        Assert.Equal(42211, (await Run([], "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; DECLARE @v vector(3) = '[1,2,3]'; SELECT CAST(@v AS nvarchar(10)) AS a;")).Error);

        // json writes each item as a decimal of 10 places, so an item past that range overflows: an error by default, under
        // TRY_CAST too, and left out of the array with the caller's options off. FOR JSON and the constructors write the vector's
        // own text, and lose nothing.
        const string Wide = "DECLARE @w vector(3) = '[1e38, 9.9e37, 1]'; ";
        Assert.Equal(8115, (await Run([], Wide + "SELECT CAST(CAST(@w AS json) AS nvarchar(max)) AS a;")).Error);
        Assert.Equal(8115, (await Run([], Wide + "SELECT CAST(TRY_CAST(@w AS json) AS nvarchar(max)) AS a;")).Error);
        Assert.Equal("a: [1.0000000000]", (await Run([], "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + Wide + "SELECT CAST(CAST(@w AS json) AS nvarchar(max)) AS a;")).ToString());
        Assert.Equal(
            """a,b: {"w":[9.9999997e+037,9.9000003e+037,1.0000000e+000]},[{"w":[9.9999997e+037,9.9000003e+037,1.0000000e+000]}]""",
            (await Run([], Wide + "SELECT JSON_OBJECT('w': @w) AS a, (SELECT @w AS w FOR JSON PATH) AS b;")).ToString());

        foreach (var refused in new[] { "CAST(@v AS int)", "TRY_CAST(@v AS varbinary(100))", "CAST(@v AS float)", "CAST(@v AS xml)" })
            Assert.Equal((refused, 529), (refused, (await Run([], $"DECLARE @v vector(3) = '[1,2,3]'; SELECT {refused} AS a;")).Error));
    }

    [Fact]
    public async Task A_vector_of_float32_is_the_default_and_float16_needs_preview_features()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        // float32, the default, is written or not, with PREVIEW_FEATURES off; float16 is refused (195) until it is on, which a
        // session reads when it connects; 1998 dimensions at most (2717); at every compatibility level from 100.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = OFF;", token);
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync("CREATE OR ALTER PROCEDURE dbo.obs_level AS DECLARE @v vector(3, float32) = '[1,2,3]'; DECLARE @w vector(3) = @v; SELECT @w AS w;", token);
            outcomes.Add($"{level}: {await Outcome(scratch, "EXEC dbo.obs_level;", token)}");
        }

        Assert.Equal(["100: ok", "130: ok", "160: ok", "170: ok"], outcomes);
        Assert.Equal("195", await Outcome(scratch, "DECLARE @h vector(3, float16) = '[1,2,3]'; SELECT @h AS h;", token));
        Assert.Equal("2717", await Outcome(scratch, "DECLARE @v vector(1999); SELECT @v AS v;", token));
        await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;", token);
        Assert.Equal("ok", await Outcome(scratch, "DECLARE @h vector(3, float16) = '[1,2,3]'; SELECT @h AS h;", token));
    }

    /// <summary>
    /// Vectors of 1998 items at <c>real</c>'s edges: @h every item real's largest, @g its most negative, @t its smallest above 0,
    /// @z all 0. A sum over them passes real's range; a cosine or a largest item doesn't.
    /// </summary>
    private const string Edges = """
        DECLARE @big nvarchar(max) = N'[' + REPLICATE(CAST(N'3.4028234e38,' AS nvarchar(max)), 1997) + N'3.4028234e38]';
        DECLARE @neg nvarchar(max) = N'[' + REPLICATE(CAST(N'-3.4028234e38,' AS nvarchar(max)), 1997) + N'-3.4028234e38]';
        DECLARE @tiny nvarchar(max) = N'[' + REPLICATE(CAST(N'1e-45,' AS nvarchar(max)), 1997) + N'1e-45]';
        DECLARE @zero nvarchar(max) = N'[' + REPLICATE(CAST(N'0,' AS nvarchar(max)), 1997) + N'0]';
        DECLARE @h vector(1998) = @big, @g vector(1998) = @neg, @t vector(1998) = @tiny, @z vector(1998) = @zero;
        """;

    private const string OptionsOff = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";

    /// <summary>Whether a value is NULL, as the text <c>null</c> or <c>v</c>.</summary>
    private static string IsNull(string expression, string name) => $"IIF(({expression}) IS NULL, 'null', 'v') AS {name}";

    [Fact]
    public async Task The_vector_functions_are_null_only_for_a_null_argument()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        // A NULL vector, the NULL literal among them, or a NULL metric or norm, literal or variable, gives NULL. Anything else gives a
        // value, a zero vector too, whose cosine distance is 1 and which VECTOR_NORMALIZE leaves as it is.
        string[] nulls =
        [
            "VECTOR_DISTANCE('cosine', @v, @n)", "VECTOR_DISTANCE('dot', NULL, @v)", "VECTOR_DISTANCE(NULL, @v, @v)", "VECTOR_DISTANCE(@m, @v, @v)",
            "VECTOR_NORM(@n, 'norm2')", "VECTOR_NORM(NULL, 'norm1')", "VECTOR_NORM(@v, NULL)", "VECTOR_NORM(@v, @m)",
            "VECTOR_NORMALIZE(@n, 'norm2')", "VECTOR_NORMALIZE(NULL, 'norminf')", "VECTOR_NORMALIZE(@v, NULL)", "VECTOR_NORMALIZE(@v, @m)",
        ];
        string[] values =
        [
            "VECTOR_DISTANCE('cosine', @z, @z)", "VECTOR_DISTANCE('euclidean', @z, @v)", "VECTOR_DISTANCE('dot', @v, @v)",
            "VECTOR_NORM(@z, 'norm1')", "VECTOR_NORM(@z, 'norm2')", "VECTOR_NORM(@z, 'norminf')",
            "VECTOR_NORMALIZE(@z, 'norm1')", "VECTOR_NORMALIZE(@z, 'norm2')", "VECTOR_NORMALIZE(@z, 'norminf')",
        ];
        var declare = "DECLARE @v vector(3) = '[1,2,3]', @z vector(3) = '[0,0,0]', @n vector(3), @m varchar(10); ";
        foreach (var (expression, expected) in nulls.Select(e => (e, "null")).Concat(values.Select(e => (e, "v"))))
            Assert.Equal((expression, "a: " + expected), (expression, (await Run([], declare + "SELECT " + IsNull(expression, "a") + ";")).ToString()));
        Assert.Equal(
            "a,b,c: [0.0000000e+000,0.0000000e+000,0.0000000e+000],[0.0000000e+000,0.0000000e+000,0.0000000e+000],[0.0000000e+000,0.0000000e+000,0.0000000e+000]",
            (await Run([], declare + """
                SELECT CAST(VECTOR_NORMALIZE(@z, 'norm1') AS varchar(max)) AS a, CAST(VECTOR_NORMALIZE(@z, 'norm2') AS varchar(max)) AS b,
                       CAST(VECTOR_NORMALIZE(@z, 'norminf') AS varchar(max)) AS c;
                """)).ToString());
    }

    [Fact]
    public async Task Vector_distance_and_vector_norm_are_float_and_overflow_past_real_only_where_they_sum()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        Assert.Equal(
            "a float, b float",
            await Describe("DECLARE @v vector(3) = '[1,2,3]'; SELECT VECTOR_DISTANCE('cosine', @v, @v) AS a, VECTOR_NORM(@v, 'norm2') AS b"));

        // A metric or norm that sums over the items overflows at real's edges: an error by default, and NULL with the caller's
        // ANSI_WARNINGS and ARITHABORT off. VECTOR_NORMALIZE divides by the norm it sums, and overflows as VECTOR_NORM does.
        string[] sums =
        [
            "VECTOR_DISTANCE('euclidean', @h, @g)", "VECTOR_DISTANCE('dot', @h, @h)", "VECTOR_DISTANCE('dot', @g, @h)",
            "VECTOR_NORM(@h, 'norm1')", "VECTOR_NORM(@g, 'norm2')", "VECTOR_NORMALIZE(@h, 'norm1')", "VECTOR_NORMALIZE(@g, 'norm2')",
        ];
        foreach (var expression in sums)
        {
            Assert.Equal((expression, 8115), (expression, (await Run([], Edges + "SELECT " + IsNull(expression, "a") + ";")).Error));
            Assert.Equal((expression, "a: null"), (expression, (await Run([], OptionsOff + Edges + "SELECT " + IsNull(expression, "a") + ";")).ToString()));
        }

        // The cosine metric and the norminf norm, read in any case (a metric with trailing spaces too), don't overflow at the edges, largest or
        // smallest, of one sign or of two.
        string[] bounded =
        [
            "VECTOR_DISTANCE('cosine', @h, @g)", "VECTOR_DISTANCE('cosine', @h, @h)", "VECTOR_DISTANCE('COSINE', @g, @g)",
            "VECTOR_DISTANCE('cosine', @t, @t)", "VECTOR_DISTANCE('Cosine  ', @t, @h)", "VECTOR_DISTANCE('cosine', @t, @g)",
            "VECTOR_NORM(@h, 'norminf')", "VECTOR_NORM(@g, 'NormInf')", "VECTOR_NORM(@t, 'norminf')",
            "VECTOR_NORMALIZE(@h, 'norminf')", "VECTOR_NORMALIZE(@g, 'NORMINF')", "VECTOR_NORMALIZE(@t, 'norminf')",
        ];
        foreach (var expression in bounded)
            Assert.Equal((expression, "a: v"), (expression, (await Run([], Edges + "SELECT " + IsNull(expression, "a") + ";")).ToString()));
    }

    [Fact]
    public async Task A_vector_scaled_by_its_norm_keeps_its_dimensions_and_a_zero_vector_stays_zero()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        // Stored, its type is the argument's vector(n); SqlClient, which negotiates vectors, is told so. Of a zero vector, the zero
        // vector (above, The_vector_functions_are_null_only_for_a_null_argument).
        Assert.Equal("a vector(3), b vector(1998)", await Describe("DECLARE @v vector(3) = '[3,4,0]', @w vector(1998); SELECT VECTOR_NORMALIZE(@v, 'norm2') AS a, VECTOR_NORMALIZE(@w, 'norm1') AS b"));
        Assert.Equal(
            "a,b,c: vector,3,float32;vector,2,float32",
            (await Run([], """
                DECLARE @v vector(3) = '[3,4,0]', @w vector(2) = '[1,1]';
                SELECT VECTOR_NORMALIZE(@v, 'norm2') AS a, VECTOR_NORMALIZE(@w, 'norminf') AS b INTO dbo.obs_vec_normal;
                SELECT TYPE_NAME(c.user_type_id) AS a, c.vector_dimensions AS b, c.vector_base_type_desc AS c
                FROM sys.columns AS c WHERE c.object_id = OBJECT_ID(N'dbo.obs_vec_normal') ORDER BY c.column_id;
                """)).ToString());
        Assert.Equal(
            "a: [6.0000002e-001,8.0000001e-001,0.0000000e+000]",
            (await Run([], "DECLARE @v vector(3) = '[3,4,0]'; SELECT CAST(VECTOR_NORMALIZE(@v, 'norm2') AS varchar(max)) AS a;")).ToString());
    }

    [Fact]
    public async Task The_vector_functions_refuse_what_is_not_a_vector_vectors_of_two_dimensions_and_a_metric_they_do_not_know()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        foreach (var (expression, error) in new[]
        {
            ("VECTOR_DISTANCE('cosine', @v, '[1,2,3]')", 8116), ("VECTOR_DISTANCE('cosine', @v, @j)", 8116), ("VECTOR_DISTANCE('cosine', 1, @v)", 8116),
            ("VECTOR_DISTANCE(1, @v, @v)", 8116), ("VECTOR_DISTANCE('manhattan', @v, @v)", 42201), ("VECTOR_DISTANCE('cosine', @v, @w)", 42204),
            ("VECTOR_NORM(N'[1,2,3]', 'norm2')", 8116), ("VECTOR_NORM(@v, 'norm3')", 42210), ("VECTOR_NORM(@v, 'norm2 ')", 42210),
            ("VECTOR_NORM(@v, @mx)", 8116), ("VECTOR_DISTANCE(@mx, @v, @v)", 8116),
            ("VECTOR_NORMALIZE(@j, 'norm2')", 8116), ("VECTOR_NORMALIZE(@v, 'cosine')", 42210),
        })
        {
            Assert.Equal(
                (expression, error),
                (expression, (await Run([], "DECLARE @v vector(3) = '[1,2,3]', @w vector(2) = '[1,2]', @j json = '[1,2,3]', @mx nvarchar(max) = N'dot'; SELECT " + IsNull(expression, "a") + ";")).Error));
        }
    }

    [Fact]
    public async Task The_vector_functions_are_there_at_every_compatibility_level()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = OFF;", token);
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync("""
                CREATE OR ALTER PROCEDURE dbo.obs_level AS
                DECLARE @v vector(3) = '[1,2,3]';
                SELECT VECTOR_DISTANCE('cosine', @v, @v) AS a, VECTOR_NORM(@v, 'norm2') AS b, VECTOR_NORMALIZE(@v, 'norminf') AS c,
                       VECTORPROPERTY(@v, 'Dimensions') AS d;
                """, token);
            outcomes.Add($"{level}: {await Outcome(scratch, "EXEC dbo.obs_level;", token)}");
        }

        Assert.Equal(["100: ok", "110: ok", "120: ok", "130: ok", "140: ok", "150: ok", "160: ok", "170: ok"], outcomes);
    }

    [Fact]
    public async Task Vectorproperty_is_sql_variant_and_null_for_a_property_it_does_not_know()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        Assert.Equal("a sql_variant, b sql_variant", await Describe("DECLARE @v vector(3); SELECT VECTORPROPERTY(@v, 'Dimensions') AS a, VECTORPROPERTY(@v, 'BaseType') AS b"));
        Assert.Equal(
            "a,b,c,d,e,f: smallint,nvarchar,v,null,null,null",
            (await Run([], """
                DECLARE @v vector(3) = '[1,2,3]', @n vector(3), @p nvarchar(20);
                SELECT CAST(SQL_VARIANT_PROPERTY(VECTORPROPERTY(@v, 'Dimensions'), 'BaseType') AS varchar(20)) AS a,
                       CAST(SQL_VARIANT_PROPERTY(VECTORPROPERTY(@v, 'baseType'), 'BaseType') AS varchar(20)) AS b,
                       IIF(VECTORPROPERTY(@v, 'Dimensions') IS NULL, 'null', 'v') AS c, IIF(VECTORPROPERTY(@n, 'Dimensions') IS NULL, 'null', 'v') AS d,
                       IIF(VECTORPROPERTY(@v, 'Nonsense') IS NULL, 'null', 'v') AS e, IIF(VECTORPROPERTY(@v, @p) IS NULL, 'null', 'v') AS f;
                """)).ToString());
    }

    [Fact]
    public async Task Ai_generate_chunks_gives_chunks_of_its_sources_type_never_null_and_no_rows_for_a_null_or_empty_source()
    {
        await server.NeedsAsync(ServerFeature.Chunks);
        // chunk is the source's type made varying, max kept; the others are bigint, bigint and int. SqlClient's describe says each
        // may be NULL, but no case gives a NULL.
        Assert.Equal(
            "chunk varchar(20), chunk_order bigint, chunk_offset bigint, chunk_length int",
            await Describe("DECLARE @s varchar(20) = 'abc'; SELECT c.* FROM AI_GENERATE_CHUNKS(SOURCE = @s, CHUNK_TYPE = FIXED, CHUNK_SIZE = 2) AS c"));
        foreach (var (declared, described) in new[] { ("char(5)", "varchar(5)"), ("nchar(10)", "nvarchar(10)"), ("nvarchar(max)", "nvarchar(max)"), ("varchar(max)", "varchar(max)") })
        {
            Assert.Equal(
                $"chunk {described}",
                await Describe($"DECLARE @s {declared} = 'abc'; SELECT c.chunk FROM AI_GENERATE_CHUNKS(SOURCE = @s, CHUNK_TYPE = FIXED, CHUNK_SIZE = 2) AS c"));
        }

        // How many rows each source gives, and how many of their values are NULL: none, in every case. A NULL source, the NULL
        // literal and an empty one give no rows; spaces, a source shorter than a chunk, a chunk of one character, every overlap
        // (none, NULL, 0, 25 and 50 per cent, the most) and surrogate pairs give rows. ENABLE_CHUNK_SET_ID = 1, which ScriptDom doesn't parse,
        // adds chunk_set_id, a bigint, never NULL either.
        const string Counted = "SELECT COUNT(*) AS a, SUM(IIF(c.chunk IS NULL OR c.chunk_order IS NULL OR c.chunk_offset IS NULL OR c.chunk_length IS NULL, 1, 0)) AS b";
        foreach (var (source, options, expected) in new[]
        {
            ("@n", "", "a,b: 0,null"), ("NULL", "", "a,b: 0,null"), ("''", "", "a,b: 0,null"), ("N''", "", "a,b: 0,null"),
            ("'     '", "", "a,b: 2,0"), ("N'  '", "", "a,b: 1,0"), ("'ab'", "", "a,b: 1,0"), ("'abcdefghij'", ", OVERLAP = 25", "a,b: 3,0"),
            ("'abcdefghij'", ", OVERLAP = 0", "a,b: 3,0"), ("'abcdefghij'", ", OVERLAP = NULL", "a,b: 3,0"), ("'abcdefghij'", ", OVERLAP = 50", "a,b: 4,0"),
            ("N'😀😀😀'", "", "a,b: 2,0"), ("REPLICATE(CAST('x' AS varchar(max)), 10000)", "", "a,b: 2500,0"),
        })
        {
            var counted = await Run([], $"DECLARE @n nvarchar(20); {Counted} FROM AI_GENERATE_CHUNKS(SOURCE = {source}, CHUNK_TYPE = FIXED, CHUNK_SIZE = 4{options}) AS c;");
            Assert.Equal((source, options, expected), (source, options, counted.ToString()));
        }

        Assert.Equal(
            "a,b,c: 2,0,1",
            (await Run([], "SELECT COUNT(*) AS a, SUM(IIF(c.chunk_set_id IS NULL, 1, 0)) AS b, MIN(c.chunk_set_id) AS c FROM AI_GENERATE_CHUNKS(SOURCE = 'abcdef', CHUNK_TYPE = FIXED, CHUNK_SIZE = 4, ENABLE_CHUNK_SET_ID = 1) AS c;")).ToString());
        Assert.Equal(
            "chunk varchar(6), chunk_order bigint, chunk_offset bigint, chunk_length int, chunk_set_id bigint",
            await Describe("SELECT c.* FROM AI_GENERATE_CHUNKS(SOURCE = 'abcdef', CHUNK_TYPE = FIXED, CHUNK_SIZE = 4, ENABLE_CHUNK_SET_ID = 1) AS c"));

        // A chunk size of NULL, 0 or less is an error (the NULL literal, of no type it reads, 8116), and so is an overlap past 50 per cent or below 0.
        foreach (var (options, error) in new[] { ("CHUNK_SIZE = @z", 43202), ("CHUNK_SIZE = 0", 43202), ("CHUNK_SIZE = -1", 43202), ("CHUNK_SIZE = 4, OVERLAP = 51", 43201), ("CHUNK_SIZE = 4, OVERLAP = -1", 43201) })
            Assert.Equal((options, error), (options, (await Run([], $"DECLARE @z int; SELECT c.chunk FROM AI_GENERATE_CHUNKS(SOURCE = 'abcdef', CHUNK_TYPE = FIXED, {options}) AS c;")).Error));
    }

    [Fact]
    public async Task Ai_generate_chunks_needs_compatibility_level_170()
    {
        await server.NeedsAsync(ServerFeature.Chunks);
        // Below 170 the server doesn't parse it (102), PREVIEW_FEATURES off or not.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = OFF;", token);
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            outcomes.Add($"{level}: {await Outcome(scratch, "CREATE OR ALTER PROCEDURE dbo.obs_chunks AS SELECT c.chunk FROM AI_GENERATE_CHUNKS(SOURCE = N'abc', CHUNK_TYPE = FIXED, CHUNK_SIZE = 2) AS c;", token)}");
        }

        Assert.Equal(["100: 102", "130: 102", "160: 102", "170: ok"], outcomes);
    }

    [Fact]
    public async Task Ai_generate_chunks_refuses_a_source_that_is_not_a_string()
    {
        await server.NeedsAsync(ServerFeature.Chunks);
        foreach (var source in new[] { "1", "CAST('ab' AS text)", "CAST(N'ab' AS ntext)", "CAST('<a/>' AS xml)", "CAST('[1]' AS json)", "0x0102", "CAST('[1]' AS vector(1))", "CAST(1 AS sql_variant)", "NEWID()" })
            Assert.Equal((source, 8116), (source, (await Run([], $"SELECT c.chunk FROM AI_GENERATE_CHUNKS(SOURCE = {source}, CHUNK_TYPE = FIXED, CHUNK_SIZE = 4) AS c;")).Error));
    }

    [Fact]
    public async Task Ai_generate_embeddings_is_json_and_compiles_without_calling_its_model()
    {
        await server.NeedsAsync(ServerFeature.ExternalModels);
        // In a database of its own, an external model that points at nothing on the test server's own host. Nothing here calls it:
        // the query is described and compiled, with TOP (0), and the server's settings are read, never changed. REST endpoints
        // stay off server-wide, as the server has them.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = OFF;", token);
        await scratch.ExecuteAsync("CREATE EXTERNAL MODEL obs_toy_model WITH (LOCATION = 'https://localhost:9/embed', API_FORMAT = 'OpenAI', MODEL_TYPE = EMBEDDINGS, MODEL = 'toy');", token);
        Assert.Equal(
            "0|json|1",
            await Text(scratch, "SELECT CAST(value_in_use AS varchar(5)) FROM sys.configurations WHERE name = N'external rest endpoint enabled';", token)
            + "|" + await Text(scratch, "SELECT system_type_name FROM sys.dm_exec_describe_first_result_set(N'SELECT AI_GENERATE_EMBEDDINGS(N''x'' USE MODEL obs_toy_model) AS e', NULL, 0);", token)
            + "|" + await Text(scratch, "SELECT CAST(is_nullable AS varchar(1)) FROM sys.dm_exec_describe_first_result_set(N'SELECT AI_GENERATE_EMBEDDINGS(N''x'' USE MODEL obs_toy_model) AS e', NULL, 0);", token));

        // Stored, it is json; at every compatibility level from 100 it compiles, PREVIEW_FEATURES off.
        await scratch.ExecuteAsync("SELECT TOP (0) AI_GENERATE_EMBEDDINGS(N'x' USE MODEL obs_toy_model) AS e INTO dbo.obs_embedding;", token);
        Assert.Equal("json", await Text(scratch, "SELECT TYPE_NAME(c.user_type_id) FROM sys.columns AS c WHERE c.object_id = OBJECT_ID(N'dbo.obs_embedding');", token));
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            outcomes.Add($"{level}: {await Outcome(scratch, "CREATE OR ALTER PROCEDURE dbo.obs_embed AS SELECT TOP (0) AI_GENERATE_EMBEDDINGS(N'x' USE MODEL obs_toy_model) AS e;", token)}");
        }

        Assert.Equal(["100: ok", "130: ok", "160: ok", "170: ok"], outcomes);
        Assert.Equal("15151", await Outcome(scratch, "SELECT TOP (0) AI_GENERATE_EMBEDDINGS(N'x' USE MODEL obs_no_model) AS e;", token));
        await scratch.ExecuteAsync("DROP PROCEDURE dbo.obs_embed; DROP EXTERNAL MODEL obs_toy_model;", token);
    }

    /// <summary>The first value a query in a test's own database gives, as text.</summary>
    private static async Task<string> Text(ScratchDatabase scratch, string query, CancellationToken token)
    {
        await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = new Microsoft.Data.SqlClient.SqlCommand(query, connection);
#pragma warning restore CA2100
        return Convert.ToString(await command.ExecuteScalarAsync(token), System.Globalization.CultureInfo.InvariantCulture) ?? "null";
    }

    /// <summary>Whether a batch runs in a test's own database: <c>ok</c>, or the number of the error it gives.</summary>
    private static async Task<string> Outcome(ScratchDatabase scratch, string batch, CancellationToken token)
    {
        try
        {
            await scratch.ExecuteAsync(batch, token);
            return "ok";
        }
        catch (Microsoft.Data.SqlClient.SqlException error)
        {
            return error.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}

using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// <c>vector(n)</c> values (decision 0184): JSON text holding an array of exactly n non-null <c>real</c> numbers where a rowset
/// carries one, and that array, live, where <c>FOR JSON</c> or a constructor nests one. n is the declared type's. A procedure's
/// parameter of the type is the same JSON text, its items held to the range the server keeps (decision 0188). Each claim rests on
/// an observation in the differential tests' <c>VectorObservationTests</c> or <c>VectorParameterObservationTests</c>, named where
/// it matters.
/// </summary>
public class VectorTests
{
    private const string Tables = """
        CREATE TABLE shop.product (
            product_id int NOT NULL PRIMARY KEY, name nvarchar(40) NOT NULL, place vector(3) NOT NULL, hint vector(5) NULL,
            spec varchar(100) NULL);
        GO
        """;

    private static IrDocument Procedure(string body) =>
        InferProcedure.Infer("shop.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS\n{body}"));

    private static IrDocument Procedure(string parameters, string body) =>
        InferProcedure.Infer("shop.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p {parameters} AS\n{body}"));

    /// <summary>
    /// What a vector's type is: <c>text n</c> for JSON text holding n reals, <c>live n</c> for the array itself, <c>unknown</c> with
    /// the reason's detail, or the type as it is for anything else.
    /// </summary>
    private static string Typed(IrDocument doc, IrField field) => field.Type switch
    {
        IrJsonText { Content: IrArray array } => "text " + Dimensions(array),
        IrArray array => "live " + Dimensions(array),
        IrUnknownType => "unknown: " + string.Join("; ", doc.Unknowns.Where(u => u.Path.EndsWith("." + field.Name, StringComparison.Ordinal)).Select(u => u.Detail)),
        var other => other.ToString(),
    };

    private static string Typed(IrDocument doc, string name) => Typed(doc, Field(doc, name));

    /// <summary>The number of items, asserting the array is one a vector is: exactly that many reals, none null.</summary>
    private static string Dimensions(IrArray array)
    {
        var item = Assert.IsType<IrScalar>(array.Items);
        Assert.Equal((IrScalarKind.Number, IrFormat.Float, "real"), (item.Kind, item.Format, item.Sql));
        Assert.Empty(array.ItemsNullableBecause);
        Assert.Equal(array.MinItems, array.MaxItems);
        return array.MinItems?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?";
    }

    /// <summary>The fields of the JSON object a <c>FOR JSON PATH, WITHOUT_ARRAY_WRAPPER</c> subquery's text holds.</summary>
    private static IReadOnlyList<IrField> Nested(IrDocument doc, string name) =>
        Fields(doc, Assert.IsType<IrJsonText>(Field(doc, name).Type).Content!);

    [Fact]
    public void A_vector_column_is_json_text_of_its_declared_number_of_reals_null_only_where_the_column_may_be()
    {
        // A_vector_reaches_the_driver_as_json_text_of_its_dimensions_finite_reals_and_nests_as_an_array.
        var doc = Procedure("SELECT p.place, p.hint FROM shop.product AS p;");

        Assert.Equal("text 3", Typed(doc, "place"));
        Assert.Equal("text 5", Typed(doc, "hint"));
        Assert.Empty(Field(doc, "place").NullableBecause);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "hint"));
    }

    [Fact]
    public void A_vector_variable_has_its_declared_dimensions_whatever_its_text_holds()
    {
        var doc = Procedure("DECLARE @v vector(4) = '[1,2,3,4]', @w vector(2); SELECT @v AS v, @w AS w;");

        Assert.Equal("text 4", Typed(doc, "v"));
        Assert.Equal("text 2", Typed(doc, "w"));
        Assert.Equal([IrNullRule.Variable], Rules(doc, "w"));
    }

    [Fact]
    public void A_conversion_to_a_vector_has_the_target_s_dimensions_and_only_the_try_forms_may_fail_to_null()
    {
        // A_conversion_to_a_vector_is_an_error_for_text_that_is_not_one_and_null_under_try_cast.
        var doc = Procedure("""
            SELECT CAST(p.spec AS vector(3)) AS a, CONVERT(vector(2), N'[1,2]') AS b, TRY_CAST(p.spec AS vector(3)) AS c,
                   TRY_CONVERT(vector(3), p.name) AS d, CAST(p.place AS vector(3)) AS e
            FROM shop.product AS p;
            """);

        Assert.Equal("text 3", Typed(doc, "a"));
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "a"));
        Assert.Equal("text 2", Typed(doc, "b"));
        Assert.Empty(Field(doc, "b").NullableBecause);
        Assert.Equal("text 3", Typed(doc, "c"));
        Assert.Contains(IrNullRule.FailedConversion, Rules(doc, "c"));
        Assert.Equal([IrNullRule.FailedConversion], Rules(doc, "d"));
        Assert.Equal("text 3", Typed(doc, "e"));
        Assert.Empty(Field(doc, "e").NullableBecause);
    }

    [Fact]
    public void A_vector_converted_to_json_keeps_its_items_only_where_an_overflow_is_an_error()
    {
        // A_vector_converts_to_text_or_json_and_to_nothing_else: json writes each item as a decimal, and an item past that range is
        // an error by default but left out with ANSI_WARNINGS and ARITHABORT off.
        const string Body = "SELECT CAST(p.place AS json) AS j FROM shop.product AS p;";
        var on = InferProcedure.Infer("shop.p", new SessionOptions(AnsiWarnings: true), ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS\n{Body}"));
        var unknown = Procedure(Body);

        Assert.Equal("text 3", Typed(on, "j"));
        var array = Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(unknown, "j").Type).Content);
        Assert.Equal((null, 3), (array.MinItems, array.MaxItems));
        Assert.Empty(array.ItemsNullableBecause);
    }

    [Fact]
    public void A_conversion_the_server_refuses_to_or_from_a_vector_is_not_typed_as_one()
    {
        // A_conversion_to_a_vector_is_an_error_for_text_that_is_not_one_and_null_under_try_cast and
        // A_vector_converts_to_text_or_json_and_to_nothing_else: an int is refused (529), and so is a vector to int.
        // The server creates no procedure with either.
        foreach (var (cast, types) in new[] { ("CAST(p.product_id AS vector(3))", "int to vector(3)"), ("CAST(p.place AS int)", "vector(3) to int") })
        {
            var doc = Procedure($"SELECT {cast} AS a, 5 AS five FROM shop.product AS p;");
            Assert.Null(doc.Objects[0].Results);
            Assert.Contains($"{cast} converts {types}, which SQL Server refuses (error 529)", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_vector_nests_as_a_live_array_in_for_json_and_the_constructors()
    {
        // A_vector_reaches_the_driver_as_json_text_of_its_dimensions_finite_reals_and_nests_as_an_array.
        var doc = Procedure("""
            DECLARE @v vector(3) = '[1,2,3]';
            SELECT (SELECT p.place AS place, p.hint AS hint, @v AS v FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j,
                   JSON_OBJECT('place': p.place) AS o
            FROM shop.product AS p;
            """);

        var nested = Nested(doc, "j");
        Assert.Equal("live 3", Typed(doc, Assert.Single(nested, f => f.Name == "place")));
        Assert.Equal("live 5", Typed(doc, Assert.Single(nested, f => f.Name == "hint")));
        Assert.Equal("live 3", Typed(doc, Assert.Single(nested, f => f.Name == "v")));
        Assert.Equal("live 3", Typed(doc, Assert.Single(Nested(doc, "o"), f => f.Name == "place")));
    }

    [Fact]
    public void A_vector_read_through_a_derived_table_or_a_table_variable_keeps_its_dimensions()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (place vector(3) NOT NULL);
            INSERT INTO @t (place) SELECT p.place FROM shop.product AS p;
            SELECT d.place AS a, t.place AS b FROM (SELECT p.place FROM shop.product AS p) AS d CROSS JOIN @t AS t;
            """);

        Assert.Equal("text 3", Typed(doc, "a"));
        Assert.Equal("text 3", Typed(doc, "b"));
    }

    [Fact]
    public void A_procedure_s_vector_parameter_is_json_text_of_its_dimensions_reals_each_within_the_range_the_server_keeps()
    {
        // Decision 0188. The server refuses text of other dimensions (42204), an item that isn't a number (13670) and one that
        // rounds past real's range (42241), and rounds any other number to the nearest real; the largest double it keeps is
        // 2^128 - 2^103 - 2^75 (VectorParameterObservationTests). A read of the parameter in the body is a vector, as before.
        var doc = Procedure("@near vector(3), @far vector(1998) = NULL", "SELECT @near AS near;");

        var parameters = doc.Objects[0].Parameters;
        Assert.All(parameters, p => Assert.Null(p.JsonContent));
        Assert.Equal(["3", "1998"], parameters.Select(p => Dimensions(Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(p.Type).Content))));
        var item = Assert.IsType<IrScalar>(((IrArray)((IrJsonText)parameters[0].Type).Content!).Items);
        var from = new IrFactSource(IrFactSourceKind.Type, "real");
        Assert.Equal(new IrBound("-340282356779733623858607532500980858880", true, from), item.Facets?.Min);
        Assert.Equal(new IrBound("340282356779733623858607532500980858880", true, from), item.Facets?.Max);
        Assert.Equal((false, true), (parameters[0].HasDefault, parameters[1].HasDefault));
        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.Contains("vector", StringComparison.Ordinal));
        Assert.Equal("text 3", Typed(doc, "near"));
    }

    [Theory]
    [InlineData(100, "340282346638528859811704183484516925440")]
    [InlineData(110, "340282346638528859811704183484516925440")]
    [InlineData(120, "340282346638528859811704183484516925440")]
    [InlineData(130, "340282356779733623858607532500980858880")]
    [InlineData(150, "340282356779733623858607532500980858880")]
    [InlineData(170, "340282356779733623858607532500980858880")]
    [InlineData(null, "340282356779733623858607532500980858880")]
    public void A_vector_parameter_s_items_are_bounded_by_real_s_greatest_at_a_level_known_to_be_below_130(int? level, string greatest)
    {
        // At 100 to 120 the server refuses an item whose double is past real's greatest (42241), the next double up included; from
        // 130 it keeps one that rounds to it (VectorParameterObservationTests, decision 0231). Where the level isn't known the
        // bound stays 130's: a number between the two is then refused at a lower level, an error and never a wrong value. A table
        // type's vector column takes the same.
        (string, string)[] files =
        [
            ("tables.sql", Tables + "\nCREATE TYPE shop.probes AS TABLE (id int NOT NULL, probe vector(3) NULL);\nGO\n"),
            ("p.sql", "CREATE PROCEDURE shop.p @probes shop.probes READONLY, @near vector(3) AS\nSELECT q.id FROM @probes AS q;"),
        ];
        var doc = level is { } known ? InferProcedure.InferAtLevel(known, files) : InferProcedure.Infer("shop.p", files);

        var parameters = doc.Objects[0].Parameters;
        var row = doc.Types[Assert.IsType<IrRef>(Assert.IsType<IrArray>(parameters[0].Type).Items).Name];
        var from = new IrFactSource(IrFactSourceKind.Type, "real");
        foreach (var type in new[] { parameters[1].Type, row.Fields[1].Type })
        {
            var item = Assert.IsType<IrScalar>(((IrArray)((IrJsonText)type).Content!).Items);
            Assert.Equal(new IrBound("-" + greatest, true, from), item.Facets?.Min);
            Assert.Equal(new IrBound(greatest, true, from), item.Facets?.Max);
        }
    }

    [Fact]
    public void A_vector_result_keeps_no_range_on_its_items()
    {
        // The range is a check on what a caller sends; a result's items are whatever the server stored, and decision 0184's claim is kept.
        var doc = Procedure("@near vector(3)", "SELECT @near AS near, p.place FROM shop.product AS p;");

        Assert.All(["near", "place"], name => Assert.Null(((IrScalar)((IrArray)((IrJsonText)Field(doc, name).Type).Content!).Items).Facets?.Max));
    }

    [Fact]
    public void A_vector_output_parameter_is_the_same_json_text()
    {
        var doc = Procedure("@near vector(2) OUTPUT", "SET @near = '[1,2]';");

        Assert.Equal("2", Dimensions(Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Assert.Single(doc.Objects[0].Parameters).Type).Content)));
    }

    [Fact]
    public void A_table_valued_parameter_with_a_vector_column_takes_rows_of_the_json_text_a_vector_parameter_is()
    {
        // The server takes the column's rows as text with a parameter's refusals, then 8061 (TableTypeJsonObservationTests), so the
        // column is typed as the parameter is (decision 0196).
        var doc = InferProcedure.Infer(
            "shop.p",
            ("tables.sql", Tables + "\nCREATE TYPE shop.probes AS TABLE (id int NOT NULL, probe vector(3) NULL);\nGO\n"),
            ("p.sql", "CREATE PROCEDURE shop.p @probes shop.probes READONLY, @near vector(3) AS\nSELECT q.id FROM @probes AS q;"));

        var parameters = doc.Objects[0].Parameters;
        var row = doc.Types[Assert.IsType<IrRef>(Assert.IsType<IrArray>(parameters[0].Type).Items).Name];
        Assert.Equal(parameters[1].Type, row.Fields[1].Type);
        Assert.Equal("3", Dimensions(Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(row.Fields[1].Type).Content)));
        Assert.Empty(doc.Unknowns);
    }

    [Fact]
    public void A_vector_of_float16_stays_unknown_as_a_parameter_too()
    {
        var doc = Procedure("@near vector(3, float16)", "SELECT 1 AS one;");

        Assert.IsType<IrUnknownType>(Assert.Single(doc.Objects[0].Parameters).Type);
    }

    [Theory]
    [InlineData("VECTOR_DISTANCE('euclidean', p.place, p.place)", true)]
    [InlineData("VECTOR_DISTANCE('dot', p.place, p.place)", true)]
    [InlineData("VECTOR_DISTANCE('cosine', p.place, p.place)", false)]
    [InlineData("VECTOR_DISTANCE('COSINE', p.place, p.place)", false)]
    [InlineData("VECTOR_DISTANCE('cosine  ', p.place, p.place)", false)]
    [InlineData("VECTOR_DISTANCE(@metric, p.place, p.place)", true)]
    [InlineData("VECTOR_NORM(p.place, 'norm1')", true)]
    [InlineData("VECTOR_NORM(p.place, 'norm2')", true)]
    [InlineData("VECTOR_NORM(p.place, 'NormInf')", false)]
    public void A_vector_distance_or_norm_is_a_float_that_overflows_to_null_only_for_a_metric_or_norm_that_sums(string call, bool overflows)
    {
        // Vector_distance_and_vector_norm_are_float_and_overflow_past_real_only_where_they_sum.
        var doc = Procedure($"DECLARE @metric varchar(10) = 'dot'; SELECT {call} AS d FROM shop.product AS p;");

        var scalar = Assert.IsType<IrScalar>(Field(doc, "d").Type);
        Assert.Equal((IrScalarKind.Number, "float"), (scalar.Kind, scalar.Sql));
        Assert.Equal(overflows, Rules(doc, "d").Contains(IrNullRule.ArithmeticOverflow));
        Assert.DoesNotContain(IrNullRule.NullableColumn, Rules(doc, "d"));
    }

    [Fact]
    public void A_vector_function_is_null_where_a_vector_or_its_metric_may_be()
    {
        // The_vector_functions_are_null_only_for_a_null_argument.
        var doc = Procedure("""
            DECLARE @norm varchar(10);
            SELECT VECTOR_DISTANCE('cosine', p.hint, p.hint) AS a, VECTOR_NORM(p.place, @norm) AS b,
                VECTOR_NORMALIZE(p.place, 'norminf') AS c, VECTOR_NORMALIZE(p.hint, 'norminf') AS d,
                VECTOR_DISTANCE('cosine', p.place, NULL) AS e, VECTOR_NORM(NULL, 'norminf') AS f
            FROM shop.product AS p;
            """);

        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "a"));
        Assert.Contains(IrNullRule.Variable, Rules(doc, "b"));
        Assert.Empty(Field(doc, "c").NullableBecause);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "d"));
        Assert.Equal([IrNullRule.NullLiteral], Rules(doc, "e"));
        Assert.Equal([IrNullRule.NullLiteral], Rules(doc, "f"));
    }

    [Fact]
    public void A_null_metric_or_norm_literal_makes_a_vector_function_null_whether_or_not_an_overflow_is_an_error()
    {
        // The_vector_functions_are_null_only_for_a_null_argument: the NULL literal as the metric or the norm gives NULL. Where an
        // overflow is an error, that is the one reason; by default the overflow reason joins it.
        const string Body = """
            SELECT VECTOR_NORM(p.place, NULL) AS a, VECTOR_DISTANCE(NULL, p.place, p.place) AS b, VECTOR_NORMALIZE(p.place, NULL) AS c
            FROM shop.product AS p;
            """;
        var on = InferProcedure.Infer("shop.p", new SessionOptions(AnsiWarnings: true), ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS\n{Body}"));
        var unknown = Procedure(Body);

        foreach (var name in new[] { "a", "b", "c" })
        {
            Assert.Equal((name, "NullLiteral"), (name, string.Join(" ", Rules(on, name))));
            Assert.Equal((name, "ArithmeticOverflow NullLiteral"), (name, string.Join(" ", Rules(unknown, name).Select(r => r.ToString()).Order(StringComparer.Ordinal))));
        }
    }

    [Theory]
    [InlineData("VECTOR_NORMALIZE(p.place, 'norm2')", "text 3", true)]
    [InlineData("VECTOR_NORMALIZE(p.hint, 'NORMINF')", "text 5", false)]
    [InlineData("VECTOR_NORMALIZE(CAST(p.spec AS vector(7)), 'norm1')", "text 7", true)]
    public void A_vector_scaled_by_its_norm_keeps_its_argument_s_dimensions(string call, string typed, bool overflows)
    {
        // A_vector_scaled_by_its_norm_keeps_its_dimensions_and_a_zero_vector_stays_zero.
        var doc = Procedure($"SELECT {call} AS v FROM shop.product AS p;");

        Assert.Equal(typed, Typed(doc, "v"));
        Assert.Equal(overflows, Rules(doc, "v").Contains(IrNullRule.ArithmeticOverflow));
    }

    [Fact]
    public void Vectorproperty_is_sql_variant_and_stays_unknown()
    {
        var doc = Procedure("SELECT VECTORPROPERTY(p.place, 'Dimensions') AS d FROM shop.product AS p;");

        Assert.IsType<IrUnknownType>(Field(doc, "d").Type);
        Assert.Contains(doc.Unknowns, u => u.Reason == IrUnknownReason.UnsupportedSqlType && u.Detail.Contains("sql_variant", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("VECTOR_DISTANCE('cosine', p.place, p.spec)", "varchar(100) as argument 3", 8116)]
    [InlineData("VECTOR_DISTANCE(1, p.place, p.place)", "int as argument 1", 8116)]
    [InlineData("VECTOR_NORM(p.spec, 'norm2')", "varchar(100) as argument 1", 8116)]
    [InlineData("VECTOR_NORM(p.place, CAST(p.spec AS varchar(max)))", "varchar(max) as argument 2", 8116)]
    [InlineData("VECTOR_NORMALIZE(p.product_id, 'norm2')", "int as argument 1", 8116)]
    public void A_procedure_with_a_vector_function_of_another_type_is_not_typed(string call, string given, int error) =>
        // The_vector_functions_refuse_what_is_not_a_vector_vectors_of_two_dimensions_and_a_metric_they_do_not_know.
        AssertRefused(Procedure($"SELECT {call} AS v, 5 AS five FROM shop.product AS p;"), call, given, error);

    [Theory]
    [InlineData("VECTOR_DISTANCE('cosine', p.place, p.hint)")]
    [InlineData("VECTOR_DISTANCE('manhattan', p.place, p.place)")]
    [InlineData("VECTOR_NORM(p.place, 'norm3')")]
    [InlineData("VECTOR_NORM(p.place, 'norm2 ')")]
    [InlineData("VECTOR_NORMALIZE(NULL, 'norm2')")]
    public void A_vector_function_call_the_server_refuses_is_not_typed(string call)
    {
        // The_vector_functions_refuse_what_is_not_a_vector_vectors_of_two_dimensions_and_a_metric_they_do_not_know.
        var doc = Procedure($"SELECT {call} AS v FROM shop.product AS p;");

        Assert.IsType<IrUnknownType>(Field(doc, "v").Type);
    }

    /// <summary>A scalar field's SQL type, with <c>?</c> after it where it may be NULL.</summary>
    private static string Sql(IrDocument doc, string name)
    {
        var field = Field(doc, name);
        return Assert.IsType<IrScalar>(field.Type).Sql + (field.NullableBecause.Count == 0 ? "" : "?");
    }

    [Fact]
    public void Ai_generate_chunks_gives_chunks_of_the_source_s_type_varying_and_columns_never_null()
    {
        // Ai_generate_chunks_gives_chunks_of_its_sources_type_never_null_and_no_rows_for_a_null_or_empty_source.
        var doc = Procedure("""
            SELECT c.chunk, c.chunk_order, c.chunk_offset, c.chunk_length, s.chunk AS spec_chunk, f.chunk AS fixed_chunk,
                   l.chunk AS literal_chunk, i.chunk AS max_chunk
            FROM shop.product AS p
            CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = p.name, CHUNK_TYPE = FIXED, CHUNK_SIZE = 10) AS c
            CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = p.spec, CHUNK_TYPE = FIXED, CHUNK_SIZE = 10, OVERLAP = 50) AS s
            CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = CAST(p.name AS nchar(12)), CHUNK_TYPE = FIXED, CHUNK_SIZE = 5) AS f
            CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = 'some text', CHUNK_TYPE = FIXED, CHUNK_SIZE = 4) AS l
            CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = CAST(p.spec AS varchar(max)), CHUNK_TYPE = FIXED, CHUNK_SIZE = 4) AS i;
            """);

        Assert.Equal(
            ["nvarchar(40)", "bigint", "bigint", "int", "varchar(100)", "nvarchar(12)", "varchar(9)", "varchar(max)"],
            Fields(doc).Select(f => Sql(doc, f.Name!)));
    }

    [Theory]
    [InlineData("p.product_id")]
    [InlineData("NULL")]
    [InlineData("CAST(p.spec AS xml)")]
    [InlineData("CAST(p.spec AS json)")]
    [InlineData("p.place")]
    public void Ai_generate_chunks_of_a_source_the_server_refuses_is_not_typed(string source)
    {
        // Ai_generate_chunks_refuses_a_source_that_is_not_a_string.
        var doc = Procedure($"SELECT c.chunk FROM shop.product AS p CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = {source}, CHUNK_TYPE = FIXED, CHUNK_SIZE = 4) AS c;");

        Assert.IsType<IrUnknownType>(Field(doc, "chunk").Type);
    }

    [Fact]
    public void Ai_generate_embeddings_is_json_text_of_unknown_content_that_may_be_null()
    {
        // Ai_generate_embeddings_is_json_and_compiles_without_calling_its_model.
        var doc = Procedure("SELECT AI_GENERATE_EMBEDDINGS(p.name USE MODEL toy_model) AS e FROM shop.product AS p;");

        var text = Assert.IsType<IrJsonText>(Field(doc, "e").Type);
        Assert.Null(text.Content);
        Assert.Equal([IrNullRule.FunctionResult], Rules(doc, "e"));
    }

    [Theory]
    [InlineData(160, false)]
    [InlineData(170, true)]
    public void Ai_generate_chunks_is_unknown_in_a_project_whose_level_is_below_170(int level, bool typed)
    {
        // Ai_generate_chunks_needs_compatibility_level_170: below it SQL Server doesn't parse the call.
        using var dir = new TempDirectory();
        dir.File("db/tables.sql", Tables);
        dir.File("db/p.sql", "CREATE PROCEDURE shop.p AS\nSELECT c.chunk FROM shop.product AS p CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = p.name, CHUNK_TYPE = FIXED, CHUNK_SIZE = 4) AS c;");
        var project = dir.File("db/db.sqlproj", $"""
            <Project Sdk="Microsoft.Build.Sql/2.3.0">
              <PropertyGroup>
                <Name>db</Name>
                <DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP>
                <CompatibilityMode>{level}</CompatibilityMode>
              </PropertyGroup>
            </Project>
            """);
        var loaded = SqlProject.LoadProject(project, []);
        Assert.Empty(loaded.Diagnostics);
        var doc = loaded.Infer(loaded.Procedures).Expected();

        if (typed)
            Assert.Equal("nvarchar(40)", Sql(doc, "chunk"));
        else
            Assert.Contains(doc.Unknowns, u => u.Object == "shop.p" && u.Path == "results" && u.Detail.Contains("AI_GENERATE_CHUNKS needs compatibility level 170", StringComparison.Ordinal) && u.Detail.Contains("so the procedure cannot be created", StringComparison.Ordinal));
    }
}


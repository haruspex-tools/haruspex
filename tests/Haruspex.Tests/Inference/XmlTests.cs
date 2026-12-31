using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// XML values (decision 0133): the types that hold them, their conversions, and their methods, each a scalar of kind <c>xml</c>
/// with no facets, or what a method gives. Each type and reason to be null rests on an observation in the differential tests'
/// <c>XmlObservationTests</c>, named where it matters.
/// </summary>
public class XmlTests
{
    private const string Tables = """
        CREATE TABLE shop.product (
            product_id int NOT NULL PRIMARY KEY, name nvarchar(40) NOT NULL, spec xml NOT NULL, notes xml NULL);
        GO
        """;

    private static IrDocument Procedure(string body) =>
        InferProcedure.Infer("shop.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS\n{body}"));

    private static IrDocument Procedure(string parameters, string body) =>
        InferProcedure.Infer("shop.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p {parameters} AS\n{body}"));

    /// <summary>The field's kind and SQL type (<c>xml xml</c>), or <c>unknown</c> with the reason's detail.</summary>
    private static string Typed(IrDocument doc, string name) => Field(doc, name).Type switch
    {
        IrScalar scalar => $"{IrWireNames.Of(scalar.Kind)} {scalar.Sql}",
        IrUnknownType => "unknown: " + string.Join("; ", doc.Unknowns.Where(u => u.Path.EndsWith("." + name, StringComparison.Ordinal)).Select(u => u.Detail)),
        var other => other.ToString(),
    };

    // ---- the type --------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_xml_column_is_xml_with_no_facets_null_only_where_it_may_be()
    {
        // An_xml_column_is_null_only_where_it_is_and_an_empty_instance_is_not.
        var doc = Procedure("SELECT p.spec, p.notes FROM shop.product AS p;");

        Assert.Equal("xml xml", Typed(doc, "spec"));
        Assert.Equal("xml xml", Typed(doc, "notes"));
        Assert.Null(Assert.IsType<IrScalar>(Field(doc, "spec").Type).Facets);
        Assert.Empty(Field(doc, "spec").NullableBecause);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "notes"));
    }

    [Fact]
    public void An_xml_parameter_and_variable_are_xml()
    {
        var doc = Procedure("@draft xml", "DECLARE @copy xml = @draft; SELECT @draft AS draft, @copy AS copy;");

        Assert.Equal(IrScalarKind.Xml, Assert.IsType<IrScalar>(Assert.Single(doc.Objects[0].Parameters).Type).Kind);
        Assert.Equal("xml xml", Typed(doc, "draft"));
        Assert.Equal("xml xml", Typed(doc, "copy"));
    }

    // ---- conversions -----------------------------------------------------------------------------------------------------

    [Fact]
    public void A_conversion_to_or_from_xml_is_null_only_when_its_operand_is()
    {
        // A_conversion_to_xml_is_null_only_for_null_and_try_forms_also_for_text_that_is_not_xml, and
        // A_conversion_to_or_from_xml_fails_rather_than_giving_null_even_under_the_callers_options: no overflow reason.
        var doc = Procedure("""
            SELECT CAST(p.name AS xml) AS a, CONVERT(xml, N'<a/>', 1) AS b, CAST(p.spec AS nvarchar(10)) AS c,
                   CAST(p.notes AS nvarchar(max)) AS d
            FROM shop.product AS p;
            """);

        Assert.Equal("xml xml", Typed(doc, "a"));
        Assert.Empty(Field(doc, "a").NullableBecause);
        Assert.Empty(Field(doc, "b").NullableBecause);
        Assert.Equal("string nvarchar(10)", Typed(doc, "c"));
        Assert.Empty(Field(doc, "c").NullableBecause);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "d"));
    }

    [Fact]
    public void Try_cast_and_try_convert_to_or_from_xml_may_be_null()
    {
        var doc = Procedure("SELECT TRY_CAST(p.name AS xml) AS a, TRY_CONVERT(nvarchar(3), p.spec) AS b FROM shop.product AS p;");

        Assert.Equal([IrNullRule.FailedConversion], Rules(doc, "a"));
        Assert.Equal([IrNullRule.FailedConversion], Rules(doc, "b"));
    }

    [Fact]
    public void Text_beside_xml_is_xml_with_no_facets()
    {
        // Text_beside_xml_takes_xml_by_precedence: a literal's value set and length don't survive being parsed as XML.
        var doc = Procedure("""
            SELECT CASE WHEN p.product_id = 1 THEN p.spec ELSE N'<none/>' END AS a, ISNULL(p.notes, N'<none/>') AS b,
                   COALESCE(p.notes, p.spec) AS c
            FROM shop.product AS p;
            """);

        Assert.Equal("xml xml", Typed(doc, "a"));
        Assert.Null(Assert.IsType<IrScalar>(Field(doc, "a").Type).Facets);
        Assert.Empty(Field(doc, "b").NullableBecause);
        Assert.Empty(Field(doc, "c").NullableBecause);
    }

    [Fact]
    public void What_compares_xml_is_unknown()
    {
        // Xml_can_t_be_compared_so_min_max_nullif_and_string_agg_of_it_are_refused.
        AssertRefused(Procedure("SELECT MAX(p.spec) AS a, COUNT(*) AS n FROM shop.product AS p;"), "MAX(p.spec)", "xml", 8117);
        AssertRefused(Procedure("SELECT STRING_AGG(p.spec, ',') AS a, COUNT(*) AS n FROM shop.product AS p;"), "STRING_AGG(p.spec, ',')", "xml as argument 1", 8116);

        var refused = Procedure("SELECT 1 AS one, NULLIF(p.spec, p.spec) AS b FROM shop.product AS p;");
        Assert.Null(refused.Objects[0].Results);
        Assert.Contains("which SQL Server refuses (error 305)", Assert.Single(refused.Unknowns).Detail, StringComparison.Ordinal);
    }

    // ---- methods ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Value_is_its_type_argument_s_type_and_always_nullable()
    {
        // Xml_value_is_its_type_arguments_type_and_null_where_the_path_finds_no_node: over a column never null too.
        var doc = Procedure("""
            SELECT p.spec.value('(/spec/@weight)[1]', 'decimal(9,2)') AS weight, p.spec.value('(/spec/@code)[1]', N'nvarchar') AS code
            FROM shop.product AS p;
            """);

        Assert.Equal("number decimal(9,2)", Typed(doc, "weight"));
        Assert.Equal([IrNullRule.XmlValue], Rules(doc, "weight"));
        Assert.Equal("string nvarchar(1)", Typed(doc, "code"));
        Assert.Equal(1, Assert.IsType<IrScalar>(Field(doc, "code").Type).Facets?.Length?.Value);
        Assert.Equal([IrNullRule.XmlValue], Rules(doc, "code"));
    }

    [Theory]
    [InlineData("SELECT p.spec.value('(/spec/@weight)[1]', 'int') AS a FROM shop.product AS p WHERE p.spec.exist('/spec/@weight') = 1;")]
    [InlineData("SELECT CASE WHEN p.spec.exist('(/spec/@weight)[1]') = 1 THEN p.spec.value('(/spec/@weight)[1]', 'int') ELSE 0 END AS a FROM shop.product AS p;")]
    [InlineData("SELECT p.spec.value('(/spec/@weight)[1]', 'int') AS a FROM shop.product AS p WHERE p.spec.value('(/spec/@weight)[1]', 'int') IS NOT NULL;")]
    public void Value_is_nullable_even_where_its_path_is_guarded(string body)
    {
        // No proof that a path finds a node is modelled, so a guard by exist(), or by the same value() tested for NULL, proves nothing.
        var doc = Procedure(body);

        Assert.Contains(IrNullRule.XmlValue, Rules(doc, "a"));
    }

    [Fact]
    public void Value_of_a_variable_or_an_expression_is_typed_too()
    {
        var doc = Procedure("@draft xml", "SELECT @draft.value('(/a)[1]', 'int') AS a, CAST(N'<a>1</a>' AS xml).value('(/a)[1]', 'bigint') AS b;");

        Assert.Equal("number int", Typed(doc, "a"));
        Assert.Equal("number bigint", Typed(doc, "b"));
        Assert.Equal([IrNullRule.XmlValue], Rules(doc, "b"));
    }

    [Fact]
    public void A_column_named_alone_before_a_method_is_the_column()
    {
        // A_method_of_a_column_named_as_a_schema_with_a_function_of_that_name_is_refused_as_ambiguous: spec.value is the column's.
        var doc = Procedure("SELECT spec.value('(/a)[1]', 'int') AS a FROM shop.product;");

        Assert.Equal("number int", Typed(doc, "a"));
    }

    // An_xml_method_s_name_is_matched_exactly_in_lower_case, in the three below.
    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "spec.value('(/a)[1]', 'int')", "number int")]
    [InlineData("Latin1_General_100_CI_AS", "spec.[value]('(/a)[1]', 'int')", "number int")]
    [InlineData("Latin1_General_100_CI_AS", "spec.Value('(/a)[1]', 'int')", "string nvarchar(7)")]
    [InlineData("Latin1_General_100_CI_AS", "spec.VALUE('(/a)[1]', 'int')", "string nvarchar(7)")]
    [InlineData("Latin1_General_100_CI_AS", "spec.[Value]('(/a)[1]', 'int')", "string nvarchar(7)")]
    [InlineData("Latin1_General_100_CS_AS", "spec.Value('(/a)[1]', 'int')", "string nvarchar(7)")]
    [InlineData("Latin1_General_100_CI_AS", "spec.Exist('/a')", "number int")]
    [InlineData("Latin1_General_100_CI_AS", "spec.Query('/a')", "number int")]
    [InlineData("Latin1_General_100_CI_AS", "spec.nodes('/a')", "number int")]
    public void A_call_beside_a_column_is_the_function_s_where_no_method_has_that_exact_name(string collation, string call, string type)
    {
        Assert.All((string[])["shop.product", "(SELECT spec FROM shop.product) AS d"], from =>
        {
            var doc = InferProcedure.InferUnder(collation, "shop.p", ("tables.sql", Tables),
                ("f.sql", """
                    CREATE SCHEMA spec;
                    GO
                    CREATE FUNCTION spec.Value (@a varchar(20), @b varchar(20)) RETURNS nvarchar(7) AS BEGIN RETURN N'x'; END
                    GO
                    CREATE FUNCTION spec.Exist (@a varchar(20)) RETURNS int AS BEGIN RETURN 1; END
                    GO
                    CREATE FUNCTION spec.Query (@a varchar(20)) RETURNS int AS BEGIN RETURN 1; END
                    GO
                    CREATE FUNCTION spec.nodes (@a varchar(20)) RETURNS int AS BEGIN RETURN 1; END
                    """),
                ("p.sql", $"CREATE PROCEDURE shop.p AS SELECT {call} AS a FROM {from};"));

            Assert.Equal(type, Typed(doc, "a"));
        });
    }

    [Theory]
    [InlineData("p.spec.Value('(/a)[1]', 'int')")]
    [InlineData("spec.Value('(/a)[1]', 'int')")]
    public void A_method_of_a_column_named_in_another_case_is_unknown(string call)
    {
        // The server refuses it (227), unless a function of that name is there.
        var doc = Procedure($"SELECT {call} AS a FROM shop.product AS p;");

        Assert.StartsWith("unknown: ", Typed(doc, "a"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(p.spec).VALUE('(/a)[1]', 'int')", "(p.spec).VALUE('…', '…') calls VALUE(), no method of xml, which SQL Server refuses (error 227)")]
    [InlineData("@draft.Exist('/a')", "@draft.Exist('…') calls Exist(), no method of xml, which SQL Server refuses (error 227)")]
    [InlineData("CAST(N'<a/>' AS xml).Query('/a')", "CAST(N'…' AS xml).Query('…') calls Query(), no method of xml, which SQL Server refuses (error 227)")]
    [InlineData("p.spec.value('(/a)[1]', @draft)", "p.spec.value('…', @draft) gives value() @draft, no string literal, which SQL Server refuses (error 8172, unless it finds another error first)")]
    [InlineData("CAST(p.name AS nvarchar(40)).value('(/a)[1]', 'int')", "CAST(p.name AS nvarchar(40)).value('…', '…') calls a method of nvarchar(40), a type with none, which SQL Server refuses (error 258)")]
    public void A_method_the_server_refuses_refuses_its_procedure(string call, string why)
    {
        // Each error, and the order they come in: RefusedXmlMethodObservationTests.
        var doc = Procedure("@draft xml", $"SELECT {call} AS a FROM shop.product AS p;");

        Assert.Contains(doc.Unknowns, u => u.Detail.StartsWith($"shop.p: {why}, so the procedure cannot be created;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("shop.product AS p CROSS APPLY p.spec.{0}('/a') AS n(c)")]
    [InlineData("shop.product AS p CROSS APPLY spec.{0}('/a') AS n(c)")]
    [InlineData("@draft.{0}('/a') AS n(c)")]
    public void Nodes_in_another_case_is_no_source(string from)
    {
        // The server refuses it (317).
        Assert.Equal("number int", Typed(In("nodes"), "a"));
        Assert.Equal("number int", Typed(In("[nodes]"), "a"));
        Assert.StartsWith("unknown: ", Typed(In("Nodes"), "a"), StringComparison.Ordinal);

        IrDocument In(string name) => Procedure("@draft xml", $"SELECT n.c.value('(/a)[1]', 'int') AS a FROM {string.Format(System.Globalization.CultureInfo.InvariantCulture, from, name)};");
    }

    [Theory]
    [InlineData("int", "int")]
    [InlineData(" INT ", "int")]
    [InlineData("[int]", "int")]
    [InlineData("sys.int", "int")]
    [InlineData("SYS.Int", "int")]
    [InlineData("decimal", "decimal(18,0)")]
    [InlineData("decimal ( 9 , 2 )", "decimal(9,2)")]
    [InlineData("nvarchar", "nvarchar(1)")]
    [InlineData("varchar(max)", "varchar(max)")]
    [InlineData("datetime2", "datetime2(7)")]
    [InlineData("uniqueidentifier", "uniqueidentifier")]
    [InlineData("xml", null)]
    [InlineData("json", null)]
    [InlineData("vector(3)", null)]
    [InlineData("sql_variant", null)]
    [InlineData("text", null)]
    [InlineData("hierarchyid", null)]
    [InlineData("dbo.code", null)]
    [InlineData("sysname", null)]
    [InlineData("int)", null)]
    public void Value_s_type_argument_is_read_as_a_declaration_or_not_at_all(string written, string? type) =>
        // Xml_value_is_its_type_arguments_type_and_null_where_the_path_finds_no_node, and
        // Xml_value_of_json_or_vector_is_typed_by_what_the_client_supports and Xml_value_refuses_a_type_it_cannot_give.
        Assert.Equal(type, Typer.XmlValueType(written)?.Text);

    [Fact]
    public void Exist_is_a_bit_null_only_where_the_xml_may_be()
    {
        // Xml_exist_is_a_bit_null_exactly_when_the_xml_is.
        var doc = Procedure("SELECT p.spec.exist('/spec') AS a, p.notes.exist('/notes') AS b FROM shop.product AS p;");

        Assert.Equal("boolean bit", Typed(doc, "a"));
        Assert.Empty(Field(doc, "a").NullableBecause);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "b"));
    }

    // ---- schema collections ----------------------------------------------------------------------------------------------

    private const string Collections = """
        CREATE XML SCHEMA COLLECTION shop.spec_schema AS N'<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="spec"/></xs:schema>';
        GO
        CREATE XML SCHEMA COLLECTION dbo.card_schema AS N'<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="card"/></xs:schema>';
        GO
        CREATE XML SCHEMA COLLECTION shop.card_schema AS N'<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="shop_card"/></xs:schema>';
        GO
        CREATE TABLE shop.typed (id int NOT NULL PRIMARY KEY, spec xml(shop.spec_schema) NOT NULL, card xml(DOCUMENT dbo.card_schema) NULL, plain xml NULL);
        GO
        """;

    private static IrDocument Typed(string parameters, string body) =>
        InferProcedure.Infer("shop.p", ("tables.sql", Tables + "\n" + Collections), ("p.sql", $"CREATE PROCEDURE shop.p {parameters} AS\n{body}"));

    [Fact]
    public void Each_typed_column_is_spelt_with_the_collection_it_is_bound_to()
    {
        // An_unqualified_xml_schema_collection_is_found_as_an_alias_type_is.
        var doc = Typed("", "SELECT t.spec, t.card, t.plain FROM shop.typed AS t;");

        Assert.Equal("xml xml(shop.spec_schema)", Typed(doc, "spec"));
        Assert.Equal("xml xml(DOCUMENT dbo.card_schema)", Typed(doc, "card"));
        Assert.Equal("xml xml", Typed(doc, "plain"));
        Assert.Empty(Field(doc, "spec").NullableBecause);
    }

    [Fact]
    public void A_name_without_a_schema_is_found_in_the_module_s_schema_then_dbo()
    {
        // In shop.p, card_schema is shop's though dbo has one too, and a name only dbo has is dbo's.
        var doc = Typed("@given xml(card_schema) = NULL", """
            DECLARE @spec xml(spec_schema) = N'<spec/>';
            SELECT @given AS given, @spec AS spec;
            """);

        Assert.Equal("xml(shop.card_schema)", Assert.IsType<IrScalar>(Assert.Single(doc.Objects[0].Parameters).Type).Sql);
        Assert.Equal("xml xml(shop.card_schema)", Typed(doc, "given"));
        Assert.Equal("xml xml(shop.spec_schema)", Typed(doc, "spec"));
        Assert.Empty(Field(doc, "spec").NullableBecause);
    }

    [Fact]
    public void A_name_written_without_a_schema_outside_a_module_and_found_twice_is_spelt_as_written()
    {
        // A table's column takes its creator's default schema, which a folder doesn't say: card_schema is in dbo and in shop.
        var doc = InferProcedure.Infer(
            "shop.p",
            ("tables.sql", Collections + "\nCREATE TABLE shop.loose (id int NOT NULL PRIMARY KEY, card xml(card_schema) NULL, spec xml(spec_schema) NULL);\nGO\n"),
            ("p.sql", "CREATE PROCEDURE shop.p AS SELECT l.card, l.spec FROM shop.loose AS l;"));

        Assert.Equal("xml xml(card_schema)", Typed(doc, "card"));
        Assert.Equal("xml xml(shop.spec_schema)", Typed(doc, "spec"));
    }

    [Fact]
    public void Value_of_a_typed_column_is_typed_by_its_type_argument_alone()
    {
        // A CONTENT instance may have no top-level element, and spec declares no weight, so the collection proves nothing here:
        // what value() gives is its type argument's, nullable, as for untyped xml (XmlSchemaTests has what it does prove).
        var doc = Typed("", "SELECT t.spec.value('(/spec/@weight)[1]', 'int') AS weight FROM shop.typed AS t;");

        Assert.Equal("number int", Typed(doc, "weight"));
        Assert.Equal([IrNullRule.XmlValue], Rules(doc, "weight"));
    }

    // ---- FOR XML ---------------------------------------------------------------------------------------------------------

    /// <summary>Where inferring <c>shop.p</c> notes a result set returned as FOR XML (HAR2026), and the clause each note starts with.</summary>
    private static List<string> ForXmlNotes(string body) =>
        [.. InferProcedure.Inferred("shop.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS\n{body}"))
            .Diagnostics
            .Where(d => d.Code == InferenceCodes.ForXmlResult)
            .Select(d => $"{d.At}: {d.Message[..d.Message.IndexOf(" returns", StringComparison.Ordinal)]}")];

    [Fact]
    public void A_result_set_returned_as_for_xml_is_noted_where_its_clause_is_and_stays_unknown()
    {
        // For_xml_is_joined_into_one_row_and_never_parsed: the driver hands over one string, so FOR JSON is suggested.
        const string Body = """
            SELECT p.product_id FROM shop.product AS p FOR XML PATH('product'), ROOT('products');
            IF 1 = 1
                SELECT p.product_id FROM shop.product AS p UNION ALL SELECT p.product_id FROM shop.product AS p FOR XML RAW;
            """;

        Assert.Equal(["p.sql:2:44: FOR XML PATH('…'), ROOT('…')", "p.sql:4:101: FOR XML RAW"], ForXmlNotes(Body));
        var result = InferProcedure.Infer("shop.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS\n{Body}")).Objects[0].Results![0];
        Assert.IsType<IrUnknownType>(result.Type);
    }

    [Fact]
    public void A_for_xml_subquery_and_a_for_json_result_are_not_noted() =>
        Assert.Empty(ForXmlNotes("""
            SELECT (SELECT p.name AS [text()] FROM shop.product AS p FOR XML PATH('')) AS names;
            SELECT p.product_id FROM shop.product AS p FOR JSON PATH;
            """));
}

using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A parameter's JSON inferred from what the procedure reads (0.49): which parameters are inferred, which keys are required, which
/// objects are closed, what each read keeps, and why one isn't inferred. Each rule rests on an observation in
/// <c>ParameterReadObservationTests</c>. Why: docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
/// </summary>
public partial class ParameterReadTests
{
    private const string Lines = "CREATE TABLE dbo.lines (order_id int NULL, sku varchar(20) NOT NULL, qty smallint NULL, note nvarchar(200) NULL);\n";

    /// <summary><c>dbo.p</c> with <paramref name="parameters"/> and <paramref name="body"/>, inferred.</summary>
    private static IrDocument Infer(string body, string parameters = "@p nvarchar(max), @f bit") =>
        InferProcedure.Infer("dbo.p", ("lines.sql", Lines), ("p.sql", $"CREATE PROCEDURE dbo.p {parameters} AS\n{body}"));

    private static IrParameter Parameter(IrDocument document, string name = "@p") =>
        document.Objects.Single(o => o.Id == "dbo.p").Parameters.Single(p => p.Name == name);

    /// <summary>The object type a parameter's content is, or holds as its first variant.</summary>
    private static IrObjectType Root(IrDocument document, string name = "@p") => Parameter(document, name).InferredContent switch
    {
        IrRef reference => document.Types[reference.Name],
        IrUnion { Variants: [IrRef reference, ..] } => document.Types[reference.Name],
        var other => throw new InvalidOperationException($"Not an object: {other}"),
    };

    private static IrField Field(IrDocument document, string key, string name = "@p") => Root(document, name).Fields.Single(f => f.Name == key);

    private static IEnumerable<IrScalarKind> Kinds(IrType type) => type switch
    {
        IrScalar scalar => [scalar.Kind],
        IrUnion union => union.Variants.SelectMany(Kinds),
        _ => [],
    };

    // ---- an order's lines, read by INSERT … SELECT from OPENJSON -------------------------------------------------------

    [Fact]
    public void An_insert_from_openjson_with_reads_an_object_or_an_array_of_objects_and_a_strict_key_is_required()
    {
        var document = Infer("""
            SET NOCOUNT ON;
            INSERT dbo.lines (order_id, sku, qty, note)
            SELECT order_id, sku, qty, note
            FROM OPENJSON(@p) WITH (order_id int '$.orderId', sku varchar(20) 'strict $.sku', qty smallint '$.qty', note nvarchar(200) '$.note');
            """);

        // The empty object gives OPENJSON no row, so the strict read of sku never runs on it (observed): it is a variant of its own.
        var content = Assert.IsType<IrUnion>(Parameter(document).InferredContent);
        Assert.Collection(
            content.Variants,
            v => Assert.IsType<IrRef>(v),
            v => Assert.Empty(document.Types[Assert.IsType<IrRef>(v).Name].Fields),
            v => Assert.IsType<IrRef>(Assert.IsType<IrArray>(v).Items));
        Assert.False(document.Types[((IrRef)content.Variants[1]).Name].Open);
        var row = Root(document);
        Assert.False(row.Open);
        Assert.Equal(["orderId", "sku", "qty", "note"], row.Fields.Select(f => f.Name));
        Assert.Equal(IrPresence.Always, Field(document, "sku").Presence);
        Assert.All(row.Fields.Where(f => f.Name != "sku"), f => Assert.Equal(IrPresence.Optional, f.Presence));
        Assert.All(row.Fields, f => Assert.True(f.Nullable));

        // An int column keeps an integer in range, or any string; never a boolean (observed: 245).
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], Kinds(Field(document, "orderId").Type));
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean], Kinds(Field(document, "sku").Type));
        var sku = Assert.IsType<IrUnion>(Field(document, "sku").Type).Variants.OfType<IrScalar>().Single(s => s.Kind == IrScalarKind.String);
        Assert.Equal(20, sku.Facets?.Length?.Value);
        Assert.Equal(IrLengthUnit.Utf16, sku.Facets?.Length?.Unit);
        Assert.Null(Parameter(document).ContentNotInferred);
    }

    // ---- certain to run ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("DECLARE @v nvarchar(20) = JSON_VALUE(@p, 'strict $.mode'); SELECT @v AS v;")]
    [InlineData("DECLARE @v nvarchar(20); SET @v = JSON_VALUE(@p, 'strict $.mode'); SELECT @v AS v;")]
    [InlineData("DECLARE @v nvarchar(20); SELECT @v = JSON_VALUE(@p, 'strict $.mode'); SELECT @v AS v;")]
    [InlineData("SELECT JSON_VALUE(@p, 'strict $.mode') AS v;")]
    [InlineData("BEGIN SELECT JSON_VALUE(@p, 'strict $.mode') AS v; END")]
    [InlineData("SELECT v FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode');")]
    public void A_strict_read_certain_to_run_requires_its_key(string body) =>
        Assert.Equal(IrPresence.Always, Field(Infer(body), "mode").Presence);

    [Theory]
    [InlineData("IF @f = 1 SELECT JSON_VALUE(@p, 'strict $.mode') AS v;")]
    [InlineData("WHILE @f = 1 BEGIN SELECT JSON_VALUE(@p, 'strict $.mode') AS v; BREAK; END")]
    [InlineData("BEGIN TRY SELECT JSON_VALUE(@p, 'strict $.mode') AS v; END TRY BEGIN CATCH SELECT 1 AS v; END CATCH")]
    [InlineData("IF @f = 1 RETURN; SELECT JSON_VALUE(@p, 'strict $.mode') AS v;")]
    [InlineData("SELECT CASE WHEN @f = 1 THEN JSON_VALUE(@p, 'strict $.mode') END AS v;")]
    [InlineData("SELECT ISNULL(N'x', JSON_VALUE(@p, 'strict $.mode')) AS v;")]
    [InlineData("SELECT JSON_VALUE(@p, 'strict $.mode') AS v FROM dbo.lines;")]
    [InlineData("SELECT TOP (1) v FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode');")]
    [InlineData("SELECT v FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode') WHERE 1 = 0;")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode') HAVING @f = 1;")]
    [InlineData("SELECT v FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode') GROUP BY v HAVING 1 = 0;")]
    [InlineData("SELECT JSON_VALUE(@p, 'strict $.mode') AS v HAVING @f = 1;")]
    [InlineData("DECLARE @v nvarchar(20); SELECT @v = JSON_VALUE(@p, 'strict $.mode') HAVING 1 = 0;")]
    [InlineData("SELECT j.v FROM dbo.lines CROSS APPLY OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode') AS j;")]
    [InlineData("WITH r AS (SELECT v FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode')) SELECT v FROM r;")]
    [InlineData("SET ROWCOUNT 1; SELECT v FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode');")]
    [InlineData("DECLARE @n int = 1; SET ROWCOUNT @n; SELECT v FROM OPENJSON(@p) WITH (v nvarchar(20) 'strict $.mode');")]
    public void A_strict_read_that_may_not_run_requires_nothing(string body) =>
        Assert.Equal(IrPresence.Optional, Field(Infer(body), "mode").Presence);

    [Fact]
    public void A_row_path_s_empty_object_is_allowed_where_its_rows_require_a_key()
    {
        // OPENJSON(@p, '$.items') over {"items":{}} reads no row, so nothing fails (observed); {"items":{"b":1}} fails.
        var document = Infer("SELECT sku FROM OPENJSON(@p, '$.items') WITH (sku varchar(20) 'strict $.sku');");

        var items = Assert.IsType<IrUnion>(Field(document, "items").Type);
        Assert.Contains(items.Variants, v => v is IrRef r && document.Types[r.Name].Fields.Count == 0);
        Assert.Contains(items.Variants, v => v is IrRef r && document.Types[r.Name].Fields.Any(f => f.Name == "sku" && f.Presence == IrPresence.Always));
    }

    [Fact]
    public void An_object_whose_own_strict_read_fails_on_it_empty_has_no_empty_variant()
    {
        var document = Infer("""
            DECLARE @mode nvarchar(10) = JSON_VALUE(@p, 'strict $.mode');
            SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');
            """);

        Assert.IsType<IrRef>(Parameter(document).InferredContent);
        Assert.Equal(IrPresence.Always, Field(document, "mode").Presence);
    }

    [Fact]
    public void A_strict_path_through_a_key_requires_it_to_be_an_object()
    {
        var document = Infer("SELECT JSON_VALUE(@p, 'strict $.size.width') AS w;");
        var size = Field(document, "size");

        Assert.Equal(IrPresence.Always, size.Presence);
        Assert.False(size.Nullable);
        var type = document.Types[Assert.IsType<IrRef>(size.Type).Name];
        Assert.Equal(IrPresence.Always, Assert.Single(type.Fields).Presence);
    }

    [Fact]
    public void A_certain_strict_value_read_refuses_an_object_another_read_keeps()
    {
        var document = Infer("SELECT JSON_VALUE(@p, 'strict $.a') AS v, JSON_QUERY(@p, '$.a') AS q;");

        Assert.DoesNotContain(Assert.IsType<IrUnion>(Field(document, "a").Type).Variants, v => v is IrAnyJson or IrRef or IrArray);
    }

    [Fact]
    public void A_lax_value_read_and_a_whole_read_of_one_key_keep_both()
    {
        var document = Infer("SELECT JSON_VALUE(@p, '$.a') AS v, JSON_QUERY(@p, '$.a') AS q;");
        var a = Assert.IsType<IrUnion>(Field(document, "a").Type);

        Assert.Contains(a.Variants, v => v is IrAnyJson { ObjectOrArray: true });
        Assert.Contains(a.Variants, v => v is IrScalar { Kind: IrScalarKind.String });
    }

    // ---- closed and open -----------------------------------------------------------------------------------------------

    [Fact]
    public void An_object_no_read_keeps_whole_is_closed_and_one_kept_whole_is_open()
    {
        Assert.False(Root(Infer("SELECT JSON_VALUE(@p, '$.a') AS a;")).Open);
        Assert.True(Root(Infer("SELECT JSON_VALUE(@p, '$.a') AS a, JSON_QUERY(@p) AS whole;")).Open);
        Assert.True(Root(Infer("SELECT JSON_VALUE(@p, '$.a') AS a; SELECT [key] FROM OPENJSON(@p);")).Open);
    }

    [Fact]
    public void A_parameter_only_kept_whole_is_any_object_or_array() =>
        Assert.Equal(new IrAnyJson(ObjectOrArray: true), Parameter(Infer("SELECT JSON_QUERY(@p) AS whole;")).InferredContent);

    // ---- what each WITH type keeps ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("int", new[] { IrScalarKind.String, IrScalarKind.Number })]
    [InlineData("bigint", new[] { IrScalarKind.String, IrScalarKind.Number })]
    [InlineData("bit", new[] { IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean })]
    [InlineData("decimal(5,2)", new[] { IrScalarKind.String, IrScalarKind.Number })]
    [InlineData("float", new[] { IrScalarKind.String, IrScalarKind.Number })]
    [InlineData("date", new[] { IrScalarKind.String, IrScalarKind.Number })]
    [InlineData("uniqueidentifier", new[] { IrScalarKind.String })]
    [InlineData("nvarchar(10)", new[] { IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean })]
    [InlineData("varbinary(10)", new[] { IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean })]
    public void A_with_column_keeps_what_converts_from_its_text(string type, IrScalarKind[] kinds) =>
        Assert.Equal(kinds, Kinds(Field(Infer($"SELECT a FROM OPENJSON(@p) WITH (a {type} '$.a');"), "a").Type));

    [Fact]
    public void A_bigint_column_keeps_a_number_as_its_own_type()
    {
        var number = Assert.IsType<IrUnion>(Field(Infer("SELECT a FROM OPENJSON(@p) WITH (a bigint '$.a');"), "a").Type).Variants.OfType<IrScalar>().Single(s => s.Kind == IrScalarKind.Number);

        Assert.Equal(IrFormat.Int64, number.Format);
    }

    [Fact]
    public void An_as_json_column_keeps_any_object_or_array() =>
        Assert.Equal(new IrAnyJson(ObjectOrArray: true), Field(Infer("SELECT a FROM OPENJSON(@p) WITH (a nvarchar(max) '$.a' AS JSON);"), "a").Type);

    [Fact]
    public void A_column_with_no_path_reads_its_own_name() =>
        Assert.Equal(["Order Id"], Root(Infer("SELECT [Order Id] FROM OPENJSON(@p) WITH ([Order Id] int);")).Fields.Select(f => f.Name));

    // ---- what stays a string -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT JSON_VALUE(@p, '$.a') AS a; PRINT @p;", "@p;")]
    [InlineData("SET @p = N'{}'; SELECT JSON_VALUE(@p, '$.a') AS a;", "@p = N")]
    [InlineData("SELECT JSON_VALUE(@p, '$.a') AS a, LEN(@p) AS n;", "@p) AS n")]
    [InlineData("SELECT JSON_VALUE(@p + N'', '$.a') AS a;", "@p + N")]
    [InlineData("SELECT JSON_MODIFY(@p, '$.a', 1) AS m, JSON_VALUE(@p, '$.a') AS a;", "@p, '$.a', 1")]
    public void Another_use_leaves_the_parameter_a_string_and_says_where_the_first_is(string body, string use)
    {
        var parameter = Parameter(Infer(body));

        Assert.Null(parameter.InferredContent);
        var why = Assert.IsType<IrContentNotInferred>(parameter.ContentNotInferred);
        Assert.Equal(IrNotInferredBecause.OtherUse, why.Because);
        Assert.Equal($"p.sql:2:{body.IndexOf(use, StringComparison.Ordinal) + 1}", why.At);
    }

    [Theory]
    [InlineData("IF ISJSON(@p) = 0 RETURN; SELECT JSON_VALUE(@p, '$.a') AS a;", "@p) = 0")]
    [InlineData("SELECT JSON_VALUE(@p, '$.a') AS a; IF ISJSON(@p) = 1 SELECT 1 AS ok;", "@p) = 1")]
    [InlineData("SELECT JSON_VALUE(@p, '$.a') AS a WHERE ISJSON(@p, OBJECT) = 1;", "@p, OBJECT")]
    public void A_test_by_isjson_leaves_the_parameter_a_string_with_a_note_of_its_own(string body, string test)
    {
        // An ISJSON test lets the procedure handle text that isn't JSON, which a function taking a JSON value can't send, so no
        // schema of JSON is claimed (decision 0181); IS NULL and IS NOT NULL alone are neutral.
        var parameter = Parameter(Infer(body));

        Assert.Null(parameter.InferredContent);
        var why = Assert.IsType<IrContentNotInferred>(parameter.ContentNotInferred);
        Assert.Equal(IrNotInferredBecause.IsJsonTest, why.Because);
        Assert.StartsWith("ISJSON tests @p here", why.Detail, StringComparison.Ordinal);
        Assert.Equal($"p.sql:2:{body.IndexOf(test, StringComparison.Ordinal) + 1}", why.At);
    }

    [Fact]
    public void An_isjson_test_after_another_use_is_not_the_one_named()
    {
        var body = "PRINT @p; IF ISJSON(@p) = 0 RETURN; SELECT JSON_VALUE(@p, '$.a') AS a;";

        Assert.Equal(IrNotInferredBecause.OtherUse, Assert.IsType<IrContentNotInferred>(Parameter(Infer(body)).ContentNotInferred).Because);
    }

    [Fact]
    public void Text_that_is_no_path_is_not_shown() =>
        Assert.StartsWith("The path '…' isn't read: ", Parameter(Infer("SELECT JSON_VALUE(@p, 'secret') AS a;")).ContentNotInferred?.Detail, StringComparison.Ordinal);

    [Theory]
    [InlineData("DECLARE @path nvarchar(20) = N'$.a'; SELECT JSON_VALUE(@p, @path) AS a;")]
    [InlineData("SELECT JSON_VALUE(@p, '$.a[0]') AS a;")]
    [InlineData("SELECT JSON_VALUE(@p, '$.a[*]') AS a;")]
    [InlineData("SELECT a FROM OPENJSON(@p, '$.items[0]') WITH (a int);")]
    public void A_path_not_read_leaves_the_parameter_a_string(string body)
    {
        var parameter = Parameter(Infer(body));

        Assert.Null(parameter.InferredContent);
        Assert.Equal(IrNotInferredBecause.PathNotRead, parameter.ContentNotInferred?.Because);
    }

    [Theory]
    [InlineData("SELECT 1 AS one;")]
    [InlineData("IF @p IS NULL SELECT 1 AS one;")]
    [InlineData("SELECT LEN(@p) AS n;")]
    public void A_parameter_the_body_reads_as_no_json_says_nothing(string body)
    {
        var parameter = Parameter(Infer(body));

        Assert.Null(parameter.InferredContent);
        Assert.Null(parameter.ContentNotInferred);
    }

    [Theory]
    [InlineData("@p int, @f bit")]
    [InlineData("@p nvarchar(max) OUTPUT, @f bit")]
    public void Only_an_input_parameter_of_a_string_type_is_inferred(string parameters)
    {
        var parameter = Parameter(Infer("SELECT JSON_VALUE(CONVERT(nvarchar(max), @p), '$.a') AS a;", parameters));

        Assert.Null(parameter.InferredContent);
        Assert.Null(parameter.ContentNotInferred);
    }

    [Theory]
    [InlineData("@p varchar(max), @f bit")]
    [InlineData("@p nchar(400), @f bit")]
    [InlineData("@p json, @f bit")]
    public void A_parameter_of_any_string_type_or_json_is_inferred(string parameters) =>
        Assert.NotNull(Parameter(Infer("SELECT JSON_VALUE(@p, '$.a') AS a;", parameters)).InferredContent);

    [Theory]
    [InlineData("SELECT JSON_VALUE(@p, '$.a') AS a; EXEC dbo.other @p = 1;")]
    [InlineData("DECLARE @r nvarchar(max); SELECT JSON_VALUE(@p, '$.a') AS a; EXEC dbo.other @P = @r OUTPUT;")]
    public void The_name_an_exec_argument_is_passed_to_is_not_a_use_of_a_parameter_of_that_name(string body)
    {
        // In EXEC dbo.other @p = 1, @p names dbo.other's parameter: the caller's @p isn't touched.
        var parameter = Parameter(InferProcedure.Infer(
            "dbo.p",
            ("lines.sql", Lines),
            ("other.sql", "CREATE PROCEDURE dbo.other @p nvarchar(max) OUTPUT AS SELECT 1 AS one;"),
            ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS\n{body}")));

        Assert.NotNull(parameter.InferredContent);
        Assert.Null(parameter.ContentNotInferred);
    }

    [Fact]
    public void A_null_test_is_an_understood_use()
    {
        var parameter = Parameter(Infer("IF @p IS NOT NULL SELECT JSON_VALUE(@p, '$.a') AS a;"));

        Assert.NotNull(parameter.InferredContent);
        Assert.Null(parameter.ContentNotInferred);
    }
}

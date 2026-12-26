using Haruspex.Emit.JsonSchema;
using Haruspex.Emit.Types;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A key read by itself in an object another read keeps whole: whatever the key holds is kept there, so it takes any JSON, less what a read
/// certain to run fails on. Each rule rests on <c>ParameterReadObservationTests.A_key_of_an_object_kept_whole_keeps_any_value</c>.
/// </summary>
public partial class ParameterReadTests
{
    private static readonly IrAnyJson AnyJson = new();

    private static readonly IrScalar AnyString = new(IrScalarKind.String, null, null);

    private static readonly IrScalar AnyNumber = new(IrScalarKind.Number, null, null);

    /// <summary>Each read that keeps an object whole, beside one of its key <c>code</c> that cuts it.</summary>
    [Theory]
    [InlineData("SELECT [key], value FROM OPENJSON(@p); SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.code');")]
    [InlineData("SELECT JSON_QUERY(@p) AS whole, JSON_VALUE(@p, '$.code') AS c;")]
    [InlineData("SELECT whole, c FROM OPENJSON(@p) WITH (whole nvarchar(max) '$' AS JSON, c varchar(3) '$.code');", "json")]
    [InlineData("IF @f = 1 SELECT JSON_QUERY(@p) AS whole; SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.code');")]
    [InlineData("SELECT JSON_QUERY(@p) AS whole; SELECT TOP (1) c FROM OPENJSON(@p) WITH (c uniqueidentifier '$.code');")]
    [InlineData("SELECT JSON_QUERY(@p) AS whole; SELECT n FROM OPENJSON(@p, '$.code') WITH (n varchar(3) '$.n');")]
    [InlineData("SELECT JSON_QUERY(@p) AS whole; SELECT JSON_VALUE(@p, '$.code.n') AS n;")]
    public void A_key_of_an_object_kept_whole_takes_any_json(string body, string type = "nvarchar(max)")
    {
        var document = Infer(body, $"@p {type}, @f bit");

        Assert.True(Root(document).Open);
        Assert.Equal(AnyJson, Field(document, "code").Type);
        Assert.Equal(IrPresence.Optional, Field(document, "code").Presence);
        Assert.True(Field(document, "code").Nullable);
    }

    /// <summary>
    /// A column at <c>'$'</c> that gives NULL for the object keeps none of its keys, so each stays as its own read has it: observed in
    /// <c>A_column_at_an_object_itself_returns_it_only_as_json_of_a_json_parameter</c>.
    /// </summary>
    [Theory]
    [InlineData("nvarchar(max) '$' AS JSON", "nvarchar(max)")]
    [InlineData("nvarchar(max) '$'", "json")]
    [InlineData("json '$'", "json")]
    [InlineData("int '$'", "json")]
    public void A_key_beside_a_column_that_loses_the_object_keeps_its_own_type(string column, string type)
    {
        var document = Infer($"SELECT x, c FROM OPENJSON(@p) WITH (x {column}, c varchar(3) '$.code');", $"@p {type}, @f bit");

        Assert.False(Root(document).Open);
        var code = Assert.IsType<IrUnion>(Field(document, "code").Type);
        Assert.Equal(3, Assert.IsType<IrScalar>(code.Variants[0]).Facets?.Length?.Value);
    }

    /// <summary>
    /// The object a column <c>AS JSON</c> returns whole from a <c>json</c> parameter is kept so through a call, and where another statement reads
    /// the same place as a key of the object around it. A plain item isn't.
    /// </summary>
    [Fact]
    public void An_object_returned_as_json_is_kept_whole_through_a_call_and_beside_another_read()
    {
        const string Read = "SELECT x, c FROM OPENJSON(@p, '$.a') WITH (x nvarchar(max) '$' AS JSON, c varchar(3) '$.code');";
        var called = InferProcedure.Infer("dbo.p",
            ("q.sql", $"CREATE PROCEDURE dbo.q @p json AS {Read}"),
            ("p.sql", "CREATE PROCEDURE dbo.p @p json, @f bit AS EXEC dbo.q @p;"));
        var beside = Infer(Read + " SELECT d FROM OPENJSON(@p) WITH (d varchar(3) '$.a.other');", "@p json, @f bit");

        foreach (var document in new[] { called, beside })
        {
            var a = Assert.IsType<IrUnion>(Field(document, "a").Type);
            var inner = document.Types[Assert.Single(a.Variants.OfType<IrRef>()).Name];
            Assert.True(inner.Open);
            Assert.Equal(AnyJson, inner.Fields.Single(f => f.Name == "code").Type);
            Assert.Equal(ObjectOrArray, Assert.IsType<IrArray>(a.Variants[^1]).Items);
        }
    }

    /// <summary>Under an object kept whole, a strict column at <c>'$'</c> certain to run fails on an object there, as it does elsewhere.</summary>
    [Fact]
    public void An_object_a_strict_column_fails_on_is_refused_under_one_kept_whole()
    {
        var document = Infer("SELECT JSON_QUERY(@p) AS whole; SELECT x, n FROM OPENJSON(@p, '$.a') WITH (x int 'strict $', n varchar(9) '$.n');");

        var a = Assert.IsType<IrUnion>(Field(document, "a").Type);
        Assert.Empty(document.Types[Assert.Single(a.Variants.OfType<IrRef>()).Name].Fields);
        Assert.Equal(AnyJson, Assert.IsType<IrArray>(a.Variants[^1]).Items);
    }

    [Theory]
    [InlineData("SELECT JSON_QUERY(@p, '$.a') AS a, JSON_VALUE(@p, '$.a.code') AS c;")]
    [InlineData("SELECT a, c FROM OPENJSON(@p) WITH (a nvarchar(max) '$.a' AS JSON, c varchar(3) '$.a.code');")]
    public void Only_the_keys_under_what_is_kept_whole_take_any_json(string body)
    {
        var document = Infer(body);

        // a itself is an object or an array: JSON_QUERY and AS JSON give NULL for a scalar.
        Assert.False(Root(document).Open);
        var a = Assert.IsType<IrUnion>(Field(document, "a").Type);
        var inner = document.Types[Assert.IsType<IrRef>(a.Variants[0]).Name];
        Assert.True(inner.Open);
        Assert.Equal(AnyJson, Assert.Single(inner.Fields).Type);
        Assert.Equal(AnyJson, Assert.IsType<IrArray>(a.Variants[1]).Items);
        Assert.Equal(2, a.Variants.Count);
    }

    [Fact]
    public void A_kind_a_read_certain_to_run_fails_on_is_still_refused_and_a_string_has_no_length()
    {
        var document = Infer("SELECT JSON_QUERY(@p) AS whole; SELECT a, b FROM OPENJSON(@p) WITH (a int '$.code', b varchar(3) '$.code');");

        // int fails on a boolean (245). varchar(3) cuts a longer string or number, which the whole read keeps.
        var code = Assert.IsType<IrUnion>(Field(document, "code").Type);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], Kinds(code));
        Assert.All(code.Variants.OfType<IrScalar>(), s => Assert.Null(s.Facets));
        Assert.Null(IrTextLimit.Of(code, Field(document, "code").Reads));
        Assert.Contains(ObjectOrArray, code.Variants);
        Assert.True(Field(document, "code").Nullable);
    }

    [Fact]
    public void A_strict_read_certain_to_run_still_requires_its_key_and_refuses_what_it_fails_on()
    {
        var document = Infer("SELECT JSON_QUERY(@p) AS whole; SELECT JSON_VALUE(@p, 'strict $.a.n') AS n;");
        var a = Field(document, "a");

        // Below a scalar, an array or null, the strict path fails (13608); n is a scalar or null, and a's other keys are kept.
        Assert.Equal(IrPresence.Always, a.Presence);
        Assert.False(a.Nullable);
        var inner = document.Types[Assert.IsType<IrRef>(a.Type).Name];
        Assert.True(inner.Open);
        var n = Assert.Single(inner.Fields);
        Assert.Equal(IrPresence.Always, n.Presence);
        Assert.True(n.Nullable);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean], Kinds(n.Type));
        Assert.DoesNotContain(Assert.IsType<IrUnion>(n.Type).Variants, v => v is not IrScalar);
    }

    [Fact]
    public void A_key_one_read_certain_to_run_cuts_has_no_limit_of_that_read()
    {
        // Each fails on something, so neither is any JSON: the strict read on an object, and bigint on a boolean.
        var text = Field(Infer("SELECT JSON_QUERY(@p) AS whole; SELECT c FROM OPENJSON(@p) WITH (c varchar(3) 'strict $.code');"), "code");
        var number = Field(Infer("SELECT JSON_QUERY(@p) AS whole; SELECT c FROM OPENJSON(@p) WITH (c bigint '$.code');"), "code");

        Assert.Equal([AnyString, AnyNumber, new IrScalar(IrScalarKind.Boolean, null, null)], Assert.IsType<IrUnion>(text.Type).Variants);
        Assert.Equal([AnyString, AnyNumber, ObjectOrArray], Assert.IsType<IrUnion>(number.Type).Variants);
    }

    [Fact]
    public void A_failure_in_a_key_s_rows_still_narrows_the_object_there()
    {
        // OPENJSON reads no row from a scalar or {}, so neither fails. An object with another key makes a row without sku, which does.
        var document = Infer("SELECT JSON_QUERY(@p) AS whole; SELECT sku FROM OPENJSON(@p, '$.lines') WITH (sku varchar(20) 'strict $.sku');");

        var lines = Assert.IsType<IrUnion>(Field(document, "lines").Type);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean], Kinds(lines));
        var objects = lines.Variants.OfType<IrRef>().Select(r => document.Types[r.Name]).ToList();
        Assert.Equal(2, objects.Count);
        Assert.Equal(IrPresence.Always, Assert.Single(objects[0].Fields).Presence);
        Assert.Empty(objects[1].Fields);
        Assert.Equal(AnyJson, Assert.IsType<IrArray>(lines.Variants[^1]).Items);
    }

    [Fact]
    public void A_failure_below_a_key_still_narrows_the_object_there()
    {
        var document = Infer("SELECT JSON_QUERY(@p) AS whole; SELECT n FROM OPENJSON(@p) WITH (n int '$.a.n');");

        // int fails on a boolean at n. A scalar at a is read as NULL, and kept.
        var a = Assert.IsType<IrUnion>(Field(document, "a").Type);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean], Kinds(a));
        var inner = document.Types[Assert.Single(a.Variants.OfType<IrRef>()).Name];
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], Kinds(Assert.Single(inner.Fields).Type));
    }

    [Fact]
    public void A_key_whose_reads_fail_on_every_kind_takes_them_all()
    {
        // JSON_VALUE fails on an object or an array and JSON_QUERY on a scalar, so every call fails, and the server is left to say so.
        var code = Field(Infer("SELECT JSON_QUERY(@p) AS whole, JSON_VALUE(@p, 'strict $.code') AS v, JSON_QUERY(@p, 'strict $.code') AS q;"), "code");

        Assert.Equal(IrPresence.Always, code.Presence);
        Assert.Equal([AnyString, AnyNumber, new IrScalar(IrScalarKind.Boolean, null, null), ObjectOrArray], Assert.IsType<IrUnion>(code.Type).Variants);
    }

    [Theory]
    [InlineData("SELECT JSON_QUERY(@p) AS whole; EXEC dbo.q @p;", "SELECT c FROM OPENJSON(@lines) WITH (c varchar(3) '$.code');")]
    [InlineData("SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.code'); EXEC dbo.q @p;", "SELECT JSON_QUERY(@lines) AS whole;")]
    public void A_whole_read_and_a_key_s_read_meet_through_a_call(string body, string callee)
    {
        var document = InferProcedure.Infer("dbo.p",
            ("q.sql", $"CREATE PROCEDURE dbo.q @lines nvarchar(max) AS {callee}"),
            ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS\n{body}"));

        Assert.Equal(AnyJson, Field(document, "code").Type);
    }

    [Fact]
    public void Two_objects_read_at_one_place_are_each_kept_whole_where_either_is()
    {
        // The key is read in the object itself, and the object is kept whole as a row, and the other way round.
        var row = Infer("SELECT JSON_VALUE(@p, '$.a.code') AS c; SELECT whole FROM OPENJSON(@p, '$.a') WITH (whole nvarchar(max) '$' AS JSON);", "@p json");
        var inner = Assert.IsType<IrUnion>(Field(row, "a").Type).Variants.OfType<IrRef>().Select(r => row.Types[r.Name]).First();

        Assert.True(inner.Open);
        Assert.Equal(AnyJson, Assert.Single(inner.Fields).Type);
    }

    [Fact]
    public void The_generated_code_says_why_a_key_of_an_object_kept_whole_has_no_type()
    {
        const string Why = "The procedure's reads don't say what it holds: declare the parameter's JSON to give it a type.";
        var document = Infer("SELECT JSON_QUERY(@p) AS whole, JSON_VALUE(@p, '$.code') AS c;");

        Assert.Contains("Any JSON value. " + Why, ZodEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("Any JSON value. " + Why, ValibotEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("Any JSON value. " + Why, JsonSchemaEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains(Why, TypesEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }

    /// <summary>
    /// An element <c>AS JSON</c> returns is kept whole as any object is, so its keys take any JSON but what their own columns fail on: a boolean at
    /// <c>int</c>, which leaves an array as it was.
    /// </summary>
    [Theory]
    [InlineData("nvarchar(max)")]
    [InlineData("json")]
    public void A_key_of_an_element_returned_as_json_takes_all_but_what_its_column_fails_on(string type)
    {
        var (plain, objects, array, _) = Elements("j nvarchar(max) '$' AS JSON, n int '$.n', m varchar(3) '$.m'", type);

        Assert.Empty(plain);
        Assert.Contains(Assert.IsType<IrUnion>(array.Items).Variants, v => v is IrArray { Items: IrAnyJson });
        var item = Assert.Single(objects);
        Assert.True(item.Open);
        var kinds = Assert.IsType<IrUnion>(item.Fields.Single(f => f.Name == "n").Type).Variants;
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], kinds.OfType<IrScalar>().Select(s => s.Kind));
        Assert.Contains(ObjectOrArray, kinds);
        Assert.Equal(new IrAnyJson(), item.Fields.Single(f => f.Name == "m").Type);
    }
}

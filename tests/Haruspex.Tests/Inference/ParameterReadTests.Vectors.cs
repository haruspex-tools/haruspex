using Haruspex.Collections;
using Haruspex.Emit.JsonSchema;
using Haruspex.Emit.Types;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A <c>WITH</c> column of <c>vector(n)</c>, the one type that takes a JSON array without <c>AS JSON</c>: from a string parameter an array of
/// exactly n numbers, or a string that holds one, and from a <c>json</c> parameter anything, since what the server does there isn't settled. Each
/// rule rests on <c>ParameterReadObservationTests</c>, in the file on vectors.
/// </summary>
public partial class ParameterReadTests
{
    private static EquatableArray<IrType> Variants(IrType type) => type is IrUnion union ? union.Variants : [type];

    private static (int?, int?)[] Counts(IrType type) => [.. Variants(type).OfType<IrArray>().Select(a => (a.MinItems, a.MaxItems))];

    [Theory]
    [InlineData("$.x", IrPresence.Optional)]
    [InlineData("lax $.x", IrPresence.Optional)]
    [InlineData("strict $.x", IrPresence.Always)]
    public void A_vector_column_takes_an_array_of_its_dimensions_or_a_string(string path, IrPresence presence)
    {
        var field = Field(Infer($"SELECT x FROM OPENJSON(@p) WITH (x vector(3) '{path}');"), "x");

        Assert.Equal(presence, field.Presence);
        Assert.True(field.Nullable);
        Assert.Equal(2, Variants(field.Type).Count);
        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(Variants(field.Type)[0]).Kind);
        var array = Assert.IsType<IrArray>(Variants(field.Type)[1]);
        Assert.Equal((3, 3), (array.MinItems, array.MaxItems));
        Assert.False(array.ItemsNullable);
        var item = Assert.IsType<IrScalar>(array.Items);
        Assert.Equal(IrScalarKind.Number, item.Kind);
        Assert.Equal(("-340282356779733623858607532500980858880", "340282356779733623858607532500980858880"), (item.Facets?.Min?.Value, item.Facets?.Max?.Value));
    }

    /// <summary>Under <c>IF</c> it still keeps no other array and no other kind, and the read of another branch keeps what its own type does.</summary>
    [Fact]
    public void A_vector_column_that_may_not_run_keeps_the_same_beside_what_other_reads_keep()
    {
        var alone = Field(Infer("IF @f = 1 SELECT x FROM OPENJSON(@p) WITH (x vector(2) 'strict $.x');"), "x");
        Assert.Equal([(2, 2)], Counts(alone.Type));
        Assert.Equal([IrScalarKind.String], Kinds(alone.Type));
        Assert.True(alone.MayBeRequired);

        const string Either = "IF @f = 1 SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x'); ELSE ";
        Assert.Equal([(2, 2), (3, 3)], Counts(Field(Infer(Either + "SELECT x FROM OPENJSON(@p) WITH (x vector(3) '$.x');"), "x").Type));
        Assert.Equal([(2, 2)], Counts(Field(Infer(Either + "SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x');"), "x").Type));
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], Kinds(Field(Infer(Either + "SELECT x FROM OPENJSON(@p) WITH (x int '$.x');"), "x").Type));
        Assert.Contains(ObjectOrArray, Variants(Field(Infer(Either + "SELECT JSON_QUERY(@p, '$.x') AS x;"), "x").Type));
    }

    /// <summary>One certain to run fails on every array of another length, though another read keeps any.</summary>
    [Theory]
    [InlineData("SELECT JSON_QUERY(@p, '$.x') AS w;")]
    [InlineData("SELECT JSON_QUERY(@p) AS w;")]
    [InlineData("SELECT w FROM OPENJSON(@p) WITH (w nvarchar(max) '$.x' AS JSON);")]
    [InlineData("IF @f = 1 SELECT x FROM OPENJSON(@p) WITH (x vector(3) '$.x');")]
    public void A_vector_column_certain_to_run_refuses_an_array_of_another_length_whatever_else_reads_it(string beside)
    {
        var type = Field(Infer($"SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$.x'); {beside}"), "x").Type;

        Assert.Equal([(2, 2)], Counts(type));
        Assert.Equal([IrScalarKind.String], Kinds(type));
        Assert.Equal(2, Variants(type).Count);
    }

    /// <summary>Two that can't both take a value leave nothing the call takes, so each keeps its own array: a contradiction claims nothing.</summary>
    [Fact]
    public void Two_vector_columns_of_other_lengths_keep_each_its_own_array() =>
        Assert.Equal([(2, 2), (3, 3)], Counts(Field(Infer("SELECT a, b FROM OPENJSON(@p) WITH (a vector(2) '$.x', b vector(3) '$.x');"), "x").Type));

    /// <summary>
    /// An item read itself is an array of its dimensions or a string, or the object the other columns describe. The object in the array's place is
    /// kept, since the column gives NULL for it.
    /// </summary>
    [Fact]
    public void An_item_a_vector_column_reads_itself_is_an_array_of_its_dimensions_or_a_string()
    {
        Assert.Equal(ObjectOrArray, Parameter(Infer("SELECT x FROM OPENJSON(@p) WITH (x vector(2) '$');")).InferredContent);

        var (plain, objects, array, root) = Elements("x vector(2) '$', n int '$.n'");
        Assert.Equal([IrScalarKind.String], plain);
        Assert.Equal([(2, 2)], Counts(array.Items));
        Assert.Equal(["n"], Assert.Single(objects).Fields.Select(f => f.Name));
        Assert.Equal(["n"], root.Fields.Select(f => f.Name));
        Assert.True(array.ItemsNullable);
    }

    /// <summary>
    /// Of a <c>json</c> parameter's key, and of a vector whose base type haruspex doesn't model, nothing is claimed but what every strict column of
    /// a key fails on.
    /// </summary>
    [Theory]
    [InlineData("json", "vector(2)")]
    [InlineData("nvarchar(max)", "vector(2, float16)")]
    [InlineData("json", "vector(2, float16)")]
    public void A_vector_column_of_a_json_parameter_or_of_another_base_type_keeps_any_value(string parameter, string type)
    {
        var lax = Field(Infer($"SELECT x FROM OPENJSON(@p) WITH (x {type} '$.x');", $"@p {parameter}, @f bit"), "x");
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean], Kinds(lax.Type));
        Assert.Contains(ObjectOrArray, Variants(lax.Type));
        Assert.True(lax.Nullable);

        var strict = Field(Infer($"SELECT x FROM OPENJSON(@p) WITH (x {type} 'strict $.x');", $"@p {parameter}, @f bit"), "x");
        Assert.Equal(IrPresence.Always, strict.Presence);
        Assert.Contains(ObjectOrArray, Variants(strict.Type));
        Assert.Equal(parameter != "json", strict.Nullable);
    }

    /// <summary>A callee's vector column says as much of its caller's parameter, and is certain only where the call is.</summary>
    [Theory]
    [InlineData("EXEC dbo.callee @p; SELECT JSON_QUERY(@p, '$.x') AS w;", false, 2)]
    [InlineData("IF @f = 1 EXEC dbo.callee @p; SELECT JSON_QUERY(@p, '$.x') AS w;", true)]
    [InlineData("IF @f = 1 EXEC dbo.callee @p; SELECT x FROM OPENJSON(@p) WITH (x vector(3) '$.x');", false, 3)]
    public void A_callee_s_vector_column_refuses_another_length_only_where_the_call_is_certain_to_run(string body, bool any, params int[] lengths)
    {
        var document = InferProcedure.Infer(
            "dbo.p",
            ("callee.sql", "CREATE PROCEDURE dbo.callee @j nvarchar(max) AS SELECT x FROM OPENJSON(@j) WITH (x vector(2) '$.x');"),
            ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS {body}"));

        var type = Field(document, "x").Type;
        Assert.Equal(any, Variants(type).Contains(ObjectOrArray));
        Assert.Equal(lengths.Select(n => ((int?)n, (int?)n)), Counts(type));
    }

    [Fact]
    public void Every_emitter_writes_a_vector_column_s_array_with_its_length()
    {
        var document = Infer("SELECT x FROM OPENJSON(@p) WITH (x vector(3) '$.x');");

        Assert.Contains(".min(3).max(3)", ZodEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("v.minLength(3), v.maxLength(3)", ValibotEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("string | number[]", TypesEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        var schema = string.Concat(JsonSchemaEmitter.Emit(document).Expected().Where(c => !char.IsWhiteSpace(c)));
        Assert.Contains("\"minItems\":3,\"maxItems\":3", schema, StringComparison.Ordinal);
    }
}

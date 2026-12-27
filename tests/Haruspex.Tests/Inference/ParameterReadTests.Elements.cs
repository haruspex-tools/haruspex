using Haruspex.Emit.JsonSchema;
using Haruspex.Emit.Types;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A <c>WITH</c> column at <c>'$'</c>, which reads each element of an array itself, <c>1</c> of <c>[1,2]</c>, and not a key of it. Alone, it
/// makes the place any object or array; beside named keys, an item is what it keeps or the object they describe. Each rule rests on
/// <c>ParameterReadObservationTests.A_column_at_the_element_itself_reads_an_array_s_plain_values</c> and
/// <c>An_element_read_itself_and_by_a_key_is_a_plain_value_or_the_object</c>.
/// </summary>
public partial class ParameterReadTests
{
    private static readonly IrAnyJson ObjectOrArray = new(ObjectOrArray: true);

    [Theory]
    [InlineData("id int '$'")]
    [InlineData("id varchar(3) 'lax $'")]
    [InlineData("id int 'strict $'")]
    [InlineData("id nvarchar(max) '$' AS JSON")]
    [InlineData("id nvarchar(max) 'strict $' AS JSON")]
    public void A_parameter_read_by_a_column_at_the_element_itself_is_any_object_or_array(string column)
    {
        var parameter = Parameter(Infer($"SELECT id FROM OPENJSON(@p) WITH ({column});"));

        Assert.Equal(ObjectOrArray, parameter.InferredContent);
        Assert.Null(parameter.ContentNotInferred);
        Assert.Equal(ObjectOrArray, Parameter(Infer($"SELECT id FROM OPENJSON(@p) WITH ({column});", "@p json, @f bit")).InferredContent);
    }

    [Theory]
    [InlineData("tag varchar(20) '$'")]
    [InlineData("tag int 'strict $'")]
    [InlineData("tag nvarchar(max) '$' AS JSON")]
    public void A_key_that_holds_a_list_of_plain_values_is_any_object_or_array_and_the_others_keep_their_types(string column)
    {
        var document = Infer($"SELECT JSON_VALUE(@p, '$.name') AS name; SELECT tag FROM OPENJSON(@p, '$.tags') WITH ({column});");

        // A scalar there gives no row and no error (observed), so no read keeps one.
        Assert.False(Root(document).Open);
        Assert.Equal(ObjectOrArray, Field(document, "tags").Type);
        Assert.Equal(IrPresence.Optional, Field(document, "tags").Presence);
        Assert.True(Field(document, "tags").Nullable);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean], Kinds(Field(document, "name").Type));
    }

    /// <summary>What an array's items hold where a column reads them themselves beside a named key, and the object in the array's place.</summary>
    private static (List<IrScalarKind> Plain, List<IrObjectType> Objects, IrArray Array, IrObjectType Root) Elements(string columns, string type = "nvarchar(max)")
    {
        var document = Infer($"SELECT * FROM OPENJSON(@p) WITH ({columns});", $"@p {type}, @f bit");
        var array = Assert.IsType<IrArray>(Assert.IsType<IrUnion>(Parameter(document).InferredContent).Variants[^1]);
        IReadOnlyList<IrType> items = array.Items is IrUnion union ? union.Variants : [array.Items];
        return ([.. items.OfType<IrScalar>().Select(s => s.Kind)], [.. items.OfType<IrRef>().Select(i => document.Types[i.Name])], array, Root(document));
    }

    /// <summary>
    /// An item is a plain value the column at <c>'$'</c> keeps, or the object the keys describe, as closed as it is with no such column. An
    /// array inside the array is a row of NULLs, so it is refused.
    /// </summary>
    [Theory]
    [InlineData("nvarchar(max)")]
    [InlineData("json")]
    public void An_item_read_itself_and_by_a_key_is_a_plain_value_or_the_object_the_keys_describe(string type)
    {
        var (plain, objects, array, root) = Elements("id int '$', n varchar(3) '$.n'", type);

        // int keeps a number and a string, and fails on a boolean.
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], plain);
        Assert.DoesNotContain(array.Items is IrUnion union ? union.Variants : [], v => v is IrArray or IrAnyJson);
        Assert.True(array.ItemsNullable);
        foreach (var described in new[] { Assert.Single(objects), root })
        {
            Assert.False(described.Open);
            var n = Assert.IsType<IrUnion>(Assert.Single(described.Fields).Type);
            Assert.Equal(3, n.Variants.OfType<IrScalar>().Single(s => s.Kind == IrScalarKind.String).Facets?.Length?.Value);
        }
    }

    /// <summary>A kind a strict column certain to run fails on is left out: an object under <c>'strict $'</c>, a plain value or null under a strict key.</summary>
    [Theory]
    [InlineData("id nvarchar(9) 'strict $', n int '$.n'", 3, 0, true)]
    [InlineData("id nvarchar(9) '$', n int 'strict $.n'", 0, 1, false)]
    [InlineData("id nvarchar(9) '$', n int '$.n'", 3, 1, true)]
    public void An_item_of_a_kind_a_strict_column_fails_on_is_refused(string columns, int plain, int objects, bool nullable)
    {
        var elements = Elements(columns);

        Assert.Equal((plain, objects, nullable), (elements.Plain.Count, elements.Objects.Count, elements.Array.ItemsNullable));
    }

    /// <summary>
    /// An object in the array's place is a row too, so a strict column at <c>'$'</c> fails on every one but <c>{}</c>, which gives no row. One
    /// under <c>IF</c> refuses none.
    /// </summary>
    [Fact]
    public void An_object_in_the_place_of_items_a_strict_column_reads_themselves_is_refused_unless_it_is_empty()
    {
        const string Select = "SELECT id, n FROM OPENJSON(@p) WITH (id nvarchar(9) 'strict $', n int '$.n');";

        Assert.Empty(Root(Infer(Select)).Fields);
        Assert.False(Root(Infer(Select)).Open);
        Assert.Equal(["n"], Root(Infer("IF @f = 1 " + Select)).Fields.Select(f => f.Name));
    }

    /// <summary>
    /// <c>AS JSON</c> returns an object or an array inside the array whole from either type of parameter, and gives NULL for a plain value, which
    /// is an item only where another column keeps it. An object in the array's place is returned whole only from a <c>json</c> parameter.
    /// </summary>
    [Theory]
    [InlineData("nvarchar(max)", false)]
    [InlineData("json", true)]
    public void An_item_returned_as_json_is_an_object_or_an_array_and_the_object_is_open_only_from_a_json_parameter(string type, bool open)
    {
        var (_, _, array, root) = Elements("id nvarchar(max) '$' AS JSON, n varchar(3) '$.n'", type);

        Assert.Equal(ObjectOrArray, array.Items);
        Assert.True(array.ItemsNullable);
        Assert.Equal(open, root.Open);
        Assert.Equal(["n"], root.Fields.Select(f => f.Name));

        var beside = Assert.IsType<IrUnion>(Elements("id nvarchar(max) '$' AS JSON, plain int '$', n varchar(3) '$.n'", type).Array.Items);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], beside.Variants.OfType<IrScalar>().Select(s => s.Kind));
        Assert.Equal(ObjectOrArray, beside.Variants[^1]);
        Assert.Equal(3, beside.Variants.Count);
    }

    /// <summary>An array a read returns whole may hold null, with the read that says so, though another read names a key of the object in its place.</summary>
    [Fact]
    public void An_item_of_an_array_returned_whole_may_be_null()
    {
        var document = Infer("SELECT JSON_QUERY(@p) AS whole, JSON_VALUE(@p, '$.a') AS a;");

        var array = Assert.IsType<IrArray>(Assert.IsType<IrUnion>(Parameter(document).InferredContent).Variants[^1]);
        Assert.Equal(new IrAnyJson(), array.Items);
        Assert.Contains("JSON_QUERY(@p)", Assert.Single(array.ItemsNullableBecause).Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// What a strict column fails on is no item, though <c>AS JSON</c> would return it: no object or array where it reads the element itself, and no
    /// array, or object without the key, where it reads a key. The key's value is any plain one, however its own column cuts it.
    /// </summary>
    [Theory]
    [InlineData("nvarchar(max)")]
    [InlineData("json")]
    public void An_item_a_strict_column_fails_on_is_refused_though_another_returns_it_as_json(string type)
    {
        var itself = Assert.IsType<IrUnion>(Elements("j nvarchar(max) '$' AS JSON, s int 'strict $', n varchar(3) '$.n'", type).Array.Items);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], itself.Variants.Select(v => Assert.IsType<IrScalar>(v).Kind));

        var (plain, objects, array, _) = Elements("j nvarchar(max) '$' AS JSON, n varchar(3) 'strict $.n', m varchar(3) '$.m'", type);
        Assert.Empty(plain);
        Assert.IsType<IrRef>(array.Items);
        Assert.False(array.ItemsNullable);
        var item = Assert.Single(objects);
        Assert.True(item.Open);
        var key = Assert.Single(item.Fields, f => f.Presence == IrPresence.Always);
        Assert.Equal("n", key.Name);
        Assert.Equal([new(IrScalarKind.String, null, null), new(IrScalarKind.Number, null, null), new(IrScalarKind.Boolean, null, null)], Assert.IsType<IrUnion>(key.Type).Variants.Cast<IrScalar>());
        Assert.Equal(type != "json", key.Nullable); // a null key fails it only from a json parameter

        // Not certain to run, it fails no call for certain, so every object and array is an item.
        var perhaps = Infer("IF @f = 1 SELECT * FROM OPENJSON(@p) WITH (j nvarchar(max) '$' AS JSON, s int 'strict $', n int 'strict $.n');", $"@p {type}, @f bit");
        Assert.Contains(ObjectOrArray, Assert.IsType<IrUnion>(Assert.IsType<IrArray>(Assert.IsType<IrUnion>(Parameter(perhaps).InferredContent).Variants[^1]).Items).Variants);
    }

    /// <summary>
    /// What a column keeps of an item where it isn't what it keeps of a key's value: a <c>json</c> column only a string's JSON text, and a binary one
    /// anything from a <c>json</c> parameter.
    /// </summary>
    [Fact]
    public void A_json_or_binary_column_keeps_other_items_than_values_of_a_key()
    {
        Assert.Equal([IrScalarKind.String], Elements("id json '$', n int '$.n'").Plain);
        Assert.Equal([IrScalarKind.String], Elements("id json '$', n int '$.n'", "json").Plain);
        var bytes = Assert.IsType<IrUnion>(Elements("id varbinary(9) 'strict $', n varchar(3) '$.n'", "json").Array.Items);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number, IrScalarKind.Boolean], bytes.Variants.OfType<IrScalar>().Select(s => s.Kind));
        Assert.Equal(ObjectOrArray, bytes.Variants[^1]);
        Assert.Empty(Assert.IsType<IrUnion>(Elements("id varbinary(9) '$', n int '$.n'").Array.Items).Variants.OfType<IrAnyJson>());
    }

    /// <summary>A number or a boolean whose text the column at <c>'$'</c> would cut is refused as an item, as it is as a key's value.</summary>
    [Fact]
    public void An_item_whose_text_the_column_would_cut_is_refused_beside_an_object()
    {
        var document = Infer("SELECT id, n FROM OPENJSON(@p) WITH (id varchar(4) '$', n int '$.n');");

        Assert.Contains("A number of more than 4 characters, which varchar(4) doesn't keep whole", ZodEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("A number of more than 4 characters, which varchar(4) doesn't keep whole", ValibotEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }

    /// <summary>The same where the items and the keys are read by two statements.</summary>
    [Fact]
    public void An_item_read_itself_in_one_statement_and_by_a_key_in_another_is_either()
    {
        var document = Infer("SELECT id FROM OPENJSON(@p) WITH (id int '$'); SELECT n FROM OPENJSON(@p) WITH (n varchar(3) '$.n');");

        var items = Assert.IsType<IrUnion>(Assert.IsType<IrArray>(Assert.IsType<IrUnion>(Parameter(document).InferredContent).Variants[^1]).Items);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], items.Variants.OfType<IrScalar>().Select(s => s.Kind));
        Assert.False(document.Types[Assert.Single(items.Variants.OfType<IrRef>()).Name].Open);
    }

    /// <summary>Only where any JSON is accepted does the generated code say so.</summary>
    [Fact]
    public void Items_that_are_plain_values_or_an_object_are_not_said_to_be_any_json()
    {
        var document = Infer("SELECT id, n FROM OPENJSON(@p) WITH (id int '$', n varchar(3) '$.n');");

        Assert.DoesNotContain("don't say what it holds", ZodEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.DoesNotContain("don't say what it holds", TypesEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EXEC dbo.q @p;")]
    [InlineData("IF @f = 1 EXEC dbo.q @p;")]
    public void A_callee_s_column_at_the_element_itself_is_the_caller_s(string body)
    {
        var document = InferProcedure.Infer("dbo.p",
            ("q.sql", "CREATE PROCEDURE dbo.q @lines nvarchar(max) AS SELECT tag FROM OPENJSON(@lines, '$.tags') WITH (tag varchar(20) '$');"),
            ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS\n{body}"));

        Assert.Equal(ObjectOrArray, Field(document, "tags").Type);
    }

    /// <summary>
    /// Where the generated code says any JSON in what the reads give, it says why and what gives it a type: for a parameter, a key, an
    /// array's items, and a key whose array is read element by element.
    /// </summary>
    [Theory]
    [InlineData("SELECT id FROM OPENJSON(@p) WITH (id int '$');")]
    [InlineData("SELECT [key] FROM OPENJSON(@p);")]
    [InlineData("SELECT tag FROM OPENJSON(@p, '$.tags') WITH (tag int '$');")]
    [InlineData("SELECT [key] FROM OPENJSON(@p, '$.tags');")]
    [InlineData("SELECT JSON_QUERY(@p, '$.tags') AS tags;")]
    [InlineData("SELECT tags FROM OPENJSON(@p) WITH (tags nvarchar(max) '$.tags' AS JSON);")]
    public void The_generated_code_says_why_json_the_reads_don_t_describe_has_no_type(string body)
    {
        const string Why = "The procedure's reads don't say what it holds: declare the parameter's JSON to give it a type.";
        var document = Infer(body);

        Assert.Contains(Why, ZodEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains(Why, ValibotEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains(Why, TypesEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        if (body.Contains("tags", StringComparison.Ordinal))
            Assert.Contains(Why, JsonSchemaEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_every_read_describes_says_nothing_of_that() =>
        Assert.DoesNotContain("don't say what it holds", ZodEmitter.Emit(Infer("SELECT JSON_VALUE(@p, '$.a') AS a;")).Expected(), StringComparison.Ordinal);
}

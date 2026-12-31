using System.Text;
using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// JSON_MODIFY's content: the document's shape with the value written at the path, where both are known. The rules are observed in
// FunctionObservationTests.JsonModify.cs; why each is typed as it is, in
// docs/decisions/0160-json-a-function-writes-is-typed-where-its-input-s-shape-is-known.md.
public partial class FunctionTests
{
    private const string Parts = """
        CREATE SCHEMA shop;
        GO
        CREATE TABLE shop.parts (part_id int NOT NULL PRIMARY KEY, spec nvarchar(max) NULL, colour nvarchar(20) NULL, tag nvarchar(10) NOT NULL, extra nvarchar(max) NULL, plain nvarchar(max) NULL);
        GO
        """;

    /// <summary>A part's specification: colour may be left out, size and tags are always there; nothing else.</summary>
    private const string Spec = """
        { "type": "object", "required": ["size", "tags"], "additionalProperties": false, "properties": {
            "colour": { "type": "string" },
            "size": { "type": "integer", "format": "int32" },
            "tags": { "type": "array", "items": { "type": "string" } },
            "a+b": { "type": "integer", "format": "int32" } } }
        """;

    /// <summary>Infers <c>shop.p</c> of <paramref name="body"/> with <c>spec</c> declared as <see cref="Spec"/> and <c>extra</c> as any JSON.</summary>
    private static IrDocument Modified(string body) => ModifiedAs(Spec, body).Expected();

    /// <summary>The same with <c>spec</c> declared as <paramref name="spec"/>, and what was reported.</summary>
    private static Outcome<IrDocument> ModifiedAs(string spec, string body)
    {
        using var dir = new TempDirectory();
        dir.File("db/tables.sql", Parts);
        dir.File("db/p.sql", $"CREATE PROCEDURE shop.p AS\n{body}");
        dir.File("schemas/spec.schema.json", spec);
        dir.File("schemas/any.schema.json", "{}");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var columns = """{ "columns": { "shop.parts.spec": { "jsonSchema": "schemas/spec.schema.json" }, "shop.parts.extra": { "jsonSchema": "schemas/any.schema.json" } } }""";
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes(columns), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return project.Infer(project.Procedures, read.Expected());
    }

    /// <summary>The fields of the object a row's JSON text holds, or a nested object is, at the field <paramref name="name"/>.</summary>
    private static EquatableArray<IrField> Written(IrDocument doc, string name) => Field(doc, name).Type switch
    {
        IrJsonText { Content: IrRef content } => doc.Types[content.Name].Fields,
        IrRef nested => doc.Types[nested.Name].Fields,
        var other => throw new InvalidOperationException($"{name} is {other}: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail))),
    };

    private static IrField Key(IrDocument doc, string name, string key) => Assert.Single(Written(doc, name), f => f.Name == key);

    /// <summary>Why the field <paramref name="name"/>, or anything inside it, is unknown.</summary>
    private static string UnknownAt(IrDocument doc, string name) =>
        Assert.Single(doc.Unknowns, u => u.Path.EndsWith("." + name, StringComparison.Ordinal) || u.Path.Contains("." + name + ".", StringComparison.Ordinal)).Detail;

    [Fact]
    public void Json_modify_of_a_declared_column_keeps_its_shape_with_the_value_written_at_the_path()
    {
        // Json_modify_replaces_a_key_in_its_place_and_adds_a_new_one_at_the_end_of_its_object, and
        // Under_a_lax_path_json_modify_removes_a_key_for_null_and_changes_nothing_where_its_path_finds_no_place: a value that may be
        // NULL removes the key, so the key is left out when null; one never NULL is always there.
        var doc = Modified("""
            SELECT p.part_id, JSON_MODIFY(p.spec, N'$.colour', p.colour) AS spec, JSON_MODIFY(p.spec, N'append $.tags', N'sale') AS tagged,
                   JSON_MODIFY(p.spec, N'$.colour', p.tag) AS painted, JSON_MODIFY(p.spec, N'$.weight', 2) AS weighed
            FROM shop.parts AS p;
            """);

        Assert.Equal([IrNullRule.NullableColumn], Field(doc, "spec").NullableBecause.Select(r => r.Rule));
        Assert.Equal(["colour", "size", "tags", "a+b"], Written(doc, "spec").Select(f => f.Name));
        Assert.Equal(IrPresence.OmittedWhenNull, Key(doc, "spec", "colour").Presence);
        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(Key(doc, "spec", "colour").Type).Kind);
        Assert.Equal(IrPresence.Always, Key(doc, "spec", "size").Presence);
        Assert.Equal(IrPresence.Always, Key(doc, "painted", "colour").Presence);
        Assert.Empty(Key(doc, "painted", "colour").NullableBecause);

        // Appended, the tags are still strings, now at least one: the declared ones or the literal.
        var tags = Assert.IsType<IrArray>(Key(doc, "tagged", "tags").Type);
        Assert.All(Assert.IsType<IrUnion>(tags.Items).Variants, v => Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(v).Kind));
        Assert.Equal(IrPresence.Always, Key(doc, "tagged", "tags").Presence);

        // A key the object doesn't have is added at its end.
        Assert.Equal(["colour", "size", "tags", "a+b", "weight"], Written(doc, "weighed").Select(f => f.Name));
        Assert.Equal(IrPresence.Always, Key(doc, "weighed", "weight").Presence);
    }

    [Fact]
    public void A_null_value_removes_the_key_under_a_lax_path_and_writes_null_under_a_strict_one()
    {
        // Under_a_lax_path_json_modify_removes_a_key_for_null_and_changes_nothing_where_its_path_finds_no_place,
        // Under_a_strict_path_json_modify_writes_null_for_null_and_errs_where_its_path_finds_no_place.
        var doc = Modified("""
            SELECT JSON_MODIFY(p.spec, N'$.size', NULL) AS removed, JSON_MODIFY(p.spec, N'strict $.size', NULL) AS null_written,
                   JSON_MODIFY(p.spec, N'strict $.colour', p.colour) AS strict_colour
            FROM shop.parts AS p;
            """);

        Assert.DoesNotContain(Written(doc, "removed"), f => f.Name == "size");
        Assert.Equal(IrPresence.Always, Key(doc, "null_written", "size").Presence);
        Assert.Equal([IrNullRule.NullLiteral], Key(doc, "null_written", "size").NullableBecause.Select(r => r.Rule));

        // A strict path finds the key or fails, so the key is there, null where the value is.
        Assert.Equal(IrPresence.Always, Key(doc, "strict_colour", "colour").Presence);
        Assert.Equal([IrNullRule.NullableColumn], Key(doc, "strict_colour", "colour").NullableBecause.Select(r => r.Rule));
    }

    [Fact]
    public void Where_a_lax_path_finds_no_place_the_document_is_unchanged_and_a_strict_one_never_gives_a_value()
    {
        // Under_a_lax_path_json_modify_removes_a_key_for_null_and_changes_nothing_where_its_path_finds_no_place,
        // Under_a_strict_path_json_modify_writes_null_for_null_and_errs_where_its_path_finds_no_place.
        var doc = Modified("""
            SELECT JSON_MODIFY(p.spec, N'$.size.x', 1) AS into_scalar, JSON_MODIFY(p.spec, N'$.missing.x', 1) AS missing,
                   JSON_MODIFY(p.spec, N'append $.size', 1) AS append_scalar, JSON_MODIFY(p.spec, N'strict $.missing', 1) AS strict_missing,
                   JSON_MODIFY(p.spec, N'append strict $.size', 1) AS strict_append, JSON_MODIFY(p.spec, N'strict $.size.x', 1) AS strict_into
            FROM shop.parts AS p
            FOR JSON PATH;
            """);

        foreach (var name in new[] { "into_scalar", "missing", "append_scalar" })
            Assert.Equal(["colour", "size", "tags", "a+b"], Written(doc, name).Select(f => f.Name));
        foreach (var name in new[] { "strict_missing", "strict_append", "strict_into" })
            Assert.Contains("every call is an error", UnknownAt(doc, name), StringComparison.Ordinal);
    }

    [Theory]
    // The last step or one on the way, of the document or of an object in it, in an array and past one; a number, NULL and append;
    // lax and strict.
    [InlineData("'$.o[0]', 5")]
    [InlineData("'$.o[0]', NULL")]
    [InlineData("'append $.o[0]', 5")]
    [InlineData("'strict $.o[0]', 5")]
    [InlineData("'append strict $.o[0]', 5")]
    [InlineData("'$[0]', 5")]
    [InlineData("'$.o[0].x', 5")]
    [InlineData("'strict $.o[0].x', 5")]
    [InlineData("'$.i[1][0]', 5")]
    public void Json_modify_at_an_index_of_an_object_is_not_known_since_the_server_s_versions_differ(string write)
    {
        // Under_a_lax_path_json_modify_removes_a_key_for_null_and_changes_nothing_where_its_path_finds_no_place: 2025 leaves the document
        // as it was, and 2022 wrote a key called $
        // (docs/decisions/0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md).
        var doc = Procedure($$"""SELECT t.id, JSON_MODIFY(N'{"o":{"p":1},"i":[1,{"q":2}],"s":1}', {{write}}) AS m FROM dbo.t AS t FOR JSON PATH;""");

        var why = UnknownAt(doc, "m");
        Assert.Contains("is an index of an object, and what SQL Server writes there differs between its versions", why, StringComparison.Ordinal);
        Assert.DoesNotContain("every call is an error", why, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_modify_at_an_index_of_an_object_whose_keys_are_data_is_not_known()
    {
        using var dir = new TempDirectory();
        dir.File("db/tables.sql", Parts);
        dir.File("db/p.sql", "CREATE PROCEDURE shop.p AS\nSELECT p.part_id, JSON_MODIFY(p.spec, N'$[0]', 1) AS m FROM shop.parts AS p FOR JSON PATH;");
        dir.File("schemas/map.schema.json", """{ "type": "object", "additionalProperties": { "type": "integer", "format": "int32" } }""");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "columns": { "shop.parts.spec": { "jsonSchema": "schemas/map.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);

        Assert.Contains("is an index of an object", UnknownAt(project.Infer(project.Procedures, read.Expected()).Expected(), "m"), StringComparison.Ordinal);
    }

    [Fact]
    public void Json_modify_at_an_index_of_a_scalar_or_past_an_array_s_end_leaves_the_document_as_it_was()
    {
        // The other steps that find no place, which no version was seen to write.
        var doc = Procedure("""
            SELECT t.id, JSON_MODIFY(N'{"o":{"p":1},"i":[1,2],"s":1}', '$.s[0]', 5) AS scalar, JSON_MODIFY(N'{"o":{"p":1},"i":[1,2],"s":1}', '$.i[9]', 5) AS past,
                   JSON_MODIFY(N'{"o":{"p":1},"i":[1,2],"s":1}', '$.z[0]', 5) AS missing, JSON_MODIFY(N'{"o":{"p":1},"i":[1,2],"s":1}', '$.i.x', 5) AS array_key
            FROM dbo.t AS t FOR JSON PATH;
            """);

        foreach (var name in new[] { "scalar", "past", "missing", "array_key" })
            Assert.Equal(["o", "i", "s"], Written(doc, name).Select(f => f.Name));
    }

    [Theory]
    [InlineData(1, "1 item")]
    [InlineData(2, "2 items")]
    public void An_index_past_an_array_s_end_is_said_with_the_items_counted(int most, string counted)
    {
        var bounded = $$"""{ "type": "array", "maxItems": {{most}}, "items": { "type": "integer" } }""";
        var literal = most == 1 ? "[1]" : "[1,2]";

        var run = ModifiedAs(bounded, $"""
            SELECT JSON_VALUE(p.spec, '$[5]') AS a, JSON_VALUE(N'{literal}', '$[5]') AS b, JSON_MODIFY(p.spec, N'strict $[5]', 1) AS c, JSON_MODIFY(N'{literal}', N'strict $[5]', 1) AS d
            FROM shop.parts AS p
            FOR JSON PATH;
            """);

        Assert.Contains(run.Diagnostics, d => d.Message.Contains($"the array has at most {counted})", StringComparison.Ordinal));
        Assert.Contains(run.Diagnostics, d => d.Message.Contains($"the array has {counted})", StringComparison.Ordinal));
        Assert.Contains($" is past the end of an array of at most {counted}, and the path is strict", UnknownAt(run.Expected(), "c"), StringComparison.Ordinal);
        Assert.Contains($" is past the end of an array of {counted}, and the path is strict", UnknownAt(run.Expected(), "d"), StringComparison.Ordinal);
    }

    [Fact]
    public void Append_to_a_missing_key_makes_an_array_of_the_value_and_to_an_array_adds_an_item()
    {
        // Json_modify_appends_to_an_array_makes_one_of_a_missing_key_and_changes_nothing_else: NULL is appended as null.
        var doc = Procedure("""
            SELECT JSON_MODIFY(N'{"i":[1,2]}', 'append $.i', 3) AS a, JSON_MODIFY(N'{"i":[1,2]}', 'append $.z', N'x') AS b,
                   JSON_MODIFY(N'{"i":[1,2]}', 'append $.i', v) AS c, JSON_MODIFY(N'[1]', 'append $', 2) AS d
            FROM dbo.t;
            """);

        Assert.Equal(3, Assert.IsType<IrTuple>(Key(doc, "a", "i").Type).Items.Count);
        Assert.Equal(["i", "z"], Written(doc, "b").Select(f => f.Name));
        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(Assert.Single(Assert.IsType<IrTuple>(Key(doc, "b", "z").Type).Items).Type).Kind);
        Assert.Equal([IrNullRule.NullableColumn], Assert.IsType<IrTuple>(Key(doc, "c", "i").Type).Items[2].NullableBecause.Select(r => r.Rule));
        Assert.Equal(2, Assert.IsType<IrTuple>(Assert.IsType<IrJsonText>(Field(doc, "d").Type).Content).Items.Count);
    }

    [Fact]
    public void Json_modify_writes_its_value_as_for_json_does_a_string_escaped_and_json_nested()
    {
        // Json_modify_writes_a_value_as_for_json_does_a_string_escaped_and_json_nested.
        var doc = Procedure("""
            DECLARE @v nvarchar(max) = (SELECT 1 AS x FOR JSON PATH);
            SELECT JSON_MODIFY(N'{}', '$.a', N'{"x":1}') AS text, JSON_MODIFY(N'{}', '$.a', JSON_QUERY(N'{"x":1}')) AS queried,
                   JSON_MODIFY(N'{}', '$.a', (SELECT 1 AS x FOR JSON PATH)) AS built, JSON_MODIFY(N'{}', '$.a', @v) AS variable,
                   JSON_MODIFY(N'{}', '$.a', CAST(1 AS bit)) AS flag, JSON_MODIFY(N'{}', '$.a', JSON_MODIFY(N'{"y":1}', '$.y', 2)) AS chained;
            """);

        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(Key(doc, "text", "a").Type).Kind);
        Assert.IsType<IrRef>(Key(doc, "queried", "a").Type);
        Assert.IsType<IrArray>(Key(doc, "built", "a").Type);
        Assert.IsType<IrJsonText>(Key(doc, "variable", "a").Type);
        Assert.Equal(IrScalarKind.Boolean, Assert.IsType<IrScalar>(Key(doc, "flag", "a").Type).Kind);
        Assert.Equal("y", Assert.Single(doc.Types[Assert.IsType<IrRef>(Key(doc, "chained", "a").Type).Name].Fields).Name);
    }

    [Fact]
    public void For_json_nests_json_modify_s_result_as_json_alone_and_under_json_query_but_not_through_a_variable()
    {
        // Json_modify_nests_as_json_in_for_json_and_the_constructors_but_not_through_a_variable: now that its content is typed, nesting
        // is seen: the key holds the object, not a string.
        var doc = Procedure("""
            DECLARE @m nvarchar(max) = JSON_MODIFY(N'{"a":1}', '$.b', 2);
            SELECT t.id, JSON_MODIFY(N'{"a":1}', '$.b', 2) AS m, JSON_QUERY(JSON_MODIFY(N'{"a":1}', '$.b', 2)) AS q,
                   (SELECT JSON_MODIFY(N'{"a":1}', '$.b', 2)) AS x, @m AS v
            FROM dbo.t AS t
            FOR JSON PATH;
            """);

        foreach (var name in new[] { "m", "q", "x" })
            Assert.Equal(["a", "b"], Written(doc, name).Select(f => f.Name));
        Assert.IsType<IrJsonText>(Field(doc, "v").Type);
    }

    [Fact]
    public void Json_modify_is_unknown_where_the_document_s_shape_or_the_path_is_not_known_saying_which()
    {
        var doc = Modified("""
            DECLARE @path nvarchar(20) = N'$.size';
            SELECT p.part_id, JSON_MODIFY(JSON_QUERY(p.plain), N'$.a', 1) AS plain, JSON_MODIFY(p.spec, @path, 1) AS by_variable,
                   JSON_MODIFY(p.spec, N'$."a+b"', 1) AS spelled
            FROM shop.parts AS p
            FOR JSON PATH;
            """);

        Assert.Contains("document", UnknownAt(doc, "plain"), StringComparison.Ordinal);
        Assert.Contains("path", UnknownAt(doc, "by_variable"), StringComparison.Ordinal);

        // An application may have written a+b with an escape, which the path doesn't find, so the key would be written twice.
        Assert.Contains("twice", UnknownAt(doc, "spelled"), StringComparison.Ordinal);
    }

    [Fact]
    public void Json_modify_of_a_value_whose_json_form_is_not_known_is_unknown_naming_the_value()
    {
        // Json_modify_writes_a_value_whose_json_form_differs_by_row_as_raw_text_where_it_is_not_json: a CASE of a string and
        // JSON_QUERY is written unquoted where it gives the string, so the result may not be JSON at all.
        var doc = Procedure("SELECT t.id, JSON_MODIFY(N'{\"a\":1}', '$.b', CASE WHEN t.id > 1 THEN t.ns ELSE JSON_QUERY(N'{\"x\":1}') END) AS m FROM dbo.t AS t;");

        Unknown(doc, "m");
        Assert.StartsWith("CASE WHEN t.id > 1 THEN t.ns ELSE JSON_QUERY(N'…') END may give text that isn't JSON, which SQL Server may write into the document as it is", Assert.Single(doc.Unknowns, u => u.Path.EndsWith(".m", StringComparison.Ordinal)).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_modify_of_any_json_is_any_object_or_array()
    {
        // A scalar document is an error (13609), so what comes back is an object or an array, of any content.
        var doc = Modified("SELECT JSON_MODIFY(p.extra, N'$.a', 1) AS extra FROM shop.parts AS p;");

        Assert.Equal(new IrJsonText(new IrAnyJson(ObjectOrArray: true)), Field(doc, "extra").Type);
    }

    [Fact]
    public void Json_modify_with_a_path_of_dollar_alone_is_not_modelled_as_sql_server_refuses_it()
    {
        // Json_modify_appends_to_an_array_makes_one_of_a_missing_key_and_changes_nothing_else: $ alone is 13619 unless appended to.
        var doc = Procedure("SELECT JSON_MODIFY(N'[1]', '$', 2) AS a, JSON_MODIFY(N'[1]', 'strict $', 2) AS b FROM dbo.t;");

        Assert.Contains(doc.Unknowns, u => u.Path.EndsWith(".a", StringComparison.Ordinal) && u.Reason == IrUnknownReason.UnsupportedExpression);
        Assert.Contains(doc.Unknowns, u => u.Path.EndsWith(".b", StringComparison.Ordinal) && u.Reason == IrUnknownReason.UnsupportedExpression);
    }

    [Fact]
    public void The_zod_of_a_modified_declared_column_has_the_key_optional_where_its_value_may_be_null()
    {
        var zod = ZodEmitter.Emit(Modified("SELECT p.part_id, JSON_MODIFY(p.spec, N'$.colour', p.colour) AS spec FROM shop.parts AS p FOR JSON PATH;")).Expected();

        Assert.Contains("  colour: z.string().max(20).optional(),\n", zod, StringComparison.Ordinal);
        Assert.Contains("  size: z.int32(),\n", zod, StringComparison.Ordinal);
        Assert.Contains("  tags: z.array(z.string()),\n", zod, StringComparison.Ordinal);
    }
}

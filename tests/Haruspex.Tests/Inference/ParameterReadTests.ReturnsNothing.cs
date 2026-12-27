using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A read that takes any object or array and returns none of it, such as a test that a list isn't empty: it keeps nothing whole, so each key stays as
/// its own reads have it. Rests on <c>ParameterReadObservationTests.An_openjson_whose_value_is_never_read_returns_nothing_of_a_key</c>.
/// </summary>
public partial class ParameterReadTests
{
    /// <summary>A key cut at three characters, in an object or in each object of an array.</summary>
    private const string Cut = "SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.code');";

    /// <summary>Every type the parameter's content reaches, and the content.</summary>
    private static (IrType? Content, List<KeyValuePair<string, IrObjectType>> Types) Content(IrDocument document) =>
        (Parameter(document).InferredContent, [.. document.Types.Where(t => t.Value.Identity?.Path.StartsWith("parameters", StringComparison.Ordinal) == true).OrderBy(t => t.Key, StringComparer.Ordinal)]);

    [Theory]
    [InlineData("IF NOT EXISTS (SELECT NULL FROM OPENJSON(@p)) RETURN;")]
    [InlineData("IF EXISTS (SELECT 1 FROM OPENJSON(@p) AS j) SELECT 1 AS a;")]
    [InlineData("IF EXISTS (SELECT * FROM OPENJSON(@p)) SELECT 1 AS a;")]
    [InlineData("IF EXISTS (SELECT j.* FROM OPENJSON(@p) AS j) SELECT 1 AS a;")]
    [InlineData("IF EXISTS (SELECT value FROM OPENJSON(@p)) SELECT 1 AS a;")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p);")]
    [InlineData("SELECT COUNT_BIG(*) AS n FROM OPENJSON(@p) AS j;")]
    [InlineData("DECLARE @n int = (SELECT COUNT(*) FROM OPENJSON(@p));")]
    [InlineData("SELECT type FROM OPENJSON(@p);")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WHERE type <> 5;")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WHERE value IS NULL;")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WHERE ISJSON(value) = 0;")]
    [InlineData("SELECT l.sku FROM dbo.lines AS l WHERE EXISTS (SELECT 1 FROM OPENJSON(@p));")]
    [InlineData("SELECT * FROM dbo.lines AS l WHERE EXISTS (SELECT 1 FROM OPENJSON(@p));")]
    [InlineData("SELECT l.* FROM dbo.lines AS l CROSS JOIN OPENJSON(@p) AS j;")]
    [InlineData("SELECT 1 AS a FROM OPENJSON(@p) AS j CROSS APPLY (SELECT * FROM dbo.lines) AS l;")]
    [InlineData("SELECT d.value FROM (SELECT 1 AS value) AS d CROSS JOIN OPENJSON(@p) AS j;")]
    [InlineData("INSERT dbo.lines (sku) SELECT 'a' FROM OPENJSON(@p);")]
    [InlineData("DELETE l FROM dbo.lines AS l CROSS JOIN OPENJSON(@p) AS j;")]
    [InlineData("SELECT n FROM OPENJSON(@p) WITH (n varchar(3) '$.code', j nvarchar(max) '$' AS JSON);")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WITH (j nvarchar(max) '$' AS JSON);", "json")]
    [InlineData("IF JSON_QUERY(@p) IS NULL RETURN;")]
    [InlineData("IF (JSON_QUERY(@p, '$')) IS NOT NULL SELECT 1 AS a;")]
    public void A_read_that_returns_nothing_of_the_object_leaves_its_keys_as_their_own_reads_have_them(string look, string type = "nvarchar(max)")
    {
        var parameters = $"@p {type}, @f bit";
        var (content, types) = Content(Infer(Cut, parameters));
        var looked = Infer($"{Cut} {look}", parameters);

        Assert.Equal(content, Parameter(looked).InferredContent);
        Assert.Equal(types, Content(looked).Types);
        Assert.False(Root(looked).Open);
        Assert.Equal(3, Assert.IsType<IrUnion>(Field(looked, "code").Type).Variants.OfType<IrScalar>().First().Facets?.Length?.Value);
    }

    [Theory]
    [InlineData("SELECT value FROM OPENJSON(@p);")]
    [InlineData("SELECT j.VALUE AS v FROM OPENJSON(@p) AS j;")]
    [InlineData("SELECT J.[value] FROM OPENJSON(@p) AS j;")]
    [InlineData("SELECT * FROM OPENJSON(@p);")]
    [InlineData("SELECT j.* FROM dbo.lines AS l CROSS JOIN OPENJSON(@p) AS j;")]
    [InlineData("SELECT * FROM dbo.lines AS l CROSS JOIN OPENJSON(@p) AS j;")]
    [InlineData("SELECT d.v FROM (SELECT * FROM OPENJSON(@p)) AS d(k, v, t);")]
    [InlineData("WITH c AS (SELECT * FROM OPENJSON(@p)) SELECT c.type FROM c;")]
    [InlineData("INSERT dbo.lines (note) SELECT value FROM OPENJSON(@p);")]
    [InlineData("UPDATE l SET note = j.value FROM dbo.lines AS l CROSS JOIN OPENJSON(@p) AS j;")]
    [InlineData("MERGE dbo.lines AS l USING OPENJSON(@p) AS j ON l.sku = j.[key] WHEN MATCHED THEN UPDATE SET note = j.value;")]
    [InlineData("DECLARE @s nvarchar(max); SELECT @s = STRING_AGG(value, ',') FROM OPENJSON(@p);")]
    [InlineData("SELECT CHECKSUM(*) AS c FROM OPENJSON(@p);")]
    [InlineData("SELECT * FROM OPENJSON(@p) PIVOT (COUNT([key]) FOR type IN ([1], [2])) AS v;")]
    [InlineData("SELECT v.[1], v.[2] FROM OPENJSON(@p) PIVOT (COUNT([key]) FOR type IN ([1], [2])) AS v;")]
    [InlineData("SELECT (SELECT j.value) AS v FROM OPENJSON(@p) AS j;")]
    [InlineData("SELECT v.x FROM OPENJSON(@p) AS j CROSS APPLY (SELECT j.*) AS v(k, x, t);")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) GROUP BY value;")]
    [InlineData("SELECT [key] FROM OPENJSON(@p) ORDER BY value;")]
    [InlineData("IF EXISTS (SELECT value FROM OPENJSON(@p) EXCEPT SELECT note FROM dbo.lines) SELECT 1 AS a;")]
    [InlineData("SELECT JSON_QUERY(@p) AS whole;")]
    [InlineData("SELECT ISNULL(JSON_QUERY(@p), N'') AS whole;")]
    [InlineData("SELECT j FROM OPENJSON(@p) WITH (j nvarchar(max) '$' AS JSON);", "json")]
    [InlineData("SELECT * FROM OPENJSON(@p) WITH (j nvarchar(max) '$' AS JSON);", "json")]
    public void A_read_that_may_return_the_object_whole_keeps_any_value_of_its_keys(string whole, string type = "nvarchar(max)")
    {
        var document = Infer($"{Cut} {whole}", $"@p {type}, @f bit");

        Assert.True(Root(document).Open);
        Assert.Equal(AnyJson, Field(document, "code").Type);
    }

    /// <summary>What only a predicate or another read takes from <c>value</c> isn't followed, so it is counted as read.</summary>
    [Theory]
    [InlineData("SELECT JSON_VALUE(value, '$.id') AS id FROM OPENJSON(@p);")]
    [InlineData("SELECT x.id FROM OPENJSON(@p) AS j CROSS APPLY OPENJSON(j.value) WITH (id int) AS x;")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WHERE value = 'a';")]
    [InlineData("SELECT COUNT(value) AS n FROM OPENJSON(@p);")]
    public void A_value_used_only_in_a_predicate_or_as_a_source_is_still_counted_as_read(string body) =>
        Assert.Equal(AnyJson, Field(Infer($"{Cut} {body}"), "code").Type);

    [Theory]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p);")]
    [InlineData("IF NOT EXISTS (SELECT NULL FROM OPENJSON(@p)) RETURN;")]
    [InlineData("SELECT [key] FROM OPENJSON(@p);")]
    [InlineData("IF JSON_QUERY(@p) IS NULL RETURN;")]
    public void A_parameter_only_counted_or_tested_is_any_object_or_array(string body) =>
        Assert.Equal(ObjectOrArray, Parameter(Infer(body)).InferredContent);

    /// <summary>The names of keys come back, so a key no read names is not all lost, and the object takes it. The keys that are read keep their types.</summary>
    [Fact]
    public void An_openjson_that_returns_only_names_leaves_the_object_open_and_its_keys_typed()
    {
        var document = Infer($"{Cut} SELECT [key] FROM OPENJSON(@p);");

        Assert.True(Root(document).Open);
        Assert.Equal(Field(Infer(Cut), "code"), Field(document, "code"));

        // An array has places for names, so its items are as they were.
        var array = Assert.IsType<IrUnion>(Parameter(document).InferredContent).Variants.OfType<IrArray>().Single();
        Assert.False(document.Types[Assert.IsType<IrRef>(array.Items).Name].Open);
    }

    /// <summary>A key only counted or tested, beside others: any object or array there, and the others keep their types.</summary>
    [Theory]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p, '$.items');")]
    [InlineData("IF JSON_QUERY(@p, '$.items') IS NULL RETURN;")]
    [InlineData("SELECT n FROM OPENJSON(@p) WITH (n varchar(3) '$.code', items nvarchar(max) AS JSON);")]
    public void A_key_only_counted_or_tested_is_any_object_or_array(string look)
    {
        var document = Infer($"{Cut} {look}");

        Assert.Equal(ObjectOrArray, Field(document, "items").Type);
        Assert.Equal(Field(Infer(Cut), "code").Type, Field(document, "code").Type);
        Assert.False(Root(document).Open);
    }

    /// <summary>A strict path still fails where it finds nothing, whatever the statement reads of its rows.</summary>
    [Fact]
    public void A_strict_path_only_counted_still_requires_its_key()
    {
        var items = Field(Infer("SELECT COUNT(*) AS n FROM OPENJSON(@p, 'strict $.items'); SELECT sku FROM OPENJSON(@p, '$.items') WITH (sku varchar(3));"), "items");

        Assert.Equal(IrPresence.Always, items.Presence);
        Assert.False(items.Nullable);
        Assert.All(Assert.IsType<IrUnion>(items.Type).Variants, v => Assert.True(v is IrRef or IrArray { Items: IrRef }));
    }

    /// <summary>What a procedure it is passed to only counts keeps nothing of the caller's keys either.</summary>
    [Fact]
    public void A_procedure_called_that_only_counts_keeps_nothing_whole()
    {
        var document = InferProcedure.Infer("dbo.p",
            ("q.sql", "CREATE PROCEDURE dbo.q @lines nvarchar(max) AS SELECT COUNT(*) AS n FROM OPENJSON(@lines);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS\n{Cut} EXEC dbo.q @p;"));

        Assert.False(Root(document).Open);
        Assert.Equal(Field(Infer(Cut), "code").Type, Field(document, "code").Type);
    }

    [Theory]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@lines);", "")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@lines, '$.items');", "items")]
    public void A_place_only_a_procedure_called_counts_is_any_object_or_array(string callee, string key)
    {
        var document = InferProcedure.Infer("dbo.p",
            ("q.sql", $"CREATE PROCEDURE dbo.q @lines nvarchar(max) AS {callee}"),
            ("p.sql", "CREATE PROCEDURE dbo.p @p nvarchar(max), @f bit AS EXEC dbo.q @p;"));

        Assert.Equal(ObjectOrArray, key.Length == 0 ? Parameter(document).InferredContent : Field(document, key).Type);
    }

    /// <summary>A place counted by one read, and with a key read by another as an object of a row, is any array or the object the key describes.</summary>
    [Fact]
    public void A_place_counted_and_read_by_a_key_through_the_object_around_it_is_any_array_or_that_object()
    {
        var document = Infer("SELECT COUNT(*) AS n FROM OPENJSON(@p, '$.a'); SELECT c FROM OPENJSON(@p) WITH (c varchar(3) '$.a.code');");

        // Nothing describes an array there, and the count takes one.
        var a = Assert.IsType<IrUnion>(Field(document, "a").Type);
        Assert.Equal(2, a.Variants.Count);
        Assert.False(document.Types[Assert.IsType<IrRef>(a.Variants[0]).Name].Open);
        Assert.Equal(AnyJson, Assert.IsType<IrArray>(a.Variants[1]).Items);
    }
}

using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A multi-statement function's parameter that its body changes: it holds the call's argument until then, and what it was given after, as a
/// procedure's does. What the server gives is observed in the differential tests' <c>AssignedParameterObservationTests</c>, over the same bodies. Why:
/// docs/decisions/0284-a-parameter-holds-its-argument-until-the-body-assigns-it.md.
/// </summary>
public class AssignedParameterTests
{
    private const string Schema = """
        CREATE TABLE dbo.one (id int NOT NULL PRIMARY KEY, word varchar(10) NULL);
        GO
        CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, n int NOT NULL CHECK (n BETWEEN 5 AND 9), hidden int MASKED WITH (FUNCTION = 'default()') NOT NULL CHECK (hidden BETWEEN 5 AND 9));
        GO
        """;

    private const string Held = "INSERT @r VALUES ((SELECT @p AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER));";

    /// <summary>What the function's column holds, a value of its body's <c>@p</c> as JSON, where the call gives it <paramref name="argument"/>.</summary>
    private static IrDocument Called(string type, string body, string argument, string from = "")
    {
        return InferProcedure.Infer(
            "dbo.p",
            ("schema.sql", Schema),
            ("f.sql", $"CREATE FUNCTION dbo.f (@p {type}) RETURNS @r TABLE (v nvarchar(max) NULL) AS BEGIN {body} RETURN; END;"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT JSON_QUERY(m.v) AS v FROM {from} dbo.f({argument}) AS m FOR JSON PATH;"));
    }

    /// <summary>The key <c>a</c> of what the column holds.</summary>
    private static IrField Key(IrDocument doc) => Assert.Single(Fields(doc, Field(doc, "v").Type));

    [Theory]
    [InlineData("SET @p = NULL;")]
    [InlineData("SELECT @p = NULL;")]
    [InlineData("SELECT @p = NULL FROM dbo.one;")]
    [InlineData("IF (SELECT COUNT(*) FROM dbo.one) = 1 SET @p = NULL;")]
    [InlineData("DECLARE @i int = 0; WHILE @i < 2 BEGIN SET @p = NULL; SET @i += 1; END;")]
    [InlineData("DECLARE @s TABLE (c int NULL); INSERT @s VALUES (NULL); DECLARE c CURSOR LOCAL FOR SELECT s.c FROM @s AS s; OPEN c; FETCH NEXT FROM c INTO @p;")]
    [InlineData("DECLARE @s TABLE (c int NULL); INSERT @s VALUES (5); UPDATE @s SET @p = NULL;")]
    [InlineData("DECLARE @s TABLE (c int NULL); INSERT @s VALUES (5); UPDATE @s SET @p = c = NULL;")]
    [InlineData("SET @p += NULL;")]
    [InlineData("DECLARE @q int; SELECT @p = @q, @q = @p;")]
    public void A_parameter_may_be_null_once_the_body_has_given_it_null(string change)
    {
        Assert.True(Key(Called("int", $"{change} {Held}", "5")).Nullable);
        Assert.False(Key(Called("int", Held, "5")).Nullable);
    }

    [Fact]
    public void A_parameter_changed_after_it_is_read_is_read_as_it_was_given()
    {
        Assert.False(Key(Called("int", $"{Held} SET @p = NULL;", "5")).Nullable);
        Assert.False(Key(Called("int", $"DECLARE @k int = @p; SET @p = NULL; SET @p = @k; {Held}", "5")).Nullable);
    }

    [Fact]
    public void A_guard_that_gives_a_null_parameter_a_value_leaves_it_never_null() =>
        Assert.False(Key(Called("int", $"IF @p IS NULL SET @p = 7; {Held}", "NULL")).Nullable);

    [Theory]
    [InlineData("DEFAULT")]
    [InlineData("5")]
    public void A_parameter_s_default_holds_until_the_body_changes_it(string argument)
    {
        Assert.False(Key(Called("int = 5", Held, argument)).Nullable);
        Assert.True(Key(Called("int = 5", $"SET @p = NULL; {Held}", argument)).Nullable);
    }

    /// <summary>The argument's CHECK bounds what the parameter holds until it holds another value, a masked column's included.</summary>
    [Theory]
    [InlineData("", "5")]
    [InlineData("SET @p = 77;", "-2147483648")]
    [InlineData("SELECT @p = t.hidden FROM dbo.sheet AS t;", "-2147483648")]
    public void A_changed_parameter_loses_the_bounds_of_its_argument(string change, string least) =>
        Assert.Equal(least, ((IrScalar)Key(Called("int", $"{change} {Held}", "s.n", "dbo.sheet AS s CROSS APPLY")).Type).Facets!.Min!.Value);

    [Theory]
    [InlineData("SET @p = (SELECT 'x' AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);")]
    [InlineData("IF (SELECT COUNT(*) FROM dbo.one) = 1 SET @p = (SELECT 'x' AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);")]
    [InlineData("DECLARE @i int = 0; WHILE @i < 2 BEGIN SET @p = (SELECT 'x' AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER); SET @i += 1; END;")]
    public void A_parameter_given_other_json_no_longer_holds_its_argument_s(string change)
    {
        const string Json = "(SELECT 1 AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";
        Assert.Equal(["a"], Keys(Called("nvarchar(max)", "INSERT @r VALUES (@p);", Json)));
        Assert.Empty(Keys(Called("nvarchar(max)", $"{change} INSERT @r VALUES (@p);", Json)));
    }

    [Fact]
    public void A_parameter_given_another_vector_keeps_its_type_s_length()
    {
        const string Vector = "CAST('[1,2]' AS vector(2))";
        Assert.Equal(2, Assert.IsType<IrArray>(Key(Called("vector(2)", $"SET @p = {Vector}; {Held}", Vector)).Type).MinItems);
    }

    /// <summary>The cursor's query takes the parameter as it was at its DECLARE, which isn't followed: any value of its type, as for a variable.</summary>
    [Fact]
    public void A_cursor_s_query_reads_a_parameter_as_any_value_of_its_type()
    {
        const string Fetched = "OPEN c; DECLARE @q int; FETCH NEXT FROM c INTO @q; SET @p = @q;";
        Assert.True(Key(Called("int", $"DECLARE c CURSOR LOCAL FOR SELECT @p; {Fetched} {Held}", "5")).Nullable);
        Assert.True(Key(Called("int", $"SET @p = NULL; DECLARE c CURSOR LOCAL FOR SELECT @p; SET @p = 5; {Fetched} {Held}", "5")).Nullable);
    }

    /// <summary>The keys of the JSON the column holds; none where its shape isn't known.</summary>
    private static string[] Keys(IrDocument doc) => Field(doc, "v").Type is IrUnknownType ? [] : [.. Fields(doc, Field(doc, "v").Type).Select(f => f.Name).OfType<string>()];
}

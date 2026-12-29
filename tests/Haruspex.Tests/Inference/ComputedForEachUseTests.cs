using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The server puts an inline function's argument where its parameter is read and computes it for each use, with no CLR function in it.
/// A test proves nothing of one that may give another value each time. Observed in the differential tests'
/// <c>ComputedForEachUseObservationTests</c>; decision 0150.
/// </summary>
public class ComputedForEachUseTests
{
    private const string Coin = "NULLIF(ABS(CHECKSUM(NEWID())) % 2, 0)";

    private static readonly (string, string)[] Schema =
    [
        ("item.sql", "CREATE TABLE inv.item (id int NOT NULL PRIMARY KEY, seen int NULL, doc xml NULL);"),
        ("coin.sql", $"CREATE VIEW inv.coin AS SELECT {Coin} AS v;"),
        ("coin_of.sql", "CREATE FUNCTION inv.coin_of(@a int) RETURNS int AS BEGIN RETURN (SELECT c.v FROM inv.coin AS c); END;"),
        ("given.sql", "CREATE FUNCTION inv.given(@w int) RETURNS TABLE AS RETURN SELECT @w AS r WHERE @w IS NOT NULL;"),
        ("given_on.sql", "CREATE FUNCTION inv.given_on(@w int) RETURNS TABLE AS RETURN SELECT t.r FROM inv.given(@w) AS t;"),
    ];

    private static IrDocument Procedure(string body, params string[] more) =>
        InferProcedure.Infer("dbo.p", [.. Schema, .. more.Select((sql, i) => ($"m{i}.sql", sql)), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}")]);

    private static string Tested(string body) => $"CREATE FUNCTION inv.tested(@v int) RETURNS TABLE AS RETURN {body};";

    private static void Nullable(IrDocument doc, IrNullRule rule)
    {
        AllTyped(doc);
        Assert.Contains(Field(doc, "r").NullableBecause, r => r.Rule == rule);
    }

    private static void NeverNull(IrDocument doc)
    {
        AllTyped(doc);
        Assert.Empty(Field(doc, "r").NullableBecause);
    }

    // ---- an inline function's argument --------------------------------------------------------------------------------

    /// <summary>The queries of an inline function that test its parameter and give it.</summary>
    public static TheoryData<string> TestedParameters =>
    [
        "SELECT @v AS r WHERE @v IS NOT NULL",
        "SELECT @v AS r WHERE @v = 1",
        "SELECT CASE WHEN @v IS NOT NULL THEN @v ELSE 0 END AS r",
        "SELECT IIF(@v IS NULL, 0, @v) AS r",
        "SELECT COALESCE(@v, 0) AS r",
        "SELECT MAX(@v) AS r FROM inv.item AS k WHERE @v IS NOT NULL GROUP BY k.id",
        "SELECT @v AS r FROM inv.item AS k GROUP BY k.id HAVING @v IS NOT NULL",
        "SELECT @v AS r WHERE @v IS NOT NULL UNION ALL SELECT 0",
        "SELECT t.r FROM inv.given(@v) AS t",
        "SELECT t.r FROM inv.given_on(@v) AS t",
    ];

    [Theory]
    [MemberData(nameof(TestedParameters))]
    public void A_test_proves_nothing_of_a_parameter_given_an_argument_that_differs_each_time(string body) =>
        Nullable(Procedure($"SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested({Coin}) AS t;", Tested(body)), IrNullRule.ReadTwice);

    [Theory]
    [InlineData("CASE WHEN CRYPT_GEN_RANDOM(1) > 0x80 THEN 1 END")]
    [InlineData("IIF(RAND() < 0.5, NULL, 1)")]
    [InlineData("(SELECT c.v FROM inv.coin AS c)")]
    [InlineData("inv.coin_of(i.id)")]
    public void A_parameter_given_any_call_or_subquery_that_may_differ_is_read_twice(string argument) =>
        Nullable(Procedure($"SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested({argument}) AS t;", Tested("SELECT @v AS r WHERE @v IS NOT NULL")), IrNullRule.ReadTwice);

    [Fact]
    public void The_reason_is_at_the_argument()
    {
        var doc = Procedure($"SELECT t.r FROM inv.item AS i\nCROSS APPLY inv.given({Coin}) AS t;");

        var twice = Assert.Single(Field(doc, "r").NullableBecause, r => r.Rule == IrNullRule.ReadTwice);
        Assert.Equal("p.sql:3:23", twice.At);
    }

    // A column is computed before the function is given it, and a stored value, a variable and a constant hold one value.
    [Theory]
    [MemberData(nameof(TestedParameters))]
    public void A_test_proves_a_parameter_given_a_value_computed_before(string body)
    {
        foreach (var query in new[]
        {
            "SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested(i.seen) AS t;",
            "SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested(NULLIF(i.id % 2, 0)) AS t;",
            $"SELECT t.r FROM (SELECT {Coin} AS c FROM inv.item AS i) AS x CROSS APPLY inv.tested(x.c) AS t;",
            $"DECLARE @c int = {Coin}; SELECT t.r FROM inv.tested(@c) AS t;",
            "SELECT t.r FROM inv.tested(1) AS t;",
        })
        {
            NeverNull(Procedure(query, Tested(body)));
        }
    }

    [Fact]
    public void A_column_that_holds_such_a_parameter_is_proved_by_a_test_of_the_column() =>
        NeverNull(Procedure(
            $"SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested({Coin}) AS t WHERE t.r IS NOT NULL;",
            Tested("SELECT k.id, @v AS r FROM inv.item AS k")));

    [Fact]
    public void A_function_given_a_column_that_holds_such_a_parameter_tests_one_value() =>
        NeverNull(Procedure(
            $"SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested({Coin}) AS t;",
            Tested("SELECT t.r FROM (SELECT @v AS c FROM inv.item AS k WHERE k.id = 1) AS x CROSS APPLY inv.given(x.c) AS t")));

    [Fact]
    public void A_multi_statement_functions_parameter_holds_the_value_it_was_given() =>
        NeverNull(Procedure(
            $"SELECT t.r FROM inv.item AS i CROSS APPLY inv.stored({Coin}) AS t;",
            "CREATE FUNCTION inv.stored(@v int) RETURNS @t TABLE (r int NOT NULL) AS BEGIN INSERT @t SELECT @v WHERE @v IS NOT NULL; RETURN; END;"));

    [Fact]
    public void A_json_object_of_such_a_parameter_may_lack_its_key()
    {
        var written = "SELECT (SELECT @v AS a, 1 AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS r WHERE @v IS NOT NULL";
        var differs = Procedure($"SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested({Coin}) AS t;", Tested(written));
        var stored = Procedure("SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested(i.seen) AS t;", Tested(written));

        Assert.Contains("read-twice", IrJsonWriter.Write(differs), StringComparison.Ordinal);
        Assert.DoesNotContain("read-twice", IrJsonWriter.Write(stored), StringComparison.Ordinal);
    }
}

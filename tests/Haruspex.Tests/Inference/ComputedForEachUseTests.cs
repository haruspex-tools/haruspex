using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Two places where the server puts an expression where its value is read and computes it for each use, with no CLR function in it:
/// an inline function's argument, and a column of a <c>VALUES</c> list of several rows or of a <c>UNION ALL</c> that reads no table.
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

    // ---- a list that reads no table -----------------------------------------------------------------------------------

    /// <summary>Where a list may stand; {0} is one of its values, read as <c>x.v</c>.</summary>
    private static readonly string[] Places =
    [
        "inv.item AS i CROSS APPLY (VALUES ({0}), (1)) AS x(v)",
        "inv.item AS i OUTER APPLY (VALUES (1), ({0})) AS x(v)",
        "inv.item AS i CROSS APPLY (SELECT {0} AS v UNION ALL SELECT 1) AS x",
        "inv.item AS i CROSS APPLY (SELECT 5 AS v EXCEPT SELECT 1 UNION ALL SELECT {0}) AS x",
        "inv.item AS i CROSS JOIN (VALUES ({0}), (CAST(1 AS bigint))) AS x(v)",
        "inv.item AS i JOIN (SELECT 1 AS k, {0} AS v UNION ALL SELECT 2, 1) AS x ON x.k < i.id",
        "inv.item AS i CROSS APPLY (SELECT y.v FROM (VALUES ({0}), (1)) AS y(v)) AS x",
        "inv.item AS i CROSS APPLY (SELECT y.v FROM (SELECT {0} AS v) AS y UNION ALL SELECT 1) AS x",
        "inv.item AS i CROSS APPLY (SELECT y.v FROM (VALUES ({0})) AS y(v) UNION ALL SELECT 1) AS x",
        "(VALUES ({0}), (1)) AS x(v)",
        "(SELECT {0} AS v UNION ALL SELECT 1) AS x",
    ];

    /// <summary>What tests the value; {0} is the FROM.</summary>
    private static readonly string[] Tests =
    [
        "SELECT x.v AS r FROM {0} WHERE x.v IS NOT NULL;",
        "SELECT CASE WHEN x.v IS NOT NULL THEN x.v ELSE 1 END AS r FROM {0};",
        "SELECT COALESCE(x.v, 1) AS r FROM {0};",
        "SELECT ISNULL(x.v, 1) AS r FROM {0} WHERE x.v IS NOT NULL;",
        "SELECT x.v AS r FROM {0} GROUP BY x.v HAVING x.v IS NOT NULL;",
    ];

    public static TheoryData<string, string> PlacesAndTests =>
    [
        .. from place in Places
        from test in Tests
        select (place, test),
    ];

    private static string With(string text, string value) => text.Replace("{0}", value, StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(PlacesAndTests))]
    public void A_test_proves_nothing_of_a_value_that_differs_each_time_in_a_list_that_reads_no_table(string place, string test) =>
        Nullable(Procedure(With(test, With(place, Coin))), IrNullRule.ComputedAgain);

    [Theory]
    [MemberData(nameof(PlacesAndTests))]
    public void A_test_proves_a_value_of_such_a_list_that_reads_only_columns_and_constants(string place, string test) =>
        NeverNull(Procedure(With(test, With(place, place.Contains("APPLY", StringComparison.Ordinal) ? "NULLIF(i.id % 2, 0)" : "NULLIF(LEN('ab'), 0)"))));

    [Theory]
    [InlineData("CASE WHEN CRYPT_GEN_RANDOM(1) > 0x80 THEN 1 END", "CRYPT_GEN_RANDOM(1)")]
    [InlineData("IIF(RAND(CHECKSUM(NEWID())) < 0.5, NULL, 1)", "NEWID()")]
    [InlineData("inv.coin_of(i.id)", "inv.coin_of(i.id)")]
    [InlineData("CASE WHEN {fn RAND()} < 0.5 THEN 1 END", "{fn RAND()}")]
    [InlineData("CASE WHEN HOST_NAME() = 'a' THEN 1 END", "HOST_NAME()")]
    [InlineData("CASE WHEN CURRENT_USER = 'a' THEN 1 END", "CURRENT_USER")]
    [InlineData("NULLIF(@@SPID, 60)", "@@SPID")]
    [InlineData("CASE WHEN NEW_FUNCTION(i.id) = 1 THEN 1 END", "NEW_FUNCTION(i.id)")]
    [InlineData("CASE WHEN far.pick(i.id) = 1 THEN 1 END", "far.pick(i.id)")]
    [InlineData("CASE WHEN inv.dice::Pick() = 1 THEN 1 END", "inv.dice::Pick()")]
    public void Any_call_not_known_to_give_one_value_counts_and_the_reason_names_it(string value, string call)
    {
        var doc = Procedure($"SELECT x.v AS r FROM inv.item AS i CROSS APPLY (VALUES ({value}), (1)) AS x(v) WHERE x.v IS NOT NULL;");

        var again = Assert.Single(Field(doc, "r").NullableBecause, r => r.Rule == IrNullRule.ComputedAgain);
        Assert.StartsWith(call, again.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CASE WHEN GETDATE() > '2000-01-01' THEN 1 END")]
    [InlineData("CASE WHEN GETUTCDATE() > '2000-01-01' THEN 1 END")]
    [InlineData("CASE WHEN SYSDATETIME() > '2000-01-01' THEN 1 END")]
    [InlineData("CASE WHEN SYSUTCDATETIME() > '2000-01-01' THEN 1 END")]
    [InlineData("CASE WHEN SYSDATETIMEOFFSET() > '2000-01-01' THEN 1 END")]
    [InlineData("CASE WHEN CURRENT_TIMESTAMP > '2000-01-01' THEN 1 END")]
    [InlineData("CASE WHEN CURRENT_DATE > '2000-01-01' THEN 1 END")]
    [InlineData("CASE WHEN RAND() < 0.5 THEN 1 END")]
    [InlineData("CASE WHEN RAND(i.id) < 0.5 THEN 1 END")]
    [InlineData("NULLIF(ROWCOUNT_BIG(), 0)")]
    [InlineData("CASE WHEN SUSER_SNAME() = 'a' THEN 1 END")]
    [InlineData("(SELECT c.v FROM inv.coin AS c)")]
    [InlineData("(SELECT NULLIF(ABS(CHECKSUM(NEWID())) % 2, 0))")]
    [InlineData("i.seen")]
    [InlineData("CASE WHEN i.doc.value('(/a)[1]', 'int') = 1 THEN 1 END")]
    public void A_test_proves_a_value_of_such_a_list_observed_to_hold(string value) =>
        NeverNull(Procedure($"SELECT x.v AS r FROM inv.item AS i CROSS APPLY (VALUES ({value}), (1)) AS x(v) WHERE x.v IS NOT NULL;"));

    [Theory]
    [InlineData("SELECT x.v AS r FROM inv.item AS i CROSS APPLY (VALUES ({0})) AS x(v) WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT x.v AS r FROM inv.item AS i CROSS APPLY (SELECT {0} AS v) AS x WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT x.v AS r FROM inv.item AS i CROSS APPLY (SELECT {0} AS v UNION SELECT 1) AS x WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT x.v AS r FROM inv.item AS i CROSS APPLY (SELECT {0} AS v EXCEPT SELECT 5) AS x WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT x.v AS r FROM (SELECT {0} AS v FROM inv.item AS i UNION ALL SELECT i.id FROM inv.item AS i) AS x WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT x.v AS r FROM (SELECT {0} AS c FROM inv.item AS i) AS y CROSS APPLY (VALUES (y.c), (1)) AS x(v) WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT x.v AS r FROM inv.item AS i CROSS APPLY (SELECT {0} AS c) AS y CROSS APPLY (VALUES (y.c), (1)) AS x(v) WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT {0} AS v INTO #k; SELECT x.v AS r FROM (SELECT k.v FROM #k AS k UNION ALL SELECT 1) AS x WHERE x.v IS NOT NULL;")]
    [InlineData("SELECT x.v INTO #k FROM (VALUES ({0}), (1)) AS x(v); SELECT k.v AS r FROM #k AS k WHERE k.v IS NOT NULL;")]
    [InlineData("DECLARE @k TABLE (v int NULL); INSERT @k SELECT x.v FROM (VALUES ({0}), (1)) AS x(v); SELECT k.v AS r FROM @k AS k WHERE k.v IS NOT NULL;")]
    public void A_test_proves_a_value_that_differs_each_time_of_one_row_a_union_a_table_a_column_and_stored_rows(string query) =>
        NeverNull(Procedure(With(query, Coin)));

    [Fact]
    public void A_view_a_ctes_and_an_inline_functions_list_are_computed_again_as_any_other()
    {
        var list = $"SELECT {Coin} AS v UNION ALL SELECT 1";

        Nullable(Procedure("SELECT x.v AS r FROM inv.item AS i CROSS JOIN inv.listed AS x WHERE x.v IS NOT NULL;", $"CREATE VIEW inv.listed AS {list};"), IrNullRule.ComputedAgain);
        Nullable(Procedure($"WITH x AS ({list}) SELECT x.v AS r FROM x WHERE x.v IS NOT NULL;"), IrNullRule.ComputedAgain);
        Nullable(Procedure("SELECT x.v AS r FROM inv.listed() AS x WHERE x.v IS NOT NULL;", "CREATE FUNCTION inv.listed() RETURNS TABLE AS RETURN SELECT c.v FROM inv.coin AS c UNION ALL SELECT 1;"), IrNullRule.ComputedAgain);
        Nullable(Procedure("SELECT x.v AS r FROM inv.coin AS c CROSS APPLY (SELECT d.v FROM inv.coin AS d UNION ALL SELECT 1) AS x WHERE x.v IS NOT NULL;"), IrNullRule.ComputedAgain);
        Nullable(Procedure($"SELECT x.v AS r FROM inv.item AS i CROSS APPLY inv.tested({Coin}) AS x WHERE x.v IS NOT NULL;", Tested("SELECT @v AS v UNION ALL SELECT 1")), IrNullRule.ComputedAgain);
        Nullable(Procedure($"SELECT u.r FROM (SELECT i.id, x.a FROM inv.item AS i CROSS APPLY (VALUES ({Coin}), (1)) AS x(a)) AS y UNPIVOT (r FOR c IN (a)) AS u;"), IrNullRule.ComputedAgain);
    }

    [Fact]
    public void An_inline_functions_parameter_in_such_a_list_is_as_its_argument()
    {
        const string body = "SELECT x.g AS r FROM (VALUES (@v), (1)) AS x(g) WHERE x.g IS NOT NULL";

        Nullable(Procedure($"SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested({Coin}) AS t;", Tested(body)), IrNullRule.ComputedAgain);
        NeverNull(Procedure("SELECT t.r FROM inv.item AS i CROSS APPLY inv.tested(i.seen) AS t;", Tested(body)));
    }

    // ---- more than whether it is NULL ---------------------------------------------------------------------------------

    private const string Die = "ABS(CHECKSUM(NEWID())) % 5";

    /// <summary>The values a filter leaves a list's column, one of whose values is the given one; null when none are claimed.</summary>
    private static string? Left(string value, string other, string where)
    {
        var doc = Procedure($"SELECT x.v AS r FROM inv.item AS i CROSS APPLY (VALUES ({value}), ({other})) AS x(v) WHERE {where};");
        AllTyped(doc);
        return Assert.IsType<IrScalar>(Field(doc, "r").Type).Facets?.Values is { } values ? string.Join(",", values.Items.Select(v => v.ToString())) : null;
    }

    [Theory]
    [InlineData("x.v IN (1, 2)")]
    [InlineData("x.v = 1")]
    public void A_filter_to_a_set_leaves_a_lists_value_that_differs_each_time_no_set(string where)
    {
        Assert.Null(Left(Die, "1", where));
        Assert.NotNull(Left("i.seen", "i.id", where));
    }

    [Fact]
    public void A_filter_to_a_word_leaves_both_words_of_a_lists_value_that_differs_each_time()
    {
        // A filter to a word leaves no word out of any derived column, whose collation is its query's; a number it does (above).
        Assert.Contains("shut", Left("IIF(ABS(CHECKSUM(NEWID())) % 2 = 0, 'open', 'shut')", "'open'", "x.v = 'open'"), StringComparison.Ordinal);
        Assert.Contains("shut", Left("IIF(i.id > 5, 'open', 'shut')", "'open'", "x.v = 'open'"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x.v BETWEEN 1 AND 3")]
    [InlineData("x.v > 0")]
    public void A_filter_to_a_range_claims_no_range_of_a_lists_value(string where)
    {
        var doc = Procedure($"SELECT x.v AS r FROM inv.item AS i CROSS APPLY (VALUES ({Die}), (1)) AS x(v) WHERE {where};");

        // An int's own range, and nothing of the filter's.
        var facets = Assert.IsType<IrScalar>(Field(doc, "r").Type).Facets;
        Assert.Null(facets?.Values);
        Assert.Equal(("-2147483648", "2147483647"), (facets?.Min?.Value, facets?.Max?.Value));
    }

    [Fact]
    public void A_json_object_of_a_lists_tested_value_may_lack_its_key()
    {
        const string query = "SELECT (SELECT x.v AS a, 1 AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS r FROM inv.item AS i CROSS APPLY (VALUES ({0}), (1)) AS x(v) WHERE x.v IS NOT NULL;";

        Assert.Contains("computed-again", IrJsonWriter.Write(Procedure(With(query, Coin))), StringComparison.Ordinal);
        Assert.DoesNotContain("computed-again", IrJsonWriter.Write(Procedure(With(query, "i.seen"))), StringComparison.Ordinal);
    }
}

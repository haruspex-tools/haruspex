using System.Globalization;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    // Each function with syntax of its own, which ScriptDom reads as a plain call where the name is in brackets, and some without.
    [Theory]
    [InlineData("[LEFT](s, 1)")]
    [InlineData("\"LEFT\"(s, 1)")]
    [InlineData("[RIGHT](s, 1)")]
    [InlineData("[COALESCE](n, 2)")]
    [InlineData("[NULLIF](n, 2)")]
    [InlineData("[CONVERT](n, 1)")]
    [InlineData("[TRY_CONVERT](n, 1)")]
    [InlineData("[CAST](n)")]
    [InlineData("[TRY_CAST](n)")]
    [InlineData("[PARSE](s)")]
    [InlineData("[TRY_PARSE](s)")]
    [InlineData("[IIF](n, 1, 2)")]
    [InlineData("[CURRENT_TIMESTAMP]()")]
    [InlineData("[USER]()")]
    [InlineData("[LEN](s)")]
    [InlineData("[COUNT](n)")]
    [InlineData("[no_such](n)")]
    public void A_built_in_functions_name_in_brackets_or_quotes_calls_nothing(string call)
    {
        // Where a value may stand, in what is worked out before it is typed too: none stops the run.
        var name = call[1..call.IndexOfAny([']', '"'], 1)];
        foreach (var place in new[] { "{0}", "ISNULL({0}, 1)", "CASE WHEN {0} IS NULL THEN 1 ELSE {0} END", "CONCAT('a', {0})", "(SELECT {0})", "-{0}", "{0} + 1", "CAST({0} AS int)" })
            Procedure($"SELECT 1 AS one, {string.Format(CultureInfo.InvariantCulture, place, call)} AS a FROM dbo.t WHERE {call} = {call} ORDER BY {call};");
        InferProcedure.Infer("dbo.p", ("t.sql", $"CREATE TABLE dbo.t (n int, s varchar(9), c AS {call}, d int DEFAULT {call}, CHECK ({call} > 1));"), ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT c, d FROM dbo.t;"));

        var doc = Procedure($"SELECT 5 AS five, {call} AS a FROM dbo.t;");
        Assert.Null(doc.Objects[0].Results);
        Assert.StartsWith($"dbo.p: it calls {call[..(name.Length + 2)]} by a name in brackets or quotes without a schema, which SQL Server refuses (error 102)", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Parsename_is_nvarchar_128_always_out_of_range_and_overflows_from_a_bigint_part()
    {
        // Parsename_is_nvarchar_128_and_null_for_a_part_it_cannot_find_or_a_name_it_cannot_read.
        var doc = Procedure("""
            SELECT PARSENAME(s, 1) AS a, PARSENAME(ns, n) AS b, PARSENAME(REPLACE(c, '-', '.'), ti) AS c, PARSENAME(nm, bi) AS d,
                   PARSENAME('a.b.c', 1) AS e, PARSENAME(n, 1) AS f, PARSENAME(s, s) AS g
            FROM dbo.t;
            """);
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "a"));
        Assert.Equal("nvarchar(128) nullable-column out-of-range", Typed(doc, "b"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "c"));
        Assert.Equal("nvarchar(128) nullable-column nullable-column out-of-range arithmetic-overflow", Typed(doc, "d"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "e"));
        Unknown(doc, "f");
        Unknown(doc, "g");
    }

    [Fact]
    public void Db_name_is_nvarchar_128_never_null_without_an_id_and_out_of_range_with_one()
    {
        // Db_name_is_nvarchar_128_never_null_for_the_current_database_and_null_for_an_id_the_caller_cannot_see.
        var doc = Procedure("SELECT DB_NAME() AS a, DB_NAME(n) AS b, DB_NAME(v) AS c, DB_NAME(1) AS d, DB_NAME(bi) AS e, DB_NAME(s) AS f FROM dbo.t;");
        Assert.Equal("nvarchar(128)", Typed(doc, "a"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "b"));
        Assert.Equal("nvarchar(128) nullable-column out-of-range", Typed(doc, "c"));
        Assert.Equal("nvarchar(128) out-of-range", Typed(doc, "d"));
        Assert.Equal("nvarchar(128) nullable-column out-of-range arithmetic-overflow", Typed(doc, "e"));
        Unknown(doc, "f");
    }
}

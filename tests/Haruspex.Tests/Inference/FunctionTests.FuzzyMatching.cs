namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void The_fuzzy_matching_functions_are_int_or_float_within_their_ranges_and_null_with_their_arguments()
    {
        // The_fuzzy_matching_functions_are_int_but_jaro_winkler_distance_a_float_and_null_only_for_a_null_argument and
        // The_fuzzy_matching_functions_stay_within_their_ranges_over_strings_at_their_edges.
        var doc = Procedure("""
            SELECT EDIT_DISTANCE(s, 'ab') AS a, EDIT_DISTANCE_SIMILARITY(ns, N'ab') AS b, JARO_WINKLER_DISTANCE(c, s) AS c, JARO_WINKLER_SIMILARITY(nc, ns) AS d,
                   EDIT_DISTANCE(s, 'ab', 2) AS e, EDIT_DISTANCE(s, 'ab', v) AS f, EDIT_DISTANCE(s, 'ab', bi) AS g, EDIT_DISTANCE(NULL, s) AS h,
                   EDIT_DISTANCE(s, 'ab', NULL) AS k, EDIT_DISTANCE(s, 'ab', ti) AS l
            FROM dbo.t;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal(("0", "2147483647", "EDIT_DISTANCE"), Range(doc, "a"));
        Assert.Equal("int nullable-column", Typed(doc, "b"));
        Assert.Equal(("0", "100", "EDIT_DISTANCE_SIMILARITY"), Range(doc, "b"));
        Assert.Equal("float", Typed(doc, "c"));
        Assert.Equal(("0", "1", "JARO_WINKLER_DISTANCE"), Range(doc, "c"));
        Assert.Equal("int nullable-column nullable-column", Typed(doc, "d"));
        Assert.Equal(("0", "100", "JARO_WINKLER_SIMILARITY"), Range(doc, "d"));
        Assert.Equal("int", Typed(doc, "e"));
        Assert.Equal("int nullable-column", Typed(doc, "f"));
        Assert.Equal("int nullable-column arithmetic-overflow", Typed(doc, "g"));
        Assert.Equal("int null-literal", Typed(doc, "h"));
        Assert.Equal("int null-literal", Typed(doc, "k"));
        Assert.Equal("int", Typed(doc, "l"));
    }

    [Fact]
    public void Edit_distance_with_a_literal_maximum_from_0_is_at_most_one_more_than_it()
    {
        // Edit_distance_past_a_maximum_from_0_is_one_more_than_it_and_a_negative_one_is_ignored: past m the result is m + 1.
        // Only a literal is read, through parentheses and one sign; -0 is 0. A maximum of int's largest value keeps int's
        // bound, since one more doesn't fit; a negative one, NULL and anything that isn't a literal bound nothing more, though
        // a variable, a column or an expression behaves the same when it runs.
        var doc = Procedure("""
            DECLARE @m int = 2;
            SELECT EDIT_DISTANCE(s, 'ab', 0) AS a, EDIT_DISTANCE(s, 'ab', 2) AS b, EDIT_DISTANCE(s, 'ab', (+2)) AS c, EDIT_DISTANCE(s, 'ab', -0) AS d,
                   EDIT_DISTANCE(s, 'ab', 1000) AS e, EDIT_DISTANCE(s, 'ab', 2147483646) AS f, EDIT_DISTANCE(s, 'ab', 2147483647) AS g,
                   EDIT_DISTANCE(s, 'ab', -1) AS h, EDIT_DISTANCE(s, 'ab', NULL) AS k, EDIT_DISTANCE(s, 'ab', @m) AS l, EDIT_DISTANCE(s, 'ab', n) AS o,
                   EDIT_DISTANCE(s, 'ab', CAST(2 AS smallint)) AS p, EDIT_DISTANCE(s, 'ab', 1 + 1) AS q, EDIT_DISTANCE(s, 'ab', CAST(2 AS bigint)) AS r,
                   EDIT_DISTANCE(s, 'ab', -(2)) AS u
            FROM dbo.t;
            """);
        Assert.Equal(("0", "1", "EDIT_DISTANCE"), Range(doc, "a"));
        Assert.Equal(("0", "3", "EDIT_DISTANCE"), Range(doc, "b"));
        Assert.Equal(("0", "3", "EDIT_DISTANCE"), Range(doc, "c"));
        Assert.Equal(("0", "1", "EDIT_DISTANCE"), Range(doc, "d"));
        Assert.Equal(("0", "1001", "EDIT_DISTANCE"), Range(doc, "e"));
        Assert.Equal(("0", "2147483647", "EDIT_DISTANCE"), Range(doc, "f"));
        foreach (var name in new[] { "g", "h", "k", "l", "o", "p", "q", "r", "u" })
            Assert.Equal((name, ("0", "2147483647", "EDIT_DISTANCE")), (name, Range(doc, name)));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("int null-literal", Typed(doc, "k"));
        Assert.Equal("int arithmetic-overflow", Typed(doc, "r"));
    }

    [Fact]
    public void A_fuzzy_matching_call_the_server_refuses_when_it_is_created_is_not_modelled()
    {
        // The_fuzzy_matching_functions_refuse_max_strings_of_two_kinds_other_types_and_a_sql_collation: a SQL collation, which
        // inference doesn't track, is the one refusal not seen here.
        var doc = Procedure("""
            SELECT EDIT_DISTANCE(vm, s) AS a, EDIT_DISTANCE_SIMILARITY(s, ns) AS b, JARO_WINKLER_DISTANCE(n, s) AS c, EDIT_DISTANCE(s, s, d) AS e,
                   EDIT_DISTANCE(s, s, 'x') AS f, JARO_WINKLER_SIMILARITY(da, s) AS g, EDIT_DISTANCE(nm, ns) AS h
            FROM dbo.t;
            """);
        foreach (var name in new[] { "a", "b", "c", "e", "f", "g", "h" })
            Unknown(doc, name);
    }
}

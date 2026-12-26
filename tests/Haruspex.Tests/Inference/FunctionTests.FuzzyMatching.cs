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
        Assert.Equal(("0", "10", "EDIT_DISTANCE"), Range(doc, "a"));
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
        // Only a literal is read, through parentheses and one sign; -0 is 0. A negative one, NULL and anything that isn't a
        // literal bound nothing more, though a variable, a column or an expression behaves the same when it runs. The first
        // string is an expression, so the length bound is the general one, 8000, and the smaller bound holds.
        var doc = Procedure("""
            DECLARE @m int = 2;
            SELECT EDIT_DISTANCE(s + 'x', 'ab', 0) AS a, EDIT_DISTANCE(s + 'x', 'ab', 2) AS b, EDIT_DISTANCE(s + 'x', 'ab', (+2)) AS c, EDIT_DISTANCE(s + 'x', 'ab', -0) AS d,
                   EDIT_DISTANCE(s + 'x', 'ab', 1000) AS e, EDIT_DISTANCE(s + 'x', 'ab', 2147483646) AS f, EDIT_DISTANCE(s + 'x', 'ab', 2147483647) AS g,
                   EDIT_DISTANCE(s + 'x', 'ab', -1) AS h, EDIT_DISTANCE(s + 'x', 'ab', NULL) AS k, EDIT_DISTANCE(s + 'x', 'ab', @m) AS l, EDIT_DISTANCE(s + 'x', 'ab', n) AS o,
                   EDIT_DISTANCE(s + 'x', 'ab', CAST(2 AS smallint)) AS p, EDIT_DISTANCE(s + 'x', 'ab', 1 + 1) AS q, EDIT_DISTANCE(s + 'x', 'ab', CAST(2 AS bigint)) AS r,
                   EDIT_DISTANCE(s + 'x', 'ab', -(2)) AS u
            FROM dbo.t;
            """);
        Assert.Equal(("0", "1", "EDIT_DISTANCE"), Range(doc, "a"));
        Assert.Equal(("0", "3", "EDIT_DISTANCE"), Range(doc, "b"));
        Assert.Equal(("0", "3", "EDIT_DISTANCE"), Range(doc, "c"));
        Assert.Equal(("0", "1", "EDIT_DISTANCE"), Range(doc, "d"));
        Assert.Equal(("0", "1001", "EDIT_DISTANCE"), Range(doc, "e"));
        Assert.Equal(("0", "8000", "EDIT_DISTANCE"), Range(doc, "f"));
        foreach (var name in new[] { "g", "h", "k", "l", "o", "p", "q", "r", "u" })
            Assert.Equal((name, ("0", "8000", "EDIT_DISTANCE")), (name, Range(doc, name)));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("int null-literal", Typed(doc, "k"));
        Assert.Equal("int arithmetic-overflow", Typed(doc, "r"));
    }

    [Fact]
    public void Edit_distance_is_at_most_the_longer_declared_length_of_its_strings()
    {
        // Edit_distance_is_never_more_than_the_longer_declared_length_of_its_strings: a string of n characters is n edits from
        // any shorter one, and a declared length of n holds at most n characters in every collation. The length is read from
        // a column, a variable, a literal, or a CAST or CONVERT to a type of a stated length, COLLATE being no matter; of
        // anything else only the general bound is known, 8000, or 4000 when both strings are national. A NULL literal makes
        // the result NULL, so it bounds nothing. A literal maximum bounds it too, and the smaller bound holds.
        var doc = NarrowProcedure("""
            DECLARE @v varchar(7) = 'abc', @w nvarchar(3) = N'ab';
            SELECT EDIT_DISTANCE(s, 'ab') AS a, EDIT_DISTANCE(ns, N'abc') AS b, EDIT_DISTANCE(c, s) AS c, EDIT_DISTANCE(nc COLLATE Latin1_General_100_CI_AS, ns) AS d,
                   EDIT_DISTANCE(@v, 'a') AS e, EDIT_DISTANCE(@w, nc) AS f, EDIT_DISTANCE(CAST(s AS varchar(3)), 'a') AS g,
                   EDIT_DISTANCE(CONVERT(nvarchar(30), ns), N'x') AS h, EDIT_DISTANCE(TRY_CAST(s AS char(40)), c) AS k, EDIT_DISTANCE(NULL, s) AS l,
                   EDIT_DISTANCE((s), ('ab')) AS m, EDIT_DISTANCE(s, 'ab', 2) AS o, EDIT_DISTANCE(s, 'ab', 50) AS p, EDIT_DISTANCE('abcd', 'xy') AS q,
                   EDIT_DISTANCE(s + 'x', 'a') AS r, EDIT_DISTANCE(LEFT(ns, 2), nc) AS u, EDIT_DISTANCE(UPPER(s), 'a') AS w,
                   EDIT_DISTANCE(CAST(s AS varchar), 'a') AS x, EDIT_DISTANCE((s) COLLATE Latin1_General_100_CI_AS, 'a') AS y, EDIT_DISTANCE(s + 'x', 'ab', 2) AS z
            FROM dbo.t;
            """);
        foreach (var (name, most) in new[]
                 {
                     ("a", "10"), ("b", "20"), ("c", "10"), ("d", "20"), ("e", "7"), ("f", "4"), ("g", "3"), ("h", "30"), ("k", "40"), ("l", "10"),
                     ("m", "10"), ("o", "3"), ("p", "10"), ("q", "4"), ("r", "8000"), ("u", "4000"), ("w", "8000"), ("x", "8000"), ("y", "8000"), ("z", "3"),
                 })
        {
            Assert.Equal((name, ("0", most, "EDIT_DISTANCE")), (name, Range(doc, name)));
        }
    }

    [Fact]
    public void A_fuzzy_matching_call_the_server_refuses_when_it_is_created_is_not_modelled()
    {
        // The_fuzzy_matching_functions_refuse_max_strings_of_two_kinds_other_types_and_a_sql_collation: a SQL collation, which
        // inference doesn't track, is the one refusal not seen here.
        Refused("EDIT_DISTANCE_SIMILARITY(s, ns)", "nvarchar(20) as argument 2", 8116);
        Refused("EDIT_DISTANCE(vm, s)", "varchar(max) as argument 1", 8116);
        Refused("JARO_WINKLER_DISTANCE(n, s)", "int as argument 1", 8116);
        Refused("EDIT_DISTANCE(s, s, d)", "decimal(9,2) as argument 3", 8116);
        Refused("EDIT_DISTANCE(s, s, 'x')", "varchar as argument 3", 8116);
        Refused("JARO_WINKLER_SIMILARITY(da, s)", "date as argument 1", 8116);
        Refused("EDIT_DISTANCE(nm, ns)", "nvarchar(max) as argument 1", 8116);
    }
}

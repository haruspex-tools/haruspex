using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;

namespace Haruspex.DifferentialTests;

// REGEXP_MATCHES' substring_matches: the JSON it holds for each kind of pattern, how many items, and how FOR JSON nests it.
// docs/built-in-functions.md, "Regular expressions", gives the rules these rest on.
public partial class FunctionObservationTests
{
    [Fact]
    public async Task Substring_matches_is_an_array_of_value_start_and_length_for_each_group_or_for_the_match_without_one()
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // No group: one item, the match itself. A group each otherwise, named or not, nested ones in the order they open, and a
        // non-capturing one none. A group that takes no part gives null in all three keys; one that matches nothing gives "" and 0.
        // start and length count characters, a pair of surrogates as one; the value is escaped as JSON escapes it.
        string[] expected =
        [
            """substring_matches: [{"value":"12","start":3,"length":2}];[{"value":"34","start":7,"length":2}]""",
            """substring_matches: [{"value":"b","start":2,"length":1}];[{"value":"d","start":6,"length":1}]""",
            """substring_matches: [{"value":"a","start":1,"length":1},{"value":"b","start":2,"length":1},{"value":"1","start":3,"length":1}]""",
            """substring_matches: [{"value":"b","start":2,"length":1}]""",
            """substring_matches: [{"value":"a","start":1,"length":1},{"value":"1","start":2,"length":1}];[{"value":"b","start":3,"length":1},{"value":null,"start":null,"length":null}]""",
            """substring_matches: [{"value":"ab","start":1,"length":2},{"value":"a","start":1,"length":1},{"value":"b","start":2,"length":1}]""",
            """substring_matches: [{"value":"","start":1,"length":0}]""",
            """substring_matches: [{"value":"b","start":2,"length":1}]""",
            """substring_matches: [{"value":null,"start":null,"length":null},{"value":"b","start":1,"length":1}]""",
            """substring_matches: [{"value":"é","start":1,"length":1},{"value":"😀","start":2,"length":1}]""",
            """substring_matches: [{"value":"a\"b\\c/\t","start":1,"length":7}]""",
        ];
        Assert.Equal(
            string.Join(" | ", expected),
            (await Run([], """
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'ab12cd34', N'[0-9]+') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'ab12cd34', N'([a-z])[0-9]') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'ab12', N'([a-z])([a-z])([0-9])') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'ab12', N'(?P<letter>[a-z])[0-9]') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'a1b', N'([a-z])([0-9])?') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'ab12', N'(([a-z])([a-z]))') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'ab', N'(x*)a') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'ab', N'(?:a)(b)') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'b', N'(a)|(b)') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'é😀x', N'(.)(.)') AS m;
                SELECT m.substring_matches FROM REGEXP_MATCHES(N'a"b\c/' + NCHAR(9), N'(.+)') AS m;
                """)).ToString());
    }

    public static TheoryData<string, string> Patterns =>
    new()
    {
        { "ab12", "[0-9]" },
        { "ab12", "([a-z])([0-9])" },
        { "ab12", "(?P<x>[a-z])(?:[0-9])" },
        { "ab12", "(?i)(A)(?i:B)" },
        { "ab12", "(?i-s:a)(b)" },
        { "a(b)", "\\((b)\\)" },
        { "(b", "[(](b)" },
        { "]b", "[]()](b)" },
        { "x(b", "[^]()]\\((b)" },
        { "ab", "[[:alpha:]](b)" },
        { "ab", "((a)(b))|(c)" },
        { "a(b", "a\\(b" },
        { "a.b", "a\\.(b)" },
    };

    [Theory]
    [MemberData(nameof(Patterns))]
    public async Task Substring_matches_has_an_item_for_each_group_of_a_literal_pattern_counted_as_the_server_counts_them(string text, string pattern)
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // RegexpGroups counts a literal pattern's groups; the server's count is the number of items, or one for a pattern with none.
        var outcome = (await Run([], $"SELECT (SELECT COUNT(*) FROM OPENJSON(m.substring_matches)) AS items FROM REGEXP_MATCHES(N'{text}', N'{pattern}') AS m;")).ToString();
        var groups = RegexpGroups.Count(pattern);

        Assert.NotNull(groups);
        Assert.StartsWith("items: ", outcome, StringComparison.Ordinal);
        Assert.All(outcome["items: ".Length..].Split(';'), items => Assert.Equal(Math.Max(1, groups.Value).ToString(CultureInfo.InvariantCulture), items));
    }

    [Fact]
    public async Task Substring_matches_nests_as_json_in_for_json_and_through_a_json_variable_but_not_through_a_string()
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // It is json: alone, under JSON_QUERY, through a subquery, a derived table, a constructor and a json variable it nests; through
        // an nvarchar(max) variable, which needs CONVERT (257 otherwise), it is text, escaped as a string.
        string[] expected =
        [
            """JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"s":[{"value":"a","start":1,"length":1}],"q":[{"value":"a","start":1,"length":1}],"x":[{"value":"a","start":1,"length":1}]}]""",
            """JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"s":[{"value":"a","start":1,"length":1}]}]""",
            """o: {"s":[{"value":"a","start":1,"length":1}]}""",
            """JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"j":[{"value":"a","start":1,"length":1}],"v":"[{\"value\":\"a\",\"start\":1,\"length\":1}]"}]""",
        ];
        Assert.Equal(
            string.Join(" | ", expected),
            (await Run([], """
                SELECT m.substring_matches AS s, JSON_QUERY(m.substring_matches) AS q, (SELECT m.substring_matches) AS x FROM REGEXP_MATCHES(N'a1', N'([a-z])') AS m FOR JSON PATH;
                SELECT d.s FROM (SELECT m.substring_matches AS s FROM REGEXP_MATCHES(N'a1', N'([a-z])') AS m) AS d FOR JSON PATH;
                SELECT JSON_OBJECT('s': m.substring_matches) AS o FROM REGEXP_MATCHES(N'a1', N'([a-z])') AS m;
                DECLARE @j json, @v nvarchar(max);
                SELECT @j = m.substring_matches, @v = CONVERT(nvarchar(max), m.substring_matches) FROM REGEXP_MATCHES(N'a1', N'([a-z])') AS m;
                SELECT @j AS j, @v AS v FOR JSON PATH;
                """)).ToString());
        Assert.Equal(257, (await Run([], "DECLARE @v nvarchar(max); SELECT @v = m.substring_matches FROM REGEXP_MATCHES(N'a1', N'([a-z])') AS m;")).Error);
    }

    public static TheoryData<string, string, string> Participation =>
    new()
    {
        { "ab12", "([a-z])(?:([0-9])|x)", "vv" },
        { "aab", "(a)+b", "v" },
        { "aab", "(a){1,2}b", "v" },
        { "b", "(a){0,2}b", "n" },
        { "b", "(a)??b", "n" },
        { "b", "(a)*b", "n" },
        { "b", "((a)c)?b", "nn" },
        { "b", "((a)|b)", "vn" },
        { "b", "(a)|(b)", "nv" },
        { "a1b", "([a-z])([0-9])?", "vv;vn" },
        { "ab", "(x*)a", "v" },
        { "ab12", "(?P<x>[a-z])(?:[0-9])", "v" },
    };

    [Theory]
    [MemberData(nameof(Participation))]
    public async Task Substring_matches_gives_null_only_for_a_group_that_may_take_no_part(string text, string pattern, string expected)
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // Each row's items, v for a value and n for null. A group RegexpGroups reads as always taking part is never null; one beside
        // an alternative, or optional by its quantifier or a group around it, may be, as these show.
        var outcome = (await Run([], $$"""
            SELECT (SELECT STRING_AGG(CASE WHEN JSON_VALUE(o.value, '$.value') IS NULL THEN 'n' ELSE 'v' END, '') WITHIN GROUP (ORDER BY CAST(o.[key] AS int))
                    FROM OPENJSON(m.substring_matches) AS o) AS kinds
            FROM REGEXP_MATCHES(N'{{text}}', N'{{pattern}}') AS m;
            """)).ToString();
        var always = RegexpGroups.Read(pattern);

        Assert.Equal("kinds: " + expected, outcome);
        Assert.NotNull(always);
        foreach (var row in expected.Split(';'))
            Assert.All(always.Select((a, i) => (a, row[i])), g => Assert.False(g.a && g.Item2 == 'n', $"group {pattern} claimed always"));
    }
}


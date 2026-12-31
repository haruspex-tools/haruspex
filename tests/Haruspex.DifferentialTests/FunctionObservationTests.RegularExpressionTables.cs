using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// REGEXP_MATCHES and REGEXP_SPLIT_TO_TABLE as table sources: their columns, when there are rows, how they number them, what they
// refuse and the compatibility level they need. docs/built-in-functions.md, "Regular expressions", gives the rules these rest on.
public partial class FunctionObservationTests
{
    [Fact]
    public async Task Regexp_matches_and_regexp_split_to_table_have_fixed_columns_never_null_and_no_rows_for_a_null_argument()
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // The columns, in order, the string's own type, fixed-length included, for match_value and value; substring_matches is
        // json. Over strings never null the server describes each never null; over a nullable one it describes match_value and
        // value as nullable, as it does the string, though a NULL string gives no rows (below).
        string[] texts = ["CREATE TABLE dbo.obs_text (id int NOT NULL PRIMARY KEY, s varchar(10) NOT NULL, nm nvarchar(max) NOT NULL);"];
        Assert.Equal(
            "match_id bigint not null, start_position int not null, end_position int not null, match_value varchar(10) not null, substring_matches json not null",
            await FirstResultSet.DescribeNullability(server, "SELECT m.* FROM dbo.obs_text AS x CROSS APPLY REGEXP_MATCHES(x.s, 'b') AS m", texts));
        Assert.Equal(
            "value nvarchar(max) not null, ordinal bigint not null",
            await FirstResultSet.DescribeNullability(server, "SELECT v.* FROM dbo.obs_text AS x CROSS APPLY REGEXP_SPLIT_TO_TABLE(x.nm, N',', 'i') AS v", texts));
        Assert.Equal("match_value nchar(4), value char(5)", await Describe($"SELECT m.match_value, v.value FROM {Row} CROSS APPLY REGEXP_MATCHES(x.nc, N'a') AS m CROSS APPLY REGEXP_SPLIT_TO_TABLE(x.c, ',') AS v"));
        Assert.Equal(
            "c,t: substring_matches,json",
            (await Run([], "SELECT m.substring_matches INTO dbo.obs_matched FROM REGEXP_MATCHES('abc', 'b') AS m; SELECT c.name AS c, t.name AS t FROM sys.columns AS c JOIN sys.types AS t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('dbo.obs_matched');")).ToString());

        // A row for each match, numbered from 1, with its first and last position and the groups it captured; none for no match.
        // A piece for each separator, an empty one '' too; one for a string with none, or empty.
        Assert.Equal(
            """match_id,start_position,end_position,match_value,substring_matches: 1,2,3,bc,[{"value":"b","start":2,"length":1},{"value":"c","start":3,"length":1}];2,5,6,bc,[{"value":"b","start":5,"length":1},{"value":"c","start":6,"length":1}] | match_id,start_position,end_position,match_value,substring_matches:  | value,ordinal: a,1;,2;b,3;,4 | value,ordinal: ,1 | value,ordinal: abc,1""",
            (await Run([], """
                SELECT * FROM REGEXP_MATCHES('abc bc', '(b)(c)?');
                SELECT * FROM REGEXP_MATCHES('abc', 'x');
                SELECT * FROM REGEXP_SPLIT_TO_TABLE('a,,b,', ',');
                SELECT * FROM REGEXP_SPLIT_TO_TABLE('', ',');
                SELECT * FROM REGEXP_SPLIT_TO_TABLE('abc', 'x');
                """)).ToString());

        // A NULL string, pattern or flags gives no rows.
        Assert.Equal(
            "a,b,c,d,e,f: 0,0,0,0,0,0",
            (await Run([], """
                DECLARE @n varchar(10) = NULL;
                SELECT (SELECT COUNT(*) FROM REGEXP_MATCHES(@n, 'b')) AS a, (SELECT COUNT(*) FROM REGEXP_MATCHES('abc', @n)) AS b,
                       (SELECT COUNT(*) FROM REGEXP_MATCHES('abc', 'b', @n)) AS c, (SELECT COUNT(*) FROM REGEXP_SPLIT_TO_TABLE(@n, ',')) AS d,
                       (SELECT COUNT(*) FROM REGEXP_SPLIT_TO_TABLE('a,b', @n)) AS e, (SELECT COUNT(*) FROM REGEXP_SPLIT_TO_TABLE('a,b', ',', @n)) AS f;
                """)).ToString());

        // Over a fixed-length string the values aren't padded to the length the server describes.
        Assert.Equal(
            "v,n: [b],1;[   ],3 | v,n: [a],1;[b  ],3",
            (await Run([], """
                SELECT '[' + match_value + ']' AS v, DATALENGTH(match_value) AS n FROM REGEXP_MATCHES(CAST('ab' AS char(5)), 'b|\s+');
                SELECT '[' + value + ']' AS v, DATALENGTH(value) AS n FROM REGEXP_SPLIT_TO_TABLE(CAST('a,b' AS char(5)), ',');
                """)).ToString());
    }

    [Fact]
    public async Task Regexp_matches_and_regexp_split_to_table_number_their_rows_from_1_within_each_call()
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // Under APPLY each outer row's call numbers its own rows from 1, so a number repeats across the outer rows; under OUTER
        // APPLY an outer row with no rows gives NULL in every column.
        string[] setup = ["CREATE TABLE dbo.obs_texts (id int NOT NULL PRIMARY KEY, t varchar(10) NOT NULL); INSERT INTO dbo.obs_texts VALUES (1, 'a,b'), (2, 'c,d'), (3, 'zz');"];
        Assert.Equal(
            "id,ordinal,value,match_id: 1,1,a,1;1,2,b,1;2,1,c,null;2,2,d,null;3,1,zz,null",
            (await Run(setup, """
                SELECT x.id, v.ordinal, v.value, m.match_id
                FROM dbo.obs_texts AS x CROSS APPLY REGEXP_SPLIT_TO_TABLE(x.t, ',') AS v OUTER APPLY REGEXP_MATCHES(v.value, 'a|b') AS m
                ORDER BY x.id, v.ordinal;
                """)).ToString());
        Assert.Equal(
            "match_id bigint null, start_position int null, end_position int null, match_value varchar(10) null, substring_matches json null",
            await FirstResultSet.DescribeNullability(server, "SELECT m.* FROM dbo.obs_texts AS x OUTER APPLY REGEXP_MATCHES(x.t, 'q') AS m", setup));
    }

    [Fact]
    public async Task Regexp_matches_and_regexp_split_to_table_refuse_what_the_scalar_functions_refuse()
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // When the query is compiled (8116): a string that isn't one, a max pattern, flags that are national, max or not a
        // string; a third argument too many (8144). A flag other than c, i, s and m (19303), in a literal too, when it runs: a
        // procedure with one is created, and fails.
        string[] setup = ["CREATE TABLE dbo.obs_regexp (id int NOT NULL PRIMARY KEY, s varchar(10) NOT NULL, vm varchar(max) NOT NULL);"];
        foreach (var call in new[]
        {
            "REGEXP_MATCHES(x.id, 'a')", "REGEXP_MATCHES(x.s, x.vm)", "REGEXP_MATCHES(x.s, 'a', N'i')", "REGEXP_MATCHES(x.s, 'a', x.vm)",
            "REGEXP_MATCHES(x.s, 'a', 1)", "REGEXP_MATCHES(x.s, x.id)", "REGEXP_SPLIT_TO_TABLE(x.id, 'a')", "REGEXP_SPLIT_TO_TABLE(x.s, x.vm)",
            "REGEXP_SPLIT_TO_TABLE(x.s, 'a', N'i')", "REGEXP_SPLIT_TO_TABLE(x.s, 'a', x.vm)", "REGEXP_SPLIT_TO_TABLE(x.s, 'a', 1)",
            "REGEXP_SPLIT_TO_TABLE(x.s, x.id)",
        })
        {
            Assert.Equal((call, 8116), (call, (await Run(setup, $"SELECT r.* FROM dbo.obs_regexp AS x CROSS APPLY {call} AS r;")).Error));
        }

        foreach (var call in new[] { "REGEXP_MATCHES('abc', 'b', 'x')", "REGEXP_MATCHES('abc', 'b', 'I')", "REGEXP_SPLIT_TO_TABLE('abc', 'b', 'x')", "REGEXP_SPLIT_TO_TABLE('abc', 'b', 'I')" })
            Assert.Equal((call, 19303), (call, (await Run([$"CREATE PROCEDURE dbo.obs_flags AS SELECT * FROM {call} AS r;"], "EXEC dbo.obs_flags;")).Error));
        Assert.Equal(8144, (await Run(setup, "SELECT r.* FROM dbo.obs_regexp AS x CROSS APPLY REGEXP_MATCHES(x.s, 'a', 'i', 1) AS r;")).Error);
        Assert.Equal(8144, (await Run(setup, "SELECT r.* FROM dbo.obs_regexp AS x CROSS APPLY REGEXP_SPLIT_TO_TABLE(x.s, 'a', 'i', 1) AS r;")).Error);
    }

    [Fact]
    public async Task Regexp_matches_and_regexp_split_to_table_need_compatibility_level_170()
    {
        await server.NeedsAsync(ServerFeature.RegexpRows);
        // Below 170 SQL Server doesn't find either (208), in a query and when a procedure that reads one runs, though the procedure
        // is created.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync("CREATE OR ALTER PROCEDURE dbo.obs_tables AS SELECT m.match_id, v.ordinal FROM REGEXP_MATCHES('a,b', 'a') AS m CROSS JOIN REGEXP_SPLIT_TO_TABLE('a,b', ',') AS v;", token);
            outcomes.Add($"{level}: {await Outcome(scratch, "SELECT match_id FROM REGEXP_MATCHES('a', 'a');", token)} "
                + $"{await Outcome(scratch, "SELECT ordinal FROM REGEXP_SPLIT_TO_TABLE('a,b', ',');", token)} {await Outcome(scratch, "EXEC dbo.obs_tables;", token)}");
        }

        Assert.Equal(["100: 208 208 208", "130: 208 208 208", "160: 208 208 208", "170: ok ok ok"], outcomes);
    }
}

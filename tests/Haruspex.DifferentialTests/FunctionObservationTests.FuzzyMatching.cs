using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// The fuzzy-matching functions of SQL Server 2025: EDIT_DISTANCE, EDIT_DISTANCE_SIMILARITY, JARO_WINKLER_DISTANCE and
// JARO_WINKLER_SIMILARITY. Their types, ranges, when each is NULL, the arguments and collations each refuses, and the levels and
// settings they need. docs/built-in-functions.md, "Fuzzy matching", gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>A Windows collation, which the fuzzy-matching functions need: the shared database's is a SQL one, which they refuse.</summary>
    private const string Windows = "COLLATE Latin1_General_100_CI_AS";

    [Fact]
    public async Task The_fuzzy_matching_functions_are_int_but_jaro_winkler_distance_a_float_and_null_only_for_a_null_argument()
    {
        await server.NeedsAsync(ServerFeature.FuzzyMatching);
        // int, and float for JARO_WINKLER_DISTANCE, of two strings of one kind, fixed or varying, not max, or the NULL literal.
        Assert.Equal(
            "a int, b int, c float, d int, e int, f int, g int, h float",
            await Describe($"""
                SELECT EDIT_DISTANCE(s {Windows}, 'ab') AS a, EDIT_DISTANCE_SIMILARITY(ns {Windows}, N'ab') AS b, JARO_WINKLER_DISTANCE(c {Windows}, s) AS c,
                       JARO_WINKLER_SIMILARITY(nc {Windows}, ns) AS d, EDIT_DISTANCE(s {Windows}, 'ab', 2) AS e, EDIT_DISTANCE(NULL, ns {Windows}) AS f,
                       EDIT_DISTANCE(s {Windows}, 'ab', CAST(1 AS bigint)) AS g, JARO_WINKLER_DISTANCE(NULL, NULL) AS h
                FROM {Row}
                """));

        // NULL when an argument is, the maximum distance too; otherwise a value, of empty strings too.
        Assert.Equal(
            "a,b,c,d,e,f: null,null,null,null,null,null | a,b,c,d: 0,100,0,100 | a,b,c,d: 3,0,1,0 | a,b,c,d: 3,57,0.25396825396825395,75",
            (await Run([], $"""
                DECLARE @n varchar(10) = NULL, @m int = NULL;
                SELECT EDIT_DISTANCE(@n {Windows}, 'a') AS a, EDIT_DISTANCE('a' {Windows}, @n) AS b, EDIT_DISTANCE('ab' {Windows}, 'cd', @m) AS c,
                       EDIT_DISTANCE_SIMILARITY(@n {Windows}, 'a') AS d, JARO_WINKLER_DISTANCE(@n {Windows}, 'a') AS e, JARO_WINKLER_SIMILARITY(@n {Windows}, 'a') AS f;
                SELECT EDIT_DISTANCE('' {Windows}, '') AS a, EDIT_DISTANCE_SIMILARITY('' {Windows}, '') AS b, JARO_WINKLER_DISTANCE('' {Windows}, '') AS c, JARO_WINKLER_SIMILARITY('' {Windows}, '') AS d;
                SELECT EDIT_DISTANCE('abc' {Windows}, '') AS a, EDIT_DISTANCE_SIMILARITY('abc' {Windows}, '') AS b, JARO_WINKLER_DISTANCE('abc' {Windows}, '') AS c, JARO_WINKLER_SIMILARITY('abc' {Windows}, '') AS d;
                SELECT EDIT_DISTANCE('kitten' {Windows}, 'sitting') AS a, EDIT_DISTANCE_SIMILARITY('kitten' {Windows}, 'sitting') AS b,
                       JARO_WINKLER_DISTANCE('kitten' {Windows}, 'sitting') AS c, JARO_WINKLER_SIMILARITY('kitten' {Windows}, 'sitting') AS d;
                """)).ToString());
    }

    [Fact]
    public async Task The_fuzzy_matching_functions_stay_within_their_ranges_over_strings_at_their_edges()
    {
        await server.NeedsAsync(ServerFeature.FuzzyMatching);
        // EDIT_DISTANCE from 0, the similarities from 0 to 100 and JARO_WINKLER_DISTANCE from 0 to 1, over pairs of strings from
        // the same and the opposite, empty and as long as a string may be, surrogate pairs among them. What a maximum distance
        // bounds is in Edit_distance_past_a_maximum_from_0_is_one_more_than_it_and_a_negative_one_is_ignored.
        Assert.Equal(
            "least,most,low,high,jl,jh,sl,sh: 0,8000,0,100,0,1,0,100",
            (await Run([], $"""
                WITH w AS (SELECT v FROM (VALUES (N''), (N'a'), (N'ab'), (N'ba'), (N'abc'), (N'xyz'), (N'😀'), (N'😀a'), (REPLICATE(N'a', 4000)), (REPLICATE(N'b', 4000))) AS x (v)),
                     p AS (SELECT a.v {Windows} AS a, b.v {Windows} AS b FROM w AS a CROSS JOIN w AS b)
                SELECT MIN(EDIT_DISTANCE(a, b)) AS least, MAX(EDIT_DISTANCE(CAST(REPLICATE('a', 8000) AS varchar(8000)) {Windows}, CAST(REPLICATE('b', 8000) AS varchar(8000)))) AS most,
                       MIN(EDIT_DISTANCE_SIMILARITY(a, b)) AS low, MAX(EDIT_DISTANCE_SIMILARITY(a, b)) AS high,
                       MIN(JARO_WINKLER_DISTANCE(a, b)) AS jl, MAX(JARO_WINKLER_DISTANCE(a, b)) AS jh,
                       MIN(JARO_WINKLER_SIMILARITY(a, b)) AS sl, MAX(JARO_WINKLER_SIMILARITY(a, b)) AS sh
                FROM p;
                """)).ToString());
        Assert.Equal(
            "a,b,c,d,e: 3,1,4,6,6",
            (await Run([], $"SELECT EDIT_DISTANCE('abcdef' {Windows}, 'xyz', 2) AS a, EDIT_DISTANCE('abcdef' {Windows}, 'xyz', 0) AS b, EDIT_DISTANCE('abcdef' {Windows}, 'xyz', 3) AS c, EDIT_DISTANCE('abcdef' {Windows}, 'xyz', 7) AS d, EDIT_DISTANCE('abcdef' {Windows}, 'xyz', -1) AS e;")).ToString());

        // A maximum distance past int overflows: an error by default, NULL under the caller's options.
        Assert.Equal(8115, (await Run([], $"SELECT EDIT_DISTANCE('abc' {Windows}, 'xyz', CAST(9999999999 AS bigint)) AS a;")).Error);
        Assert.Equal("a: null", (await Run([], $"SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT EDIT_DISTANCE('abc' {Windows}, 'xyz', CAST(9999999999 AS bigint)) AS a;")).ToString());
    }

    [Fact]
    public async Task Edit_distance_past_a_maximum_from_0_is_one_more_than_it_and_a_negative_one_is_ignored()
    {
        await server.NeedsAsync(ServerFeature.FuzzyMatching);
        // Over pairs 0, 1, 2, 3, 6 and 8000 apart: with a maximum m from 0, the distance where it is at most m and m + 1 past
        // it, so never more than m + 1. A literal is read through parentheses and one sign, and -0 is 0. A negative maximum is
        // ignored and a NULL one makes the result NULL. A variable behaves as its value does, which inference doesn't claim:
        // it reads only a literal.
        const string Pairs = $"""
            WITH p AS (SELECT a {Windows} AS a, b FROM (VALUES ('abc', 'abc'), ('abc', 'abd'), ('abc', 'axy'), ('abc', 'xyz'), ('abcdef', 'xyz'),
                                                               (CAST(REPLICATE('a', 8000) AS varchar(8000)), '')) AS x (a, b))
            """;
        Assert.Equal(
            "two: 0,1,2,3,3,3 | m0,m1,m1000,most,plus,minus0,neg,least,nul,var: 1,2,1001,8000,3,1,8000,8000,null,3",
            (await Run([], $"""
                DECLARE @m int = 2;
                {Pairs}
                SELECT STRING_AGG(CAST(EDIT_DISTANCE(a, b, 2) AS varchar(10)), ',') WITHIN GROUP (ORDER BY EDIT_DISTANCE(a, b)) AS two FROM p;
                {Pairs}
                SELECT MAX(EDIT_DISTANCE(a, b, 0)) AS m0, MAX(EDIT_DISTANCE(a, b, 1)) AS m1, MAX(EDIT_DISTANCE(a, b, 1000)) AS m1000,
                       MAX(EDIT_DISTANCE(a, b, 2147483647)) AS most, MAX(EDIT_DISTANCE(a, b, (+2))) AS plus, MAX(EDIT_DISTANCE(a, b, -0)) AS minus0,
                       MAX(EDIT_DISTANCE(a, b, -1)) AS neg, MAX(EDIT_DISTANCE(a, b, -2147483648)) AS least, MAX(EDIT_DISTANCE(a, b, NULL)) AS nul,
                       MAX(EDIT_DISTANCE(a, b, @m)) AS var
                FROM p;
                """)).ToString());

        // Over every pair of a few short strings and every maximum from 0 to 11: the distance at most m, m + 1 past it.
        Assert.Equal(
            "calls,other,past: 1452,0,516",
            (await Run([], $"""
                WITH w AS (SELECT v FROM (VALUES (N''), (N'a'), (N'ab'), (N'ba'), (N'abc'), (N'xyz'), (N'kitten'), (N'sitting'), (N'saturday'), (N'sunday'), (N'😀a')) AS x (v)),
                     m AS (SELECT value AS m FROM GENERATE_SERIES(0, 11)),
                     d AS (SELECT m.m, EDIT_DISTANCE(a.v {Windows}, b.v) AS whole, EDIT_DISTANCE(a.v {Windows}, b.v, m.m) AS cut FROM w AS a CROSS JOIN w AS b CROSS JOIN m)
                SELECT COUNT(*) AS calls, SUM(CASE WHEN cut <> CASE WHEN whole <= m THEN whole ELSE m + 1 END THEN 1 ELSE 0 END) AS other,
                       SUM(CASE WHEN whole > m THEN 1 ELSE 0 END) AS past
                FROM d;
                """)).ToString());
    }

    [Fact]
    public async Task Edit_distance_is_never_more_than_the_longer_declared_length_of_its_strings()
    {
        await server.NeedsAsync(ServerFeature.FuzzyMatching);
        // Strings filled to their declared lengths with characters of every width: UTF-8 of 1 to 4 bytes, double-byte, and
        // nvarchar of surrogate pairs, beside shorter declared lengths and the empty string. Over every pair, the distance
        // reaches the longer declared length and never passes it; n bytes or n UTF-16 code units hold at most n characters.
        // A fixed-length string's trailing spaces aren't counted.
        string[] setup =
        [
            """
            CREATE TABLE dbo.obs_fuzzy_length (id int NOT NULL PRIMARY KEY,
                u varchar(8) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NOT NULL, uc char(8) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NOT NULL,
                u3 varchar(3) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NOT NULL,
                j varchar(8) COLLATE Japanese_XJIS_140_CI_AS NOT NULL, j3 varchar(3) COLLATE Japanese_XJIS_140_CI_AS NOT NULL,
                n nvarchar(8) COLLATE Latin1_General_100_CI_AS_SC NOT NULL, nc nchar(8) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
                n3 nvarchar(3) COLLATE Latin1_General_100_CI_AS_SC NOT NULL);
            """,
            """
            INSERT dbo.obs_fuzzy_length VALUES
                (1, '', '', '', '', '', N'', N'', N''),
                (2, 'aaaaaaaa', 'aaaaaaaa', 'aaa', 'aaaaaaaa', 'aaa', N'aaaaaaaa', N'aaaaaaaa', N'aaa'),
                (3, REPLICATE(N'é', 4), REPLICATE(N'é', 4), N'é', N'ああああ', N'あ', N'😀😀😀😀', N'😀😀😀😀', N'😀'),
                (4, N'中中', N'中中', N'中', N'アアアア', N'ア', N'b😀😀😀', N'😀😀😀b', N'b😀'),
                (5, N'😀😀', N'😀😀', N'é', N'aあああ', N'aあ', REPLICATE(N'z', 8), N'z', N'zzz'),
                (6, N'é😀a', N'a', N'ab', REPLICATE(N'z', 8), N'zz', N'😀😀😀a', N'a', N'z');
            """,
        ];
        Assert.Equal(
            "ub,jb,nb,u_u,uc_uc,u_u3,u3_uc,j_j,j3_j,n_n,nc_n,n3_nc,n3_n3: 8,8,16,8,8,8,8,8,8,8,8,8,3",
            (await Run(setup, """
                SELECT MAX(DATALENGTH(a.u)) AS ub, MAX(DATALENGTH(a.j)) AS jb, MAX(DATALENGTH(a.n)) AS nb,
                       MAX(EDIT_DISTANCE(a.u, b.u)) AS u_u, MAX(EDIT_DISTANCE(a.uc, b.uc)) AS uc_uc, MAX(EDIT_DISTANCE(a.u, b.u3)) AS u_u3, MAX(EDIT_DISTANCE(a.u3, b.uc)) AS u3_uc,
                       MAX(EDIT_DISTANCE(a.j, b.j)) AS j_j, MAX(EDIT_DISTANCE(a.j3, b.j)) AS j3_j,
                       MAX(EDIT_DISTANCE(a.n, b.n)) AS n_n, MAX(EDIT_DISTANCE(a.nc, b.n)) AS nc_n, MAX(EDIT_DISTANCE(a.n3, b.nc)) AS n3_nc, MAX(EDIT_DISTANCE(a.n3, b.n3)) AS n3_n3
                FROM dbo.obs_fuzzy_length AS a CROSS JOIN dbo.obs_fuzzy_length AS b;
                """)).ToString());
        Assert.Equal(
            "uc,nc: 1,1",
            (await Run(setup, "SELECT EDIT_DISTANCE(uc, '' COLLATE Latin1_General_100_CI_AS_SC_UTF8) AS uc, EDIT_DISTANCE(nc, N'' COLLATE Latin1_General_100_CI_AS_SC) AS nc FROM dbo.obs_fuzzy_length WHERE id = 6;")).ToString());
    }

    [Fact]
    public async Task The_fuzzy_matching_functions_refuse_max_strings_of_two_kinds_other_types_and_a_sql_collation()
    {
        await server.NeedsAsync(ServerFeature.FuzzyMatching);
        // When the procedure is created (8116): a max string, a varchar beside an nvarchar, a value that isn't a string, and a
        // maximum distance that isn't an integer; two arguments where only EDIT_DISTANCE takes three (174).
        string[] setup = ["CREATE TABLE dbo.obs_fuzzy (id int NOT NULL PRIMARY KEY, s varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL, ns nvarchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL, vm varchar(max) COLLATE Latin1_General_100_CI_AS NOT NULL, x xml NULL);"];
        foreach (var refused in new[]
        {
            "EDIT_DISTANCE(vm, s)", "EDIT_DISTANCE_SIMILARITY(s, vm)", "JARO_WINKLER_DISTANCE(s, ns)", "JARO_WINKLER_SIMILARITY(ns, s)", "EDIT_DISTANCE(id, s)",
            "EDIT_DISTANCE(x, s)", "EDIT_DISTANCE(s, s, 1.5)", "EDIT_DISTANCE(s, s, '1')", "EDIT_DISTANCE(GETDATE(), s)",
        })
        {
            Assert.Equal((refused, 8116), (refused, (await Run(setup, $"SELECT {refused} AS a FROM dbo.obs_fuzzy;")).Error));
        }

        Assert.Equal(174, (await Run(setup, "SELECT EDIT_DISTANCE_SIMILARITY(s, s, 1) AS a FROM dbo.obs_fuzzy;")).Error);
        Assert.Equal(174, (await Run(setup, "SELECT JARO_WINKLER_DISTANCE(s, s, 1) AS a FROM dbo.obs_fuzzy;")).Error);

        // A SQL collation is refused (9847), the shared database's among them: a query is, and a procedure is created but fails
        // when it runs.
        Assert.Equal(9847, (await Run(["CREATE PROCEDURE dbo.obs_fuzzy_sql AS SELECT EDIT_DISTANCE('a', 'b') AS a;"], "EXEC dbo.obs_fuzzy_sql;")).Error);
        Assert.Equal(9847, (await Run([], "SELECT JARO_WINKLER_SIMILARITY(N'a' COLLATE SQL_Latin1_General_CP1_CI_AS, N'b') AS a;")).Error);
    }

    [Fact]
    public async Task The_fuzzy_matching_functions_need_no_preview_features_and_are_there_at_every_compatibility_level()
    {
        await server.NeedsAsync(ServerFeature.FuzzyMatching);
        // In a database of a Windows collation, with PREVIEW_FEATURES off, which the server's default is, from 100 to 170: in a
        // query and in a procedure that runs one.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = OFF;", token);
        const string Calls = "EDIT_DISTANCE('ab', 'ba', 2) AS a, EDIT_DISTANCE_SIMILARITY('ab', 'ba') AS b, JARO_WINKLER_DISTANCE(N'ab', N'ba') AS c, JARO_WINKLER_SIMILARITY('ab', 'ba') AS d";
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.obs_level AS SELECT {Calls};", token);
            outcomes.Add($"{level}: {await Outcome(scratch, $"SELECT {Calls};", token)} {await Outcome(scratch, "EXEC dbo.obs_level;", token)}");
        }

        Assert.Equal(["100: ok ok", "130: ok ok", "160: ok ok", "170: ok ok"], outcomes);
    }
}

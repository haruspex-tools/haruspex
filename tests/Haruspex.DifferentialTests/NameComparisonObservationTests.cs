using System.Text;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Model;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// How SQL Server compares names, in databases of several collations on this server: the rules NameComparison gives. A name the
/// database's collation decides (a column, an alias, a CTE, an object, a schema, a parameter named in a call) is compared by that
/// collation's rules, which are more than case, and every collation ignores a name's trailing spaces.
/// </summary>
public partial class NameComparisonObservationTests(SqlServerFixture server) : NewDatabaseObservations(server)
{
    /// <summary>An inner and an outer table whose columns differ only in case and type, and a table of one name in two schemas.</summary>
    private static readonly string[] Spellings =
    [
        "CREATE SCHEMA sales;",
        """
        CREATE TABLE dbo.inner_t (code int NOT NULL); INSERT INTO dbo.inner_t VALUES (1);
        CREATE TABLE dbo.outer_t (Code varchar(20) NULL); INSERT INTO dbo.outer_t VALUES ('outer');
        CREATE TABLE sales.orders (total int NOT NULL); INSERT INTO sales.orders VALUES (42);
        CREATE TABLE dbo.Orders (total varchar(50) NULL); INSERT INTO dbo.Orders VALUES ('dbo');
        """,
        "CREATE PROCEDURE sales.from_orders AS SELECT total FROM Orders;",
        "CREATE PROCEDURE sales.cte_orders AS WITH Orders AS (SELECT total FROM dbo.Orders) SELECT total FROM orders;",
        "CREATE PROCEDURE dbo.takes @P int AS SELECT @P AS p;",
    ];

    [Theory]
    // A column through scopes: the inner table's under a collation that ignores case, the outer one's where case counts.
    [InlineData("Latin1_General_100_CI_AS", "SELECT (SELECT TOP (1) Code FROM dbo.inner_t) AS v FROM dbo.outer_t;", "1")]
    [InlineData("Latin1_General_100_CS_AS", "SELECT (SELECT TOP (1) Code FROM dbo.inner_t) AS v FROM dbo.outer_t;", "outer")]
    [InlineData("Latin1_General_100_BIN2", "SELECT (SELECT TOP (1) Code FROM dbo.inner_t) AS v FROM dbo.outer_t;", "outer")]
    // An object in the module's schema, and a CTE, are passed over for dbo's object or the module's table of the name's own case.
    [InlineData("Latin1_General_100_CI_AS", "EXEC sales.from_orders;", "42")]
    [InlineData("Latin1_General_100_CS_AS", "EXEC sales.from_orders;", "dbo")]
    [InlineData("Latin1_General_100_CI_AS", "EXEC sales.cte_orders;", "dbo")]
    [InlineData("Latin1_General_100_CS_AS", "EXEC sales.cte_orders;", "42")]
    // An alias, a derived table's column, a CTE's name and a parameter named in a call follow the database's collation too.
    [InlineData("Latin1_General_100_CS_AS", "SELECT O.total FROM dbo.Orders AS o;", "! 4104")]
    [InlineData("Latin1_General_100_CS_AS", "SELECT d.A FROM (SELECT 1 AS a) AS d;", "! 207")]
    [InlineData("Latin1_General_100_CS_AS", "WITH Xy AS (SELECT 1 AS a) SELECT a FROM xy;", "! 208")]
    [InlineData("Latin1_General_100_CS_AS", "EXEC dbo.takes @p = 1;", "! 201")]
    [InlineData("Latin1_General_100_CI_AS", "EXEC dbo.takes @p = 1;", "1")]
    // More than case: under a collation that ignores accents an inner [é] is e; ß is ss and æ is ae even where accents count;
    // Turkish keeps i apart from I.
    [InlineData("Latin1_General_100_CI_AI", "SELECT (SELECT TOP (1) [códe] FROM dbo.inner_t) AS v FROM (SELECT 'outer' AS [códe]) AS o;", "1")]
    [InlineData("Latin1_General_100_CI_AS", "SELECT d.strasse, d.ae FROM (SELECT 1 AS [straße], 2 AS [æ]) AS d;", "1,2")]
    [InlineData("Latin1_General_100_CS_AS", "SELECT d.strasse FROM (SELECT 1 AS [straße]) AS d;", "1")]
    [InlineData("Turkish_100_CI_AS", "SELECT d.ID FROM (SELECT 1 AS id) AS d;", "! 207")]
    [InlineData("Turkish_100_CI_AS", "SELECT d.CODE FROM (SELECT 1 AS code) AS d;", "1")]
    // And where case counts: Hungarian takes a doubled cs written ccs for cscs, two names of different lengths.
    [InlineData("Hungarian_100_CS_AS", "SELECT d.cscs FROM (SELECT 1 AS ccs) AS d;", "1")]
    // A soft hyphen counts for nothing, a zero-width space counts, and a letter of another script than ASCII's never stands for
    // ASCII letters (NameComparison.MayStandForAscii).
    [InlineData("Latin1_General_100_CS_AS", "SELECT d.ab FROM (SELECT 1 AS [a\u00ADb]) AS d;", "1")]
    [InlineData("Latin1_General_100_CI_AS", "SELECT d.ab FROM (SELECT 1 AS [a\u200Bb]) AS d;", "! 207")]
    [InlineData("Latin1_General_CI_AS", "SELECT d.ab FROM (SELECT 1 AS [a\nb]) AS d;", "! 207")]
    [InlineData("Latin1_General_100_CI_AI", "SELECT d.нет FROM (SELECT 1 AS id) AS d;", "! 207")]
    [InlineData("Latin1_General_100_CI_AI", "SELECT d.cafe FROM (SELECT 1 AS [сafe]) AS d;", "! 207")]
    [InlineData("Latin1_General_100_CI_AS", "SELECT d.FFIX FROM (SELECT 1 AS [ﬃx]) AS d;", "1")]
    // A contraction: under Tamazight_100_CI_AI, k° is one letter, taken for k, so the inner k is read for [k°] (r2-review's case).
    [InlineData("Tamazight_100_CI_AI", "SELECT (SELECT TOP (1) [k°] FROM (SELECT 'inner' AS k) AS i) AS v FROM (SELECT 1 AS [k°]) AS o;", "inner")]
    [InlineData("Latin1_General_100_CI_AI", "SELECT (SELECT TOP (1) [k°] FROM (SELECT 'inner' AS k) AS i) AS v FROM (SELECT 'outer' AS [k°]) AS o;", "outer")]
    // The long-vowel mark repeats the letter before it, and a character outside the Basic Multilingual Plane counts for nothing
    // under a version 80 collation (r2-review's cases).
    [InlineData("Latin1_General_100_CI_AS", "SELECT d.idd FROM (SELECT 1 AS [idー]) AS d;", "1")]
    // It repeats whatever comes before it, a character that stands for an ASCII one included (r2-review's cases).
    [InlineData("Latin1_General_100_CI_AS", "SELECT d.aa FROM (SELECT 1 AS [ａー]) AS d;", "1")]
    [InlineData("Latin1_General_100_CI_AI", "SELECT d.ee FROM (SELECT 1 AS [éー]) AS d;", "1")]
    // Each of two marks in a row repeats the character before it (r2-review's cases).
    [InlineData("Latin1_General_100_CI_AS", "SELECT d.aaa FROM (SELECT 1 AS [aーー]) AS d;", "1")]
    [InlineData("Latin1_General_100_CI_AS", "SELECT d.aa FROM (SELECT 1 AS [aーー]) AS d;", "! 207")]
    [InlineData("Latin1_General_100_CI_AI", "SELECT d.aaa FROM (SELECT 1 AS [a々ー]) AS d;", "1")]
    [InlineData("Latin1_General_CI_AS", "SELECT d.ab FROM (SELECT 1 AS [a\U0001F600b]) AS d;", "1")]
    public async Task A_name_the_database_decides_is_compared_by_its_collations_rules(string collation, string query, string outcome) =>
        Assert.Equal(outcome, await OnCollation(collation, query, Spellings));

    /// <summary>
    /// Names declared or written with a trailing space beside others without: a column, an alias, a CTE, a derived column, a
    /// table, a schema, a temporary table and a table variable's column, each read in the other spelling, one result set each.
    /// </summary>
    private const string TrailingSpaces = """
        SELECT (SELECT TOP (1) [x ] FROM dbo.inner_x) AS v FROM (SELECT 'outer' AS [x ]) AS d;
        SELECT (SELECT TOP (1) x.id FROM dbo.inner_x AS [x ]) AS v FROM (SELECT 'outer' AS id) AS x;
        WITH [c ] AS (SELECT 'cte' AS id) SELECT id FROM c;
        WITH c AS (SELECT 'cte' AS id) SELECT id FROM [c   ];
        SELECT d.x FROM (SELECT 'derived' AS [x ]) AS d;
        SELECT k FROM dbo.[spaced ];
        SELECT k FROM [s1 ].q;
        CREATE TABLE [#tmp ] (z int); INSERT INTO #tmp VALUES (3); SELECT z FROM #tmp;
        DECLARE @tv TABLE ([z ] int); INSERT INTO @tv VALUES (4); SELECT z FROM @tv;
        """;

    [Theory]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    [InlineData("Latin1_General_100_BIN2")]
    // Each is taken for the other under every collation, binary ones included: the inner x, the inner alias, the CTE.
    public async Task A_names_trailing_spaces_count_for_nothing_under_every_collation(string collation) =>
        Assert.Equal(
            "2;5;cte;cte;derived;9;7;3;4",
            await OnCollation(
                collation,
                TrailingSpaces,
                "CREATE SCHEMA [s1 ];",
                "CREATE TABLE dbo.inner_x (x int NOT NULL, id int NOT NULL); INSERT INTO dbo.inner_x VALUES (2, 5); CREATE TABLE dbo.[spaced ] ([k ] int); INSERT INTO dbo.spaced VALUES (9); CREATE TABLE s1.q (k int); INSERT INTO s1.q VALUES (7);"));

    [Theory]
    [InlineData("SELECT d.x FROM (SELECT 1 AS [ x]) AS d;")]
    [InlineData("SELECT d.x FROM (SELECT 1 AS [x\t]) AS d;")]
    [InlineData("SELECT d.x FROM (SELECT 1 AS [x ]) AS d;")]
    // Only a space at the end: a leading space, a tab and a no-break space count.
    public async Task Only_a_names_trailing_spaces_count_for_nothing(string query) =>
        Assert.Equal("! 207", await OnCollation("Latin1_General_100_BIN2", query));

    [Fact]
    public async Task The_collations_that_compare_ascii_names_by_more_than_case_are_exactly_these()
    {
        // Every collation of case and accents, and every binary one, over every printable ASCII character, every pair of identifier
        // characters, and every three letters of those that make contractions: which strings it takes for one that differ by more
        // than case, and, ignoring case, which case variants it takes for two. NameComparison settles names of ASCII characters
        // alone under a collation only where neither happens.
        await Server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        var values = new StringBuilder("SET NOCOUNT ON; CREATE TABLE #s (v nvarchar(8) COLLATE Latin1_General_100_BIN2 PRIMARY KEY);");
        foreach (var chunk in AsciiNames().Chunk(900))
            values.Append("INSERT INTO #s VALUES ").AppendJoin(",", chunk.Select(v => $"(N'{v.Replace("'", "''", StringComparison.Ordinal)}')")).Append(';');
        values.Append("""
            DECLARE @found TABLE (name sysname PRIMARY KEY);
            DECLARE @name sysname, @sql nvarchar(max);
            DECLARE each CURSOR LOCAL FAST_FORWARD FOR
                SELECT name FROM sys.fn_helpcollations()
                WHERE name LIKE '%[_]CI[_]AS' OR name LIKE '%[_]CS[_]AS' OR name LIKE '%[_]CI[_]AI' OR name LIKE '%[_]BIN' OR name LIKE '%[_]BIN2';
            OPEN each; FETCH NEXT FROM each INTO @name;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                SET @sql = N'IF EXISTS (SELECT 1 FROM #s GROUP BY v COLLATE ' + @name + N' HAVING COUNT(DISTINCT UPPER(v)) > 1)
                    OR (''' + @name + N''' LIKE ''%[_]CI[_]%'' AND EXISTS (SELECT 1 FROM #s GROUP BY UPPER(v) HAVING COUNT(DISTINCT v COLLATE ' + @name + N') > 1))
                    SELECT 1 ELSE SELECT 0;';
                DECLARE @by TABLE (more int);
                DELETE FROM @by;
                INSERT INTO @by EXEC (@sql);
                IF (SELECT more FROM @by) = 1 INSERT INTO @found VALUES (@name);
                FETCH NEXT FROM each INTO @name;
            END;
            CLOSE each; DEALLOCATE each;
            SELECT name, CAST(CASE WHEN name IN (SELECT name FROM @found) THEN 1 ELSE 0 END AS bit) FROM sys.fn_helpcollations()
            WHERE name LIKE '%[_]CI[_]AS' OR name LIKE '%[_]CS[_]AS' OR name LIKE '%[_]CI[_]AI' OR name LIKE '%[_]BIN' OR name LIKE '%[_]BIN2';
            """);
#pragma warning disable CA2100 // The test's own batch.
        await using var command = new SqlCommand(values.ToString(), connection) { CommandTimeout = 600 };
#pragma warning restore CA2100
        await using var reader = await command.ExecuteReaderAsync(token);
        var observed = new SortedSet<string>(StringComparer.Ordinal);
        var modelled = new SortedSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(token))
        {
            var name = reader.GetString(0);
            if (reader.GetBoolean(1))
                observed.Add(Designator(name));
            if (!NameComparison.For(name).SettlesAsciiNames)
                modelled.Add(Designator(name));
        }

        // By designator and version: where case counts the sample shows less (only Welsh), but such a collation's rules are its
        // designator's, and they take longer names for one too (Hungarian_100_CS_AS's ccs, above).
        Assert.NotEmpty(observed);
        Assert.Equal(observed, modelled);
    }

    [Fact]
    public async Task No_collation_ignores_a_digit_or_a_mark_in_a_name_that_NameComparison_counts()
    {
        // Each printable ASCII character but the letters: alone, between any two letters or none, beside a digit, and beside each other one.
        // Under each designator's collations of case and accents, of every version, which of these names are one, or are one with the letters
        // alone. One that tells width, kana type or a variation selector apart takes no more names for one than its coarser one here.
        await Server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        var collations = new List<string>();
        await using (var names = new SqlCommand("SELECT name FROM sys.fn_helpcollations() WHERE name LIKE '%[_]CI[_]AS' OR name LIKE '%[_]CS[_]AS' OR name LIKE '%[_]CI[_]AI' ORDER BY name;", connection))
        await using (var reader = await names.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                collations.Add(reader.GetString(0));
        }

        await using (var fill = new SqlCommand("""
            CREATE TABLE #l (l nvarchar(1) COLLATE Latin1_General_100_BIN2 PRIMARY KEY);
            INSERT INTO #l SELECT NCHAR(96 + value) FROM GENERATE_SERIES(1, 26);
            INSERT INTO #l VALUES (N'');
            CREATE TABLE #p (p nvarchar(1) COLLATE Latin1_General_100_BIN2 PRIMARY KEY);
            INSERT INTO #p SELECT NCHAR(value) FROM GENERATE_SERIES(33, 126) WHERE NCHAR(value) COLLATE Latin1_General_100_BIN2 NOT LIKE N'[A-Za-z]';
            CREATE TABLE #s (v nvarchar(8) COLLATE Latin1_General_100_BIN2 PRIMARY KEY WITH (IGNORE_DUP_KEY = ON));
            INSERT INTO #s SELECT a.l + b.l FROM #l AS a CROSS JOIN #l AS b WHERE a.l + b.l <> N'';
            INSERT INTO #s SELECT a.l + p.p + b.l FROM #l AS a CROSS JOIN #p AS p CROSS JOIN #l AS b;
            INSERT INTO #s SELECT p.p + q.p FROM #p AS p CROSS JOIN #p AS q;
            INSERT INTO #s SELECT N'a' + p.p + q.p + N'b' FROM #p AS p CROSS JOIN #p AS q;
            """, connection) { CommandTimeout = 600 })
        {
            await fill.ExecuteNonQueryAsync(token);
        }

        var wrong = new List<string>();
        var together = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collation in collations)
        {
            var names = NameComparison.For(collation);
#pragma warning disable CA2100 // The test's own query.
            await using var one = new SqlCommand($"SELECT STRING_AGG(CAST(v AS nvarchar(max)), N' ') FROM #s GROUP BY v COLLATE {collation} HAVING COUNT(*) > 1;", connection) { CommandTimeout = 600 };
#pragma warning restore CA2100
            await using var reader = await one.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var group = reader.GetString(0).Split(' ');
                together.Add(NameCharacterObservationTests.BareDesignator(collation));
                wrong.AddRange(group.Skip(1).Where(other => names.Compare(group[0], other) == NameMatch.Different).Select(other => $"{collation}: {group[0]} is {other}"));
            }
        }

        Assert.Contains("Mohawk_100", together);
        Assert.True(wrong.Count == 0, $"{wrong.Count} under {collations.Count} collations: {string.Join("; ", wrong.Take(20))}");
    }

    [Fact]
    public async Task No_collation_takes_two_ascii_names_for_one_that_NameComparison_tells_apart()
    {
        // Every string of one to four lower-case letters, each of three written twice, every string of Hungarian's longer letters'
        // characters up to seven, and each other printable character beside and between letters: under each collation of case and
        // accents whose names compare by more than case, which of them are one.
        await Server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        var collations = new List<string>();
        await using (var names = new SqlCommand("SELECT name FROM sys.fn_helpcollations() WHERE name LIKE '%[_]CI[_]AS' OR name LIKE '%[_]CS[_]AS' OR name LIKE '%[_]CI[_]AI' ORDER BY name;", connection))
        await using (var reader = await names.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                collations.Add(reader.GetString(0));
        }

        await using (var fill = new SqlCommand("""
            CREATE TABLE #l (l nchar(1) COLLATE Latin1_General_100_BIN2 PRIMARY KEY);
            INSERT INTO #l SELECT NCHAR(96 + value) FROM GENERATE_SERIES(1, 26);
            CREATE TABLE #s (v nvarchar(8) COLLATE Latin1_General_100_BIN2 PRIMARY KEY WITH (IGNORE_DUP_KEY = ON));
            INSERT INTO #s SELECT l FROM #l;
            INSERT INTO #s SELECT a.l + b.l FROM #l AS a CROSS JOIN #l AS b;
            INSERT INTO #s SELECT a.l + b.l + c.l FROM #l AS a CROSS JOIN #l AS b CROSS JOIN #l AS c;
            INSERT INTO #s SELECT s.v + c.l FROM #s AS s CROSS JOIN #l AS c WHERE LEN(s.v) = 3;
            INSERT INTO #s SELECT s.v + s.v FROM #s AS s WHERE LEN(s.v) = 3;
            DECLARE @length int = 4;
            WHILE @length < 7
            BEGIN
                INSERT INTO #s SELECT s.v + c.l FROM #s AS s CROSS JOIN #l AS c
                WHERE LEN(s.v) = @length AND ((s.v NOT LIKE N'%[^dszc]%' AND c.l IN (N'd', N's', N'z', N'c')) OR (s.v NOT LIKE N'%[^glnty]%' AND c.l IN (N'g', N'l', N'n', N't', N'y')));
                SET @length += 1;
            END;
            INSERT INTO #s SELECT v FROM (SELECT NCHAR(value) COLLATE Latin1_General_100_BIN2 AS p FROM GENERATE_SERIES(33, 126)) AS c
            CROSS APPLY (VALUES (c.p), (N'a' + c.p), (c.p + N'a'), (N'a' + c.p + N'b'), (N'a' + c.p + c.p + N'b')) AS each (v)
            WHERE c.p NOT LIKE N'[A-Za-z]';
            """, connection) { CommandTimeout = 600 })
        {
            await fill.ExecuteNonQueryAsync(token);
        }

        var wrong = new List<string>();
        var together = 0;
        foreach (var collation in collations.Where(c => !NameComparison.For(c).SettlesAsciiNames))
        {
            var names = NameComparison.For(collation);
#pragma warning disable CA2100 // The test's own query.
            await using var one = new SqlCommand($"SELECT STRING_AGG(CAST(v AS nvarchar(max)), N' ') FROM #s GROUP BY v COLLATE {collation} HAVING COUNT(*) > 1;", connection) { CommandTimeout = 600 };
#pragma warning restore CA2100
            await using var reader = await one.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var group = reader.GetString(0).Split(' ');
                together++;
                wrong.AddRange(group.Skip(1).Where(other => names.Compare(group[0], other) == NameMatch.Different).Select(other => $"{collation}: {group[0]} is {other}"));
            }
        }

        Assert.NotEqual(0, together);
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {together}: {string.Join("; ", wrong.Take(20))}");
    }

    /// <summary>A collation's designator and version, without its options: <c>Hungarian_100</c> of <c>Hungarian_100_CS_AS</c>.</summary>
    private static string Designator(string collation)
    {
        foreach (var options in (string[])["_CI_AS", "_CS_AS", "_CI_AI", "_BIN2", "_BIN"])
        {
            if (collation.EndsWith(options, StringComparison.Ordinal))
                return collation[..^options.Length];
        }

        return collation;
    }

    /// <summary>The strings the sweep compares: printable ASCII, pairs of identifier characters, triples of contraction letters.</summary>
    private static IEnumerable<string> AsciiNames()
    {
        const string identifier = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_@#$";
        const string contracting = "aAcChHsSzZdDlLyYnNgGjJoOeEtTiI";
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var c = '!'; c <= '~'; c++)
        {
            names.Add(c.ToString());
            if (!char.IsAsciiLetterOrDigit(c))
                names.UnionWith([$"a{c}", $"{c}a", $"a{c}b", $"a{c}{c}b"]);
        }

        foreach (var a in identifier)
        {
            foreach (var b in identifier)
                names.Add($"{a}{b}");
        }

        foreach (var a in contracting)
        {
            foreach (var b in contracting)
            {
                foreach (var c in contracting)
                    names.Add($"{a}{b}{c}");
            }
        }

        return names.Order(StringComparer.Ordinal);
    }
}

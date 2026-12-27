using System.Globalization;
using System.Text;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Model;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which characters outside ASCII any collation takes for ASCII ones, alone or beside one: the tables NameComparison keeps of them.
/// Apart from <see cref="NameComparisonObservationTests"/> since each test here compares every character of the Basic Multilingual Plane.
/// </summary>
public class NameCharacterObservationTests(SqlServerFixture server)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_characters_outside_ascii_that_may_stand_for_ascii_are_exactly_these(bool plain)
    {
        // Every character of the Basic Multilingual Plane outside printable ASCII (surrogates and NUL aside), under the coarsest collation of each
        // designator, those outside NotPlain apart from those in it: which it takes for the empty string, for one or two printable ASCII
        // characters or for three letters, and which sort among the strings that begin with an ASCII letter or digit, as one that
        // stood for such a string would. NameComparison lets only these stand for ASCII; every other character outside ASCII may
        // stand only for characters outside ASCII (Cyrillic н is never i, under any collation).
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        await using var names = new SqlCommand(CollationNames, connection);
        var coarsest = await CoarsestCollationsAsync(names, plain, token);
        var batch = new StringBuilder("""
            SET NOCOUNT ON;
            CREATE TABLE #c (cp int PRIMARY KEY, ch nchar(1) NOT NULL);
            WITH n AS (SELECT TOP (65536) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS i FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b)
            INSERT INTO #c SELECT i, NCHAR(i) FROM n WHERE (i BETWEEN 1 AND 31 OR i >= 127) AND (i < 55296 OR i > 57343);
            CREATE TABLE #a (cp int PRIMARY KEY, ch nchar(1) NOT NULL);
            WITH n AS (SELECT TOP (95) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) + 31 AS i FROM sys.all_columns)
            INSERT INTO #a SELECT i, NCHAR(i) FROM n;
            CREATE TABLE #s (v nvarchar(3) NOT NULL);
            INSERT INTO #s SELECT ch FROM #a;
            INSERT INTO #s SELECT x.ch + y.ch FROM #a AS x CROSS JOIN #a AS y;
            INSERT INTO #s SELECT x.ch + y.ch + z.ch FROM #a AS x CROSS JOIN #a AS y CROSS JOIN #a AS z
            WHERE x.cp BETWEEN 97 AND 122 AND y.cp BETWEEN 97 AND 122 AND z.cp BETWEEN 97 AND 122;
            CREATE TABLE #found (cp int NOT NULL);
            CREATE TABLE #chosen (name sysname PRIMARY KEY);

            """);
        foreach (var chunk in coarsest.Chunk(500))
            batch.Append("INSERT INTO #chosen VALUES ").AppendJoin(",", chunk.Select(name => $"(N'{name}')")).Append(';');
        batch.Append("""

            DECLARE @name sysname, @sql nvarchar(max);
            DECLARE each CURSOR LOCAL FAST_FORWARD FOR SELECT name FROM #chosen;
            OPEN each; FETCH NEXT FROM each INTO @name;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                -- Ranks rather than a join: some legacy collations refuse a hash join on a collated key. Each test is a statement
                -- of its own: joined by OR they take minutes a collation. The two over the ranks have MAXDOP 1, since a parallel plan of
                -- either takes many times as long while other work keeps the processors busy. EXISTS is faster in parallel, busy or not.
                SET @sql = N'DECLARE @top nvarchar(8) = REPLICATE((SELECT TOP (1) ch FROM #c ORDER BY ch COLLATE ' + @name + N' DESC), 8);
                    SELECT cp, kind, DENSE_RANK() OVER (ORDER BY v COLLATE ' + @name + N') AS k INTO #r
                    FROM (SELECT cp, 0 AS kind, CAST(ch AS nvarchar(3)) AS v FROM #c UNION ALL SELECT NULL, 1, v FROM #s) AS u OPTION (MAXDOP 1);
                    INSERT INTO #found SELECT cp FROM #c WHERE ch COLLATE ' + @name + N' = N'''';
                    INSERT INTO #found SELECT cp FROM #r WHERE kind = 0 AND k IN (SELECT k FROM #r WHERE kind = 1) OPTION (MAXDOP 1);
                    INSERT INTO #found SELECT cp FROM #c WHERE EXISTS (SELECT 1 FROM #a
                        WHERE (#a.cp BETWEEN 48 AND 57 OR #a.cp BETWEEN 65 AND 90 OR #a.cp BETWEEN 97 AND 122)
                        AND #c.ch COLLATE ' + @name + N' >= #a.ch AND #c.ch COLLATE ' + @name + N' <= #a.ch + @top);
                    DROP TABLE #r;';
                EXEC (@sql);
                FETCH NEXT FROM each INTO @name;
            END;
            CLOSE each; DEALLOCATE each;
            SELECT DISTINCT cp FROM #found ORDER BY cp;
            """);
#pragma warning disable CA2100 // The test's own batch.
        await using var command = new SqlCommand(batch.ToString(), connection) { CommandTimeout = 1200 };
#pragma warning restore CA2100
        var observed = new List<int>();
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                observed.Add(reader.GetInt32(0));
        }

        var modelled = Enumerable.Range(1, 65535).Where(cp => cp is < 32 or > 126 && !char.IsSurrogate((char)cp) && (plain ? NameComparison.MayStandForAscii((char)cp) : NameComparison.MayStandForAsciiThere((char)cp))).ToList();
        Assert.NotEmpty(observed);
        if (!plain)
            observed.RemoveAll(cp => NameComparison.MayStandForAscii((char)cp));
        Assert.True(observed.SequenceEqual(modelled), $"observed, as ranges: {Ranges(observed)}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_characters_outside_ascii_that_may_combine_with_an_ascii_one_are_exactly_these(bool plain)
    {
        // Every character of the Basic Multilingual Plane outside printable ASCII (surrogates and NUL aside), after and before each printable ASCII character, under the
        // coarsest collation of each designator, those outside NotPlain apart from those in it: the pairs it takes for something other than the two characters one
        // after the other, which a combining grapheme joiner between them gives. The joiner counts for nothing under each of them
        // (checked below; a soft hyphen counts under the version 80 and 90 collations), and no contraction spans it (checked with
        // Czech ch, Hungarian cs, Spanish ll and Tamazight k°, as Unicode means it to). A contraction a finer collation makes, the coarsest
        // makes too, or takes the pair for the two characters, which the patterns cover. And a character the joiner doesn't stop,
        // one that acts on the character before it whatever lies between (the long-vowel mark ー repeats it: idー is idd under
        // Latin1_General_100_CI_AS): each character outside MayStandForAscii after which a printable ASCII character sorts among
        // the strings of that character, an ASCII letter or digit and anything after. NameComparison lets only these make one
        // letter with an ASCII character next to them (k° is k under Tamazight_100_CI_AI).
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        var batch = new StringBuilder("""
            SET NOCOUNT ON;
            CREATE TABLE #c (cp int PRIMARY KEY, ch nchar(1) NOT NULL);
            WITH n AS (SELECT TOP (65536) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS i FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b)
            INSERT INTO #c SELECT i, NCHAR(i) FROM n WHERE (i BETWEEN 1 AND 31 OR i >= 127) AND (i < 55296 OR i > 57343);
            CREATE TABLE #a (cp int PRIMARY KEY, ch nchar(1) NOT NULL);
            WITH n AS (SELECT TOP (95) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) + 31 AS i FROM sys.all_columns)
            INSERT INTO #a SELECT i, NCHAR(i) FROM n;
            CREATE TABLE #found (cp int NOT NULL);
            CREATE TABLE #chosen (name sysname PRIMARY KEY);
            CREATE TABLE #counted (name sysname NOT NULL);
            CREATE TABLE #n (cp int PRIMARY KEY, ch nchar(1) NOT NULL);
            CREATE TABLE #near (x nchar(1) NOT NULL, cp int NOT NULL, ch nchar(1) NOT NULL);

            """);
        await using var names = new SqlCommand(CollationNames, connection);
        foreach (var chunk in (await CoarsestCollationsAsync(names, plain, token)).Chunk(500))
            batch.Append("INSERT INTO #chosen VALUES ").AppendJoin(",", chunk.Select(name => $"(N'{name}')")).Append(';');
        var others = Enumerable.Range(1, 65535).Where(cp => cp is < 32 or > 126 && !char.IsSurrogate((char)cp) && !NameComparison.MayStandForAscii((char)cp));
        foreach (var chunk in others.Chunk(900))
            batch.Append("INSERT INTO #n SELECT cp, NCHAR(cp) FROM (VALUES ").AppendJoin(",", chunk.Select(cp => $"({cp})")).Append(") AS v (cp);");
        batch.Append("""

            DECLARE @name sysname, @sql nvarchar(max);
            DECLARE @letterOrDigit nvarchar(100) = N'(#a.cp BETWEEN 48 AND 57 OR #a.cp BETWEEN 65 AND 90 OR #a.cp BETWEEN 97 AND 122)';
            DECLARE each CURSOR LOCAL FAST_FORWARD FOR SELECT name FROM #chosen;
            OPEN each; FETCH NEXT FROM each INTO @name;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                SET @sql = N'INSERT INTO #found SELECT #c.cp FROM #a CROSS JOIN #c WHERE #a.ch + #c.ch COLLATE ' + @name + N' <> #a.ch + NCHAR(847) + #c.ch;
                    INSERT INTO #found SELECT #c.cp FROM #a CROSS JOIN #c WHERE #c.ch + #a.ch COLLATE ' + @name + N' <> #c.ch + NCHAR(847) + #a.ch;
                    IF NCHAR(847) COLLATE ' + @name + N' <> N'''' INSERT INTO #counted VALUES (N''' + @name + N''');
                    DECLARE @top nvarchar(8) = REPLICATE((SELECT TOP (1) ch FROM #c ORDER BY ch COLLATE ' + @name + N' DESC), 8);
                    DECLARE @lo nchar(1) = (SELECT TOP (1) ch FROM #a WHERE ' + @letterOrDigit + N' ORDER BY ch COLLATE ' + @name + N');
                    DECLARE @hi nchar(1) = (SELECT TOP (1) ch FROM #a WHERE ' + @letterOrDigit + N' ORDER BY ch COLLATE ' + @name + N' DESC);
                    INSERT INTO #near SELECT #a.ch, #n.cp, #n.ch FROM #a CROSS JOIN #n
                    WHERE #a.ch + #n.ch COLLATE ' + @name + N' >= #a.ch + @lo AND #a.ch + #n.ch COLLATE ' + @name + N' <= #a.ch + @hi + @top;
                    INSERT INTO #found SELECT cp FROM #near AS p WHERE EXISTS (SELECT 1 FROM #a WHERE ' + @letterOrDigit + N'
                        AND p.x + p.ch COLLATE ' + @name + N' >= p.x + #a.ch AND p.x + p.ch COLLATE ' + @name + N' <= p.x + #a.ch + @top);
                    TRUNCATE TABLE #near;';
                EXEC (@sql);
                FETCH NEXT FROM each INTO @name;
            END;
            CLOSE each; DEALLOCATE each;
            SELECT DISTINCT cp FROM #found ORDER BY cp;
            SELECT name FROM #counted ORDER BY name;
            SELECT CONCAT(
                CASE WHEN N'ch' COLLATE Czech_CI_AI = N'c' + NCHAR(847) + N'h' THEN 'Czech_CI_AI ' ELSE '' END,
                CASE WHEN N'ch' COLLATE Czech_100_CI_AI = N'c' + NCHAR(847) + N'h' THEN 'Czech_100_CI_AI ' ELSE '' END,
                CASE WHEN N'cs' COLLATE Hungarian_100_CI_AI = N'c' + NCHAR(847) + N's' THEN 'Hungarian_100_CI_AI ' ELSE '' END,
                CASE WHEN N'll' COLLATE Traditional_Spanish_100_CI_AI = N'l' + NCHAR(847) + N'l' THEN 'Traditional_Spanish_100_CI_AI ' ELSE '' END,
                CASE WHEN N'k°' COLLATE Tamazight_100_CI_AI = N'k' + NCHAR(847) + N'°' THEN 'Tamazight_100_CI_AI' ELSE '' END);
            """);
#pragma warning disable CA2100 // The test's own batch.
        await using var command = new SqlCommand(batch.ToString(), connection) { CommandTimeout = 1200 };
#pragma warning restore CA2100
        var observed = new List<int>();
        var counted = new List<string>();
        string spanned;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                observed.Add(reader.GetInt32(0));
            await reader.NextResultAsync(token);
            while (await reader.ReadAsync(token))
                counted.Add(reader.GetString(0));
            await reader.NextResultAsync(token);
            await reader.ReadAsync(token);
            spanned = reader.GetString(0);
        }

        Assert.Empty(counted);
        Assert.Equal("", spanned);
        var modelled = Enumerable.Range(1, 65535).Where(cp => cp is < 32 or > 126 && !char.IsSurrogate((char)cp) && (plain ? NameComparison.MayCombineWithAscii((char)cp) : NameComparison.MayCombineWithAsciiThere((char)cp))).ToList();
        Assert.NotEmpty(observed);
        if (!plain)
            observed.RemoveAll(cp => NameComparison.MayCombineWithAscii((char)cp));
        Assert.True(observed.SequenceEqual(modelled), $"observed, as ranges: {Ranges(observed)}");
    }

    /// <summary>The collations that aren't binary, for <see cref="CoarsestCollationsAsync"/>.</summary>
    private const string CollationNames = "SELECT name FROM sys.fn_helpcollations() WHERE name NOT LIKE '%[_]BIN%';";

    /// <summary>
    /// The coarsest collation of each designator outside NotPlain, or of each in it, from <paramref name="names"/>, which runs <see cref="CollationNames"/>: ignoring case, accents, kana type and width wherever it has such a
    /// collation, since what a finer one takes for one so does the coarser.
    /// </summary>
    private static async Task<List<string>> CoarsestCollationsAsync(SqlCommand names, bool plain, CancellationToken token)
    {
        var collations = new List<string>();
        await using (var reader = await names.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                collations.Add(reader.GetString(0));
        }

        var coarsest = collations
            .Where(name => NameComparison.For(name).SettlesAsciiNames == plain)
            .GroupBy(BareDesignator, StringComparer.Ordinal)
            .Select(each => each.OrderBy(Sensitivities).ThenBy(name => name.Length).ThenBy(name => name, StringComparer.Ordinal).First())
            .ToList();
        Assert.NotEmpty(coarsest);
        return coarsest;
    }

    /// <summary>A collation's designator and version, without any of its options: <c>Japanese_XJIS_140</c> of <c>Japanese_XJIS_140_CI_AI_KS</c>.</summary>
    internal static string BareDesignator(string collation)
    {
        var at = collation.IndexOf("_CI_", StringComparison.Ordinal);
        if (at < 0)
            at = collation.IndexOf("_CS_", StringComparison.Ordinal);
        return at < 0 ? collation : collation[..at];
    }

    /// <summary>How many of case, accents, kana type, width and variation selectors a collation tells apart.</summary>
    private static int Sensitivities(string collation) =>
        ((string[])["_CS", "_AS", "_KS", "_WS", "_VSS"]).Count(option => collation.Contains(option, StringComparison.Ordinal));

    /// <summary>Sorted code points as inclusive ranges, <c>0x0080, 0x01B7,</c> each, as NameComparison's table holds them.</summary>
    private static string Ranges(List<int> points)
    {
        var text = new StringBuilder();
        for (var i = 0; i < points.Count;)
        {
            var j = i;
            while (j + 1 < points.Count && points[j + 1] == points[j] + 1)
                j++;
            text.Append(CultureInfo.InvariantCulture, $"0x{points[i]:X4}, 0x{points[j]:X4}, ");
            i = j + 1;
        }

        return text.ToString();
    }
}

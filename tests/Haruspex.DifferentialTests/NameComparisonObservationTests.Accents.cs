using System.Globalization;
using System.Text;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Model;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// Which accented letters each collation that ignores accents takes for their base (NameComparison's accent table, decision 0226),
// and how two CTEs whose names differ only by accents bind under collations that fold them and under ones that don't. Observed on
// SQL Server 2025 RTM-CU11; the sweep gave the same answer on 2022 RTM-CU28 for every collation the two share.
public partial class NameComparisonObservationTests
{
    private const string Accented = "WITH a AS (SELECT 'plain' AS v), á AS (SELECT 'accented' AS v) ";
    private const string Sequence = "WITH [S\u0326] AS (SELECT 'combining' AS v), [\u0218] AS (SELECT 'letter' AS v) ";
    private const string Diaeresis = "WITH [\u04D8] AS (SELECT 'plain' AS v), [\u04DA] AS (SELECT 'accented' AS v) ";

    [Theory]
    [InlineData("Latin1_General_CI_AI", Accented + "SELECT v FROM a;", "! 239")]
    [InlineData("Latin1_General_100_CS_AI", Accented + "SELECT v FROM a;", "! 239")]
    [InlineData("Latin1_General_100_CI_AI_SC_UTF8", Accented + "SELECT v FROM a;", "! 239")]
    [InlineData("SQL_Latin1_General_CP1_CI_AI", "WITH e AS (SELECT 'plain' AS v), é AS (SELECT 'accented' AS v) SELECT v FROM e;", "! 239")]
    [InlineData("Japanese_XJIS_140_CI_AI", "WITH e AS (SELECT 'plain' AS v), é AS (SELECT 'accented' AS v) SELECT v FROM e;", "! 239")]
    [InlineData("Greek_100_CI_AI", "WITH α AS (SELECT 'plain' AS v), ά AS (SELECT 'accented' AS v) SELECT v FROM α;", "! 239")]
    [InlineData("Greek_100_CI_AS", "WITH α AS (SELECT 'plain' AS v), ά AS (SELECT 'accented' AS v) SELECT v FROM ά;", "accented")]
    [InlineData("Latin1_General_100_CI_AI", "WITH á AS (SELECT 'accented' AS v) SELECT v FROM A;", "accented")]
    [InlineData("Latin1_General_100_CS_AI", "WITH A AS (SELECT 'upper' AS v), á AS (SELECT 'accented' AS v) SELECT v FROM á;", "accented")]
    [InlineData("Latin1_General_100_CS_AI", "WITH A AS (SELECT 'upper' AS v), á AS (SELECT 'accented' AS v) SELECT v FROM A;", "upper")]
    // Letters a designator keeps apart from their base: Icelandic's á, and Hungarian_Technical's capitals where case counts.
    [InlineData("Icelandic_100_CI_AI", Accented + "SELECT v FROM á;", "accented")]
    [InlineData("Icelandic_100_CI_AI", Accented + "SELECT v FROM a;", "plain")]
    [InlineData("Hungarian_Technical_100_CS_AI", "WITH A AS (SELECT 'plain' AS v), À AS (SELECT 'accented' AS v) SELECT v FROM À;", "accented")]
    [InlineData("Hungarian_Technical_100_CI_AI", "WITH A AS (SELECT 'plain' AS v), À AS (SELECT 'accented' AS v) SELECT v FROM A;", "! 239")]
    // A letter followed by a combining accent is the accented letter even where accents count, but not under a binary collation.
    [InlineData("Latin1_General_100_CI_AS", "WITH á AS (SELECT 'accented' AS v), [a\u0301] AS (SELECT 'combining' AS v) SELECT v FROM á;", "! 239")]
    [InlineData("Latin1_General_100_BIN2", "WITH á AS (SELECT 'accented' AS v), [a\u0301] AS (SELECT 'combining' AS v) SELECT v FROM [a\u0301];", "combining")]
    // Whether a sequence is its letter depends on the version: S + U+0326 is \u0218 (S with a comma below) from version 100, and two
    // names with it under version 80, whether accents count or not.
    [InlineData("Latin1_General_CI_AI", Sequence + "SELECT v FROM [\u0218];", "letter")]
    [InlineData("Latin1_General_CI_AS", Sequence + "SELECT v FROM [S\u0326];", "combining")]
    [InlineData("Latin1_General_100_CI_AI", Sequence + "SELECT v FROM [\u0218];", "! 239")]
    // A collation that heeds accents takes a few letters with a mark for their base: \u04DA (\u04D8 with a diaeresis) is \u04D8 under
    // Latin1_General_CI_AS and SQL_Latin1_General_CP1_CI_AS, not under Latin1_General_100_CI_AS.
    [InlineData("Latin1_General_CI_AS", Diaeresis + "SELECT v FROM [\u04D8];", "! 239")]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", Diaeresis + "SELECT v FROM [\u04D8];", "! 239")]
    [InlineData("Latin1_General_100_CI_AS", Diaeresis + "SELECT v FROM [\u04D8];", "plain")]
    public async Task Ctes_whose_names_differ_only_by_accents_are_one_name_exactly_where_the_collation_folds_the_letter(string collation, string query, string outcome) =>
        Assert.Equal(outcome, await OnCollation(collation, query));

    [Theory]
    // ConstructTests' statement: an inner [códe] is the inner table's code where accents are ignored, and the outer derived [códe]
    // where they count.
    [InlineData("Latin1_General_100_CI_AI", "1")]
    [InlineData("Latin1_General_100_CI_AS", "outer")]
    public async Task A_name_with_an_accent_is_the_inner_name_through_scopes_exactly_where_the_collation_folds_it(string collation, string outcome) =>
        Assert.Equal(outcome, await OnCollation(collation, "SELECT (SELECT TOP (1) [códe] FROM dbo.inner_t) AS v FROM (SELECT o.Code AS [códe] FROM dbo.outer_t AS o) AS d;", Spellings));

    /// <summary>
    /// The accent table (<c>NameComparison.Accents.g.cs</c>) is what the server does, both ways: for every designator outside
    /// <c>NotPlain</c>, the letters that every one of its collations that ignore accents takes for their base. A candidate is a
    /// character of the Basic Multilingual Plane whose canonical decomposition is one character and marks, neither of them a joining
    /// character (<c>NameComparison.MayCombineWithAscii</c>), which <c>Compare</c> settles only against itself. The file is written
    /// from this test's observations, so a run against the server either finds it exact or fails; <c>HARUSPEX_ACCEPT=1</c>
    /// rewrites it on 2025.
    /// </summary>
    [Fact]
    public async Task The_letters_each_collation_that_ignores_accents_takes_for_their_base_are_the_table_s()
    {
        await Server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        var candidates = AccentCandidates();
        var batch = new StringBuilder("SET NOCOUNT ON; CREATE TABLE #candidate (cp int PRIMARY KEY, bp int NOT NULL);");
        foreach (var chunk in candidates.Chunk(900))
            batch.Append("INSERT INTO #candidate VALUES ").AppendJoin(",", chunk.Select(c => $"({(int)c.Letter},{(int)c.Base})")).Append(';');
        batch.Append("""

            CREATE TABLE #ai (name sysname PRIMARY KEY, d sysname NOT NULL);
            INSERT INTO #ai SELECT name, LEFT(name, PATINDEX('%[_]C[IS][_]%', name) - 1) FROM sys.fn_helpcollations()
            WHERE name LIKE '%[_]AI%' AND name NOT LIKE '%[_]BIN%' AND PATINDEX('%[_]C[IS][_]%', name) > 0;
            CREATE TABLE #held (name sysname NOT NULL, cp int NOT NULL);
            DECLARE @name sysname, @sql nvarchar(max);
            DECLARE each CURSOR LOCAL FAST_FORWARD FOR SELECT name FROM #ai;
            OPEN each; FETCH NEXT FROM each INTO @name;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                SET @sql = N'INSERT INTO #held SELECT @n, cp FROM #candidate WHERE NCHAR(cp) COLLATE ' + @name + N' = NCHAR(bp);';
                EXEC sp_executesql @sql, N'@n sysname', @name;
                FETCH NEXT FROM each INTO @name;
            END;
            CLOSE each; DEALLOCATE each;
            SELECT d, MIN(name) FROM #ai GROUP BY d;
            SELECT a.d, h.cp FROM #held AS h JOIN #ai AS a ON a.name = h.name
            GROUP BY a.d, h.cp HAVING COUNT(*) = (SELECT COUNT(*) FROM #ai AS e WHERE e.d = a.d);
            """);
#pragma warning disable CA2100 // The test's own batch.
        await using var command = new SqlCommand(batch.ToString(), connection) { CommandTimeout = 600 };
#pragma warning restore CA2100
        var plain = new Dictionary<string, NameComparison>(StringComparer.Ordinal);
        var folds = new SortedDictionary<string, SortedSet<char>>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
            {
                if (NameComparison.For(reader.GetString(1)) is { SettlesAsciiNames: true } comparison)
                    plain.Add(reader.GetString(0), comparison);
            }

            Assert.True(await reader.NextResultAsync(token));
            while (await reader.ReadAsync(token))
            {
                var designator = reader.GetString(0);
                if (!plain.ContainsKey(designator))
                    continue;
                if (!folds.TryGetValue(designator, out var letters))
                    folds[designator] = letters = [];
                letters.Add((char)reader.GetInt32(1));
            }
        }

        Assert.Contains("Latin1_General_100", folds.Keys);

        // An older server has fewer designators than the table, which is held to what it does for those, and never written from it.
        if (Server.Version == ServerVersion.V2022)
        {
            Assert.Empty(folds.SelectMany(f => candidates.Where(c => plain[f.Key].Unaccented(c.Letter) == c.Letter == f.Value.Contains(c.Letter)).Select(c => $"{f.Key}: U+{(int)c.Letter:X4}")));
            return;
        }

        var source = AccentTableSource(folds, candidates.ToDictionary(c => c.Letter, c => c.Base));
        var path = Path.Combine(RepositoryPaths.Root, "src", "Haruspex.SqlServer.Model", "NameComparison.Accents.g.cs");
        if (Environment.GetEnvironmentVariable("HARUSPEX_ACCEPT") == "1")
            await File.WriteAllTextAsync(path, source, token);
        Assert.True(source == (await File.ReadAllTextAsync(path, token)).ReplaceLineEndings("\n"), $"{path} is not what the server does; rerun with HARUSPEX_ACCEPT=1 and read the diff.");
    }

    /// <summary>
    /// A letter the accent table folds is its base beside other characters too, not only alone: under the coarsest and the finest
    /// collation that ignores accents of each designator the table holds, every such letter before, after and between ASCII
    /// characters, a Cyrillic letter, a Han character and a folded letter, against its base in the same place. <c>Compare</c>
    /// replaces letters one at a time, which is the collation's equality only if no neighbour changes what a letter is taken for.
    /// </summary>
    [Fact]
    public async Task A_letter_the_accent_table_folds_is_its_base_beside_other_characters_too()
    {
        await Server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        var collations = new List<string>();
        await using (var names = new SqlCommand("SELECT name FROM sys.fn_helpcollations() WHERE name LIKE '%[_]AI%' AND name NOT LIKE '%[_]BIN%';", connection))
        await using (var reader = await names.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                collations.Add(reader.GetString(0));
        }

        var candidates = AccentCandidates();
        var chosen = collations
            .Where(name => candidates.Exists(c => NameComparison.For(name).Unaccented(c.Letter) != c.Letter))
            .GroupBy(name => name[..name.IndexOf(name.Contains("_CI_", StringComparison.Ordinal) ? "_CI_" : "_CS_", StringComparison.Ordinal)], StringComparer.Ordinal)
            .SelectMany(each => new[] { each.MinBy(n => (n.Length, n)), each.MaxBy(n => (n.Length, n)) })
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.Contains("Latin1_General_100_CI_AI", chosen);
        var batch = new StringBuilder("SET NOCOUNT ON; CREATE TABLE #m (name sysname NOT NULL, cp int NOT NULL, bp int NOT NULL); CREATE TABLE #failed (name sysname, cp int, x nchar(1));");
        var rows = chosen.SelectMany(name => candidates
            .Select(c => (c.Letter, Base: NameComparison.For(name).Unaccented(c.Letter)))
            .Where(c => c.Base != c.Letter)
            .Select(c => $"(N'{name}',{(int)c.Letter},{(int)c.Base})"));
        foreach (var chunk in rows.Chunk(900))
            batch.Append("INSERT INTO #m VALUES ").AppendJoin(",", chunk).Append(';');
        batch.Append("""

            DECLARE @x TABLE (x nchar(1) NOT NULL);
            INSERT INTO @x VALUES (N'a'), (N'Z'), (N'0'), (N'_'), (N'ж'), (N'中'), (N'é');
            SELECT * INTO #x FROM @x;
            DECLARE @name sysname, @sql nvarchar(max);
            DECLARE each CURSOR LOCAL FAST_FORWARD FOR SELECT DISTINCT name FROM #m;
            OPEN each; FETCH NEXT FROM each INTO @name;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                SET @sql = N'INSERT INTO #failed SELECT @n, m.cp, #x.x FROM #m AS m CROSS JOIN #x WHERE m.name = @n AND NOT (
                    (#x.x + NCHAR(m.cp)) COLLATE ' + @name + N' = #x.x + NCHAR(m.bp)
                    AND (NCHAR(m.cp) + #x.x) COLLATE ' + @name + N' = NCHAR(m.bp) + #x.x
                    AND (#x.x + NCHAR(m.cp) + #x.x) COLLATE ' + @name + N' = #x.x + NCHAR(m.bp) + #x.x);';
                EXEC sp_executesql @sql, N'@n sysname', @name;
                FETCH NEXT FROM each INTO @name;
            END;
            CLOSE each; DEALLOCATE each;
            SELECT COUNT(*) FROM #m;
            SELECT TOP (20) name, cp, x FROM #failed ORDER BY name, cp;
            """);
#pragma warning disable CA2100 // The test's own batch.
        await using var command = new SqlCommand(batch.ToString(), connection) { CommandTimeout = 600 };
#pragma warning restore CA2100
        await using var results = await command.ExecuteReaderAsync(token);
        Assert.True(await results.ReadAsync(token));
        Assert.True(results.GetInt32(0) > 0);
        Assert.True(await results.NextResultAsync(token));
        var failed = new List<string>();
        while (await results.ReadAsync(token))
            failed.Add($"{results.GetString(0)}: U+{results.GetInt32(1):X4} beside {results.GetString(2)}");
        Assert.Empty(failed);
    }

    /// <summary>
    /// Every character of the Basic Multilingual Plane outside ASCII whose canonical decomposition is one character and marks, with
    /// that character, leaving out joining characters on either side.
    /// </summary>
    private static List<(char Letter, char Base)> AccentCandidates()
    {
        static bool Joining(char c) => char.IsSurrogate(c) || NameComparison.MayCombineWithAscii(c);

        var candidates = new List<(char, char)>();
        for (var cp = 0x80; cp <= 0xFFFF; cp++)
        {
            var letter = (char)cp;
            // An unassigned code point has no decomposition, and .NET refuses to decompose U+FFFE and U+FFFF.
            if (char.IsSurrogate(letter) || Joining(letter) || CharUnicodeInfo.GetUnicodeCategory(letter) == UnicodeCategory.OtherNotAssigned)
                continue;
            var decomposed = letter.ToString().Normalize(NormalizationForm.FormD);
            var bases = decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)).ToList();
            if (bases.Count == 1 && bases[0] != letter && !Joining(bases[0]))
                candidates.Add((letter, bases[0]));
        }

        return candidates;
    }

    /// <summary>The accent table's source: every folded letter with its base, and each designator's letters as a set of them.</summary>
    private static string AccentTableSource(SortedDictionary<string, SortedSet<char>> folds, Dictionary<char, char> bases)
    {
        var letters = folds.Values.SelectMany(s => s).Distinct().Order().ToList();
        var index = letters.Select((c, i) => (c, i)).ToDictionary(p => p.c, p => p.i);
        var sets = new List<List<int>>();
        var setOf = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (designator, set) in folds)
        {
            var ranges = IndexRanges(set.Select(c => index[c]));
            var at = sets.FindIndex(s => s.SequenceEqual(ranges));
            if (at < 0)
            {
                at = sets.Count;
                sets.Add(ranges);
            }

            setOf[designator] = at;
        }

        var starts = new List<int> { 0 };
        foreach (var set in sets)
            starts.Add(starts[^1] + set.Count);

        static string Numbers(IEnumerable<int> values) =>
            string.Join("\n", values.Chunk(12).Select(line => "        " + string.Join(", ", line.Select(v => $"0x{v:X4}")) + ","));

        return $$"""
            // <auto-generated>
            // Written by NameComparisonObservationTests.The_letters_each_collation_that_ignores_accents_takes_for_their_base_are_the_table_s
            // (tests/Haruspex.DifferentialTests/NameComparisonObservationTests.Accents.cs) from SQL Server's answers. Don't edit it by hand:
            // rerun that test against a server with HARUSPEX_ACCEPT=1.
            // </auto-generated>
            using System.Collections.Frozen;

            namespace Haruspex.SqlServer.Model;

            public sealed partial class NameComparison
            {
                /// <summary>Every letter that some designator's collations that ignore accents take for its base, in order.</summary>
                private static ReadOnlySpan<ushort> AccentLetters =>
                [
            {{Numbers(letters.Select(c => (int)c))}}
                ];

                /// <summary>The base of each of <see cref="AccentLetters"/>, in the same order.</summary>
                private static ReadOnlySpan<ushort> AccentBases =>
                [
            {{Numbers(letters.Select(c => (int)bases[c]))}}
                ];

                /// <summary>Each set's letters, as inclusive ranges of indexes into <see cref="AccentLetters"/>: first, last, first, last.</summary>
                private static ReadOnlySpan<ushort> AccentSetRanges =>
                [
            {{Numbers(sets.SelectMany(s => s))}}
                ];

                /// <summary>Where each set's ranges start in <see cref="AccentSetRanges"/>, and, last, where the last set's end.</summary>
                private static ReadOnlySpan<ushort> AccentSetStarts =>
                [
            {{Numbers(starts)}}
                ];

                /// <summary>The set of the letters each designator, with its version, takes for their base under every collation of it that ignores accents.</summary>
                private static readonly FrozenDictionary<string, int> AccentSetOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
            {{string.Join("\n", setOf.Select(p => $"        [\"{p.Key}\"] = {p.Value},"))}}
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            }

            """;

        static List<int> IndexRanges(IEnumerable<int> sorted)
        {
            var ranges = new List<int>();
            foreach (var i in sorted)
            {
                if (ranges.Count > 0 && ranges[^1] == i - 1)
                {
                    ranges[^1] = i;
                }
                else
                {
                    ranges.Add(i);
                    ranges.Add(i);
                }
            }

            return ranges;
        }
    }
}

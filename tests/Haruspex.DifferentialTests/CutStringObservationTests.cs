using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A string LEFT, RIGHT, SUBSTRING, STUFF, UPPER or LOWER makes is as long as the widest character of its collation allows, in
/// bytes of a <c>varchar</c> or UTF-16 units of an <c>nvarchar</c>, and that length decides what is kept of a value beside it
/// (decision 0243). Observed on SQL Server 2025 RTM-CU10, the same at every level from 130 to 170.
/// </summary>
public class CutStringObservationTests(SqlServerFixture server)
{
    public static TheoryData<string> Collations { get; } =
    [
        "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_100_CI_AS_SC", "Latin1_General_100_CI_AS_SC_UTF8", "Latin1_General_100_BIN2_UTF8", "Japanese_CI_AS", "Japanese_XJIS_140_CI_AS",
        "Japanese_XJIS_140_CI_AS_UTF8", "Japanese_XJIS_140_BIN2",
    ];

    /// <summary>The last count that is an <c>int</c> once doubled, the two after it, and the largest there is.</summary>
    private static readonly string[] LargeCounts = ["1073741823", "1073741824", "1073741825", "2147483647"];

    private static async Task<ScratchDatabase> Database(SqlServerFixture server, string collation, CancellationToken token)
    {
        var scratch = await server.ScratchAsync(collation);
        foreach (var batch in (string[])[CutStrings.Tables, CutStrings.Row, .. CutStrings.Objects])
            await scratch.ExecuteAsync(batch, token);
        return scratch;
    }

    private static async Task<CallOutcome> Call(ScratchSession session, string batch)
    {
        await using var command = session.Command(batch);
        return await ObservedCall.Read(command, errorsAsMessages: false, TestContext.Current.CancellationToken);
    }

    /// <summary>The type of the column a form's query makes in a table, which is the query's own.</summary>
    private static async Task<string> TypeOf(ScratchSession session, CutStrings.Form form)
    {
        var answer = await Call(session, $"""
            SET NOCOUNT ON;
            {form.Body("INTO #made")};
            SELECT TYPE_NAME(c.system_type_id) + '(' + CAST(IIF(TYPE_NAME(c.system_type_id) LIKE 'n%', c.max_length / 2, c.max_length) AS varchar(9)) + ')' AS x
            FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made');
            DROP TABLE #made; DROP TABLE IF EXISTS #t;
            """);
        Assert.Null(answer.Error);
        return Assert.Single(answer.Sets)["x: ".Length..];
    }

    [Theory]
    [MemberData(nameof(Collations))]
    public async Task A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow(string collation)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Database(server, collation, token);
        var claims = CutStrings.Forms.Keys.ToDictionary(f => f, f => (Known: CutStrings.Claimed(f, collation), Without: CutStrings.Claimed(f, null), Inside: CutStrings.ClaimedInside(f, collation), InsideWithout: CutStrings.ClaimedInside(f, null)));
        var wrong = new List<string>();
        foreach (var level in server.Levels(130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var session = await scratch.SessionAsync(token);
            foreach (var (name, form) in CutStrings.Forms.Where(f => server.HasAllIn(f.Value.Body())))
            {
                var type = await TypeOf(session, form);
                var (known, without, inside, insideWithout) = claims[name];
                if (CutStrings.NotFollowed.Contains(name) || CutStrings.SometimesFollowed.Contains(name) ? !Holds(known, type) : known != type)
                    wrong.Add($"{name} at {level}: {type}, claimed {known}");
                if (CutStrings.CutTwice.Contains(name) ? without != "unknown" : !Holds(without, type))
                    wrong.Add($"{name} at {level}: {type}, claimed {without} without the collation");
                if (inside != "unknown" && inside != type)
                    wrong.Add($"{name} at {level}: {type}, claimed {inside} inside ISNULL");
                if (insideWithout != "unknown" && insideWithout != type)
                    wrong.Add($"{name} at {level}: {type}, claimed {insideWithout} inside ISNULL without the collation");
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "3,3,3,8,10,10")]
    [InlineData("Japanese_CI_AS", "6,6,6,8,20,20")]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8", "24,24,24,11,80,80")]
    public async Task Each_function_that_counts_characters_allows_for_the_widest_of_the_collation(string collation, string lengths)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Database(server, collation, token);
        await using var session = await scratch.SessionAsync(token);
        var answer = await Call(session, """
            SELECT LEFT(c.wide, 3) AS a, RIGHT(c.wide, 3) AS b, SUBSTRING(c.wide, 2, 3) AS c, STUFF(c.v, 2, 3, 'x') AS d, UPPER(c.v) AS e, LOWER(c.v) AS f INTO #made FROM dbo.crate AS c;
            SELECT STRING_AGG(CAST(c.max_length AS varchar(9)), ',') WITHIN GROUP (ORDER BY c.column_id) AS x FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made');
            """);

        Assert.Equal($"x: {lengths}", Assert.Single(answer.Sets));
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", null, "nvarchar(3),varchar(3)")]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8", null, "nvarchar(6),varchar(9)")]
    [InlineData("Japanese_XJIS_140_CI_AS", null, "nvarchar(12),varchar(6)")]
    [InlineData("Latin1_General_100_CI_AS_SC", CatalogCollations.Latin1, "nvarchar(3),varchar(3)")]
    [InlineData("Japanese_XJIS_140_CI_AS_UTF8", CatalogCollations.Latin1, "nvarchar(3),varchar(3)")]
    public async Task The_names_unpivot_gives_are_of_the_catalog_s_collation(string collation, string? catalog, string types)
    {
        // A contained database's names are of Latin1_General_100_CI_AS_KS_WS_SC, so nvarchar(6) and varchar(3) whatever its own is: seen on a
        // server of its own, since a server must be configured to have such a database.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation, catalog);
        await scratch.ExecuteAsync(CutStrings.Tables, token);
        await using var session = await scratch.SessionAsync(token);
        var seen = new List<string>();
        foreach (var (name, form) in CutStrings.OfNames)
        {
            // A conversion's width is known only where the database's collation gives the same.
            var type = await TypeOf(session, form);
            var claimed = CutStrings.Sql(CutStrings.Infer(form.Body(), collation, catalog: catalog ?? CatalogCollations.DatabaseDefault));
            seen.Add(type);
            Assert.True(name == "names_as_bytes" && catalog is not null ? Holds(claimed, type) : claimed == type, $"{name}: {type}, claimed {claimed}");
            Assert.True(Holds(CutStrings.Sql(CutStrings.Infer(form.Body(), collation)), type));
        }

        Assert.Equal(types, string.Join(',', seen));
    }

    /// <summary>Whether a claim is of the type, or of one of the same name that is longer.</summary>
    private static bool Holds(string claim, string type)
    {
        static (string Name, int Length) Read(string text) => text.Split('(', ')') is [var name, var length, ..] ? (name, int.Parse(length, CultureInfo.InvariantCulture)) : (text, 0);
        var (claimed, longest) = Read(claim);
        var (name, length) = Read(type);
        return claimed == name && longest >= length;
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", 1)]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8", 2)]
    [InlineData("Japanese_XJIS_140_CI_AS", 4)]
    public async Task Stuff_of_a_national_string_has_another_length_where_its_count_doubled_is_no_int(string collation, int width)
    {
        // STUFF at 5 of a string of 100 with one of 3: as long as (5 * width - 1) + 3 until the count is 1073741824, and then a
        // length no rule here gives, shorter and longer. A result that isn't national keeps to the rule.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        await using var session = await scratch.SessionAsync(token);
        foreach (var (text, by) in new[] { ("nvarchar", "nvarchar"), ("varchar", "nvarchar"), ("nvarchar", "varchar") })
            Assert.Equal($"x: {(5 * width) + 2},1,1,104", await Lengths(text, by));
        var bytes = (5 * (CharacterWidths.Of(collation).InVarChar ?? 0)) + 2;
        Assert.Equal($"x: {bytes},{bytes},{bytes},{bytes}", await Lengths("varchar", "varchar"));

        async Task<string> Lengths(string text, string by)
        {
            var calls = LargeCounts.Select((n, i) => $"STUFF(CAST('''' AS {text}(100)), 5, {n}, CAST('''' AS {by}(3))) AS x{i}");
            return Assert.Single((await Call(session, $"""
                SELECT STRING_AGG(CAST(IIF(system_type_name LIKE 'n%', max_length / 2, max_length) AS varchar(9)), ',') WITHIN GROUP (ORDER BY column_ordinal) AS x
                FROM sys.dm_exec_describe_first_result_set(N'SELECT {string.Join(", ", calls)}', NULL, 0);
                """)).Sets);
        }
    }

    [Theory]
    [InlineData("Japanese_XJIS_140_CI_AS")]
    [InlineData("Latin1_General_100_CI_AS_SC")]
    [InlineData("Latin1_General_100_BIN2")]
    public async Task A_collate_that_changes_only_utf8_is_ignored_over_a_national_string(string collation)
    {
        // Each way round, over a column and a literal. Another collation between them, a varchar, and a column of OPENJSON's WITH
        // each take what the COLLATE names.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        await using var session = await scratch.SessionAsync(token);
        var answer = await Call(session, $"""
            CREATE TABLE #t (n nvarchar(40) COLLATE {collation}, u nvarchar(40) COLLATE {collation}_UTF8, v varchar(40) COLLATE {collation}_UTF8);
            SELECT TOP 0 t.n COLLATE {collation}_UTF8 AS a, t.u COLLATE {collation} AS b, N'x' COLLATE {collation}_UTF8 AS c, CAST(t.v AS nvarchar(40)) COLLATE {collation} AS d,
                (t.n COLLATE Greek_CI_AS) COLLATE {collation}_UTF8 AS e, t.v COLLATE {collation} AS f, q.a AS g
            INTO #made FROM #t AS t CROSS APPLY OPENJSON(t.n) WITH (a nvarchar(10) COLLATE {collation}_UTF8) AS q;
            SELECT STRING_AGG(c.name + IIF(c.collation_name = '{collation}', '', IIF(c.collation_name = '{collation}_UTF8', '8', '?')), ',') WITHIN GROUP (ORDER BY c.column_id) AS x
            FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made');
            """);

        Assert.Equal("x: a,b8,c,d8,e8,f,g8", Assert.Single(answer.Sets));
    }

    [Fact]
    public async Task An_output_column_has_its_table_s_collation()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Database(server, "Latin1_General_100_CI_AS_SC_UTF8", token);
        await using var session = await scratch.SessionAsync(token);
        var answer = await Call(session, """
            SELECT STRING_AGG(system_type_name, ',') WITHIN GROUP (ORDER BY column_ordinal) AS x
            FROM sys.dm_exec_describe_first_result_set(N'UPDATE dbo.crate SET i = 1 OUTPUT LEFT(inserted.c1, 3) AS a, LEFT(deleted.c1, 3) AS b, LEFT(inserted.v, 3) AS c', NULL, 0);
            """);

        Assert.Equal("x: varchar(3),varchar(3),varchar(10)", Assert.Single(answer.Sets));
    }

    [Fact]
    public async Task What_reads_a_cut_string_for_a_number_or_a_date_is_of_one_type_under_every_collation()
    {
        // Each reader over each cut, described at the oldest level and the newest: one type and one nullability, whatever the
        // collation, and the type is what haruspex claims without one.
        var token = TestContext.Current.CancellationToken;
        var forms = CutStrings.AnyLength.Keys.SelectMany(r => CutStrings.Cuts.Select(c => (Name: $"{r} of {c}", Reading: CutStrings.Reading(r, c)))).ToList();
        var claims = forms.Select(f => CutStrings.Sql(CutStrings.Infer(f.Reading.Body(), null))).ToList();
        var columns = string.Join(", ", forms.Select((f, i) => $"{f.Reading.String} AS x{i}")).Replace("'", "''", StringComparison.Ordinal);
        var seen = forms.Select(_ => new HashSet<string>()).ToList();
        foreach (var collation in Collations)
            await Describe(collation);

        var wrong = forms.Select((f, i) => (f.Name, Claim: claims[i], Seen: seen[i])).Where(f => f.Seen.Count != 1 || f.Seen.Single()[..^2] != f.Claim).Select(f => $"{f.Name}: {string.Join(", ", f.Seen)}, claimed {f.Claim}").ToList();
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));

        async Task Describe(string collation)
        {
            await using var scratch = await Database(server, collation, token);
            foreach (var level in server.Levels(130, 170))
            {
                await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
                await using var session = await scratch.SessionAsync(token);
                var answer = await Call(session, $"""
                    SELECT STRING_AGG(CAST(CONCAT(system_type_name, ' ', is_nullable, error_message) AS varchar(max)), '|') WITHIN GROUP (ORDER BY column_ordinal) AS x
                    FROM sys.dm_exec_describe_first_result_set(N'SELECT {columns} FROM dbo.crate AS c', NULL, 0);
                    """);
                var described = Assert.Single(answer.Sets)["x: ".Length..].Split('|');
                Assert.Equal(forms.Count, described.Length);
                for (var i = 0; i < described.Length; i++)
                    seen[i].Add(described[i]);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Collations))]
    public async Task What_reads_a_cut_string_is_null_only_where_it_is_claimed_to_be_without_a_collation(string collation)
    {
        // Strings that are numbers, dates, neither, empty, and of characters each collation counts in its own way, one to a call,
        // since one that can't be converted ends it. Those errors are no value.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Database(server, collation, token);
        await scratch.ExecuteAsync("""
            INSERT dbo.crate (i, v, n, c, b, d, wide, far, c1, doc, n8)
            SELECT t.i, t.s, t.s, t.s, 0x61, '2026-12-24', REPLICATE(CAST(t.s AS varchar(max)), 400), REPLICATE(CAST(t.s AS nvarchar(max)), 400), 'a', N'{}', N'a'
            FROM (VALUES (1, N''), (2, N'12'), (3, N'20261224'), (4, N'1.25'), (5, N' 7'), (6, N'日本12'), (7, NCHAR(55357) + NCHAR(56832) + N'1'), (8, N'0'), (9, N'q'), (10, N'éa')) AS t(i, s);
            """, token);
        await using var session = await scratch.SessionAsync(token);
        var wrong = new List<string>();
        foreach (var reader in CutStrings.AnyLength.Keys)
        {
            var calls = CutStrings.Cuts.SelectMany((cut, k) => Enumerable.Range(1, 10).Select(i =>
                $"BEGIN TRY INSERT @seen SELECT {k}, COUNT(*), COUNT(q.x) FROM (SELECT {CutStrings.Reading(reader, cut).String} AS x FROM dbo.crate AS c WHERE c.i = {i}) AS q; END TRY BEGIN CATCH INSERT @seen VALUES ({k}, 0, 0); END CATCH;"));
            var answer = await Call(session, $"""
                SET NOCOUNT ON;
                DECLARE @seen TABLE (k int, n int, given int);
                {string.Join('\n', calls)}
                SELECT STRING_AGG(CAST(q.nulls AS varchar(9)), ',') WITHIN GROUP (ORDER BY q.k) AS x FROM (SELECT s.k, SUM(s.n - s.given) AS nulls FROM @seen AS s GROUP BY s.k) AS q;
                """);
            var nulls = Assert.Single(answer.Sets)["x: ".Length..].Split(',');
            Assert.Equal(CutStrings.Cuts.Count, nulls.Length);
            if (reader == "try_cast_int")
                Assert.All(CutStrings.Cuts.Zip(nulls), c => Assert.Equal((c.First, c.First != "LEFT('12', 1)"), (c.First, c.Second != "0")));
            wrong.AddRange(CutStrings.Cuts.Where((cut, k) => nulls[k] != "0" && Assert.Single(IrNavigation.Fields(CutStrings.Infer(CutStrings.Reading(reader, cut).Body(), null))).NullableBecause.Count == 0)
                .Select(cut => $"{reader} of {cut} is NULL"));
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Fact]
    public async Task A_length_the_collation_decides_decides_what_isnull_keeps()
    {
        // LEFT(@none, 3) is varchar(3), varchar(6) or varchar(10), and ISNULL cuts its second argument to that: a claim of the
        // longest would be false of what is made from it.
        var token = TestContext.Current.CancellationToken;
        var seen = new List<string>();
        foreach (var collation in new[] { "Latin1_General_100_CI_AS", "Japanese_CI_AS", "Latin1_General_100_CI_AS_SC_UTF8" })
            seen.Add($"{collation} {await Kept(collation)}");

        Assert.Equal(["Latin1_General_100_CI_AS x: abc", "Japanese_CI_AS x: abcdef", "Latin1_General_100_CI_AS_SC_UTF8 x: abcdefgh"], seen);

        async Task<string> Kept(string collation)
        {
            await using var scratch = await Database(server, collation, token);
            await using var session = await scratch.SessionAsync(token);
            return Assert.Single((await Call(session, "DECLARE @none varchar(10); SELECT ISNULL(LEFT(@none, 3), 'abcdefgh') AS x;")).Sets);
        }
    }

    [Fact]
    public async Task A_character_that_takes_more_in_its_other_case_or_as_a_pair_comes_back_whole()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Database(server, "Latin1_General_100_CI_AS_SC_UTF8", token);
        await using var session = await scratch.SessionAsync(token);
        var answer = await Call(session, """
            DECLARE @emoji nvarchar(20) = REPLICATE(NCHAR(128512), 10), @turned varchar(10) = REPLICATE(NCHAR(619), 5);
            SELECT DATALENGTH(LEFT(@emoji, 5)) / 2 AS units, DATALENGTH(@turned) AS bytes, DATALENGTH(UPPER(@turned)) AS upper_bytes;
            """);

        Assert.Equal("units,bytes,upper_bytes: 10,10,15", Assert.Single(answer.Sets));
    }

    [Fact]
    public async Task Every_collation_s_widest_character_is_as_the_catalogue_says()
    {
        // Every collation the catalogue has, each asked of LEFT(x, 1) COLLATEd to it: some 5,500 describes, in batches.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        var wrong = new List<string>();
        foreach (var names in CollationCatalogue.Names.Where(server.HasCollation).Order(StringComparer.Ordinal).Chunk(200))
        {
            var national = string.Join(", ", names.Select((n, i) => $"LEFT(CAST('' AS nvarchar(100)) COLLATE {n}, 1) AS n{i}"));
            var bytes = string.Join(", ", names.Select((n, i) => CharacterWidths.Of(n).InVarChar is null ? $"'' AS v{i}" : $"LEFT(CAST('' AS varchar(100)) COLLATE {n}, 1) AS v{i}"));
            var answer = await Call(session, $"""
                SELECT STRING_AGG(CAST(max_length AS varchar(max)), ',') WITHIN GROUP (ORDER BY column_ordinal) AS x
                FROM sys.dm_exec_describe_first_result_set(N'SELECT {(national + ", " + bytes).Replace("'", "''", StringComparison.Ordinal)}', NULL, 0);
                """);
            var lengths = Assert.Single(answer.Sets)["x: ".Length..].Split(',').Select(l => int.Parse(l, CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(names.Length * 2, lengths.Count);
            for (var i = 0; i < names.Length; i++)
            {
                var widths = CharacterWidths.Of(names[i]);
                if (widths.InNVarChar != lengths[i] / 2 || (widths.InVarChar is { } wide && wide != lengths[names.Length + i]))
                    wrong.Add($"{names[i]}: {lengths[names.Length + i]} and {lengths[i] / 2}, not {widths}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }
}

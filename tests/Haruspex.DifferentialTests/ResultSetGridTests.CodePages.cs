using System.Globalization;
using System.Text;
using Haruspex.Cli;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

// Text through a declared column long enough by the lengths alone, whose collation may take more bytes for its characters. Observed on
// SQL Server 2025 RTM-CU10.
public partial class ResultSetGridTests
{
    private const string Utf8 = "Latin1_General_100_CI_AS_SC_UTF8", Japanese = "Japanese_CI_AS";

    /// <summary>One collation or more of each multi-byte code page and a few of the single-byte ones, UTF-8's last.</summary>
    private static readonly string[] Pages =
    [
        Collation, "Greek_100_CI_AS", "Thai_CI_AS", Japanese, "Japanese_XJIS_140_CI_AS", "Chinese_PRC_CI_AS", "Chinese_Simplified_Pinyin_100_CI_AS", "Korean_90_CI_AS", "Korean_100_CI_AS",
        "Chinese_Taiwan_Stroke_CI_AS", "Chinese_Hong_Kong_Stroke_90_CI_AS", Utf8, "Japanese_XJIS_140_CI_AS_UTF8", "Latin1_General_100_BIN2_UTF8",
    ];

    [Fact]
    public async Task Each_code_page_takes_as_many_bytes_for_a_character_as_haruspex_allows()
    {
        // Every character of the first plane, held whole in each collation, then converted to every other: bytes over what it took.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await using var session = await scratch.SessionAsync(token);
        await Execute(session, "CREATE TABLE dbo.c (c nvarchar(1) COLLATE Latin1_General_BIN2 NOT NULL);", token);
        await Execute(session, "INSERT INTO dbo.c SELECT NCHAR(s.value) FROM GENERATE_SERIES(1, 65535) AS s WHERE s.value NOT BETWEEN 0xD800 AND 0xDFFF;", token);
        var differences = new List<string>();
        foreach (var from in (string?[])[null, .. Pages])
        {
            var held = from is null ? "SELECT c.c AS v, 1 AS took FROM dbo.c AS c" : $"SELECT CONVERT(varchar(8), c.c COLLATE {from}) AS v, DATALENGTH(CONVERT(varchar(8), c.c COLLATE {from})) AS took FROM dbo.c AS c WHERE CONVERT(nvarchar(8), CONVERT(varchar(8), c.c COLLATE {from})) = c.c";
            await Execute(session, $"DROP TABLE IF EXISTS dbo.held; SELECT q.v, q.took INTO dbo.held FROM ({held}) AS q;", token);
            foreach (var to in Pages)
            {
                var most = Convert.ToInt32((await Read(session, $"SELECT MAX(CEILING(1.0 * DATALENGTH(CONVERT(varchar(8), h.v COLLATE {to})) / h.took)) FROM dbo.held AS h;", token)).Value?.ToString(), CultureInfo.InvariantCulture);
                var (source, target) = (from is null ? null : CharacterWidths.Of(from).InVarChar, CharacterWidths.Of(to).InVarChar);
                var allowed = (from is null, source, target) switch { (_, 8, _) or (_, _, 1) => 1, (_, _, 8) => 3, (_, 2, 2) => (int?)null, _ => 2 };

                // Between two double-byte pages haruspex says nothing, since a width doesn't say which page it is.
                if (allowed is null ? most > 2 : most != allowed)
                    differences.Add($"{from ?? "nvarchar"} into {to}: {most} bytes, not {allowed}");
            }
        }

        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }

    [Theory]
    [InlineData(Collation)]
    [InlineData(Utf8)]
    [InlineData(Japanese)]
    public async Task Text_is_cut_by_the_bytes_of_the_declared_collation_where_haruspex_says_it_may_be(string database)
    {
        string[] sources = ["nvarchar(20)", "nchar(20)", "varchar(20)", "char(20)", .. ((string[])[Collation, Utf8, Japanese]).Select(c => $"varchar(20) COLLATE {c}")];
        string[] lengths = ["varchar(20)", "char(20)", "varchar(39)", "varchar(40)", "varchar(59)", "varchar(60)", "char(60)", "varchar(max)", "nvarchar(20)"];
        string[] declared = [.. lengths, .. ((string[])[Collation, Utf8, Japanese]).SelectMany(c => lengths.Select(l => $"{l} COLLATE {c}"))];
        string[] characters = ["a", "×", "€", "あ", "ｱ"];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(database);
        await using var session = await scratch.SessionAsync(token);
        var sql = new StringBuilder($"CREATE TABLE dbo.g (k int NOT NULL, {string.Join(", ", sources.Select((s, i) => $"c{i} {s} NULL"))});");
        await Execute(session, sql.ToString(), token);
        var cut = new HashSet<(string, string)>();
        for (var i = 0; i < sources.Length; i++)
        {
            await Execute(session, "TRUNCATE TABLE dbo.g;", token);
            foreach (var (character, k) in characters.Select((c, k) => (c, k)))
            {
                // As many of the character as the column holds: 20 of one byte or unit, fewer of more.
                await Execute(session, $"SET ANSI_WARNINGS OFF; INSERT INTO dbo.g (k, c{i}) VALUES ({k}, REPLICATE(N'{character}', 20)); SET ANSI_WARNINGS ON;", token);
            }

            sql.Append(CultureInfo.InvariantCulture, $"\nGO\nCREATE PROCEDURE dbo.sent{i} AS SELECT g.c{i} AS x FROM dbo.g AS g;");
            for (var k = 0; k < characters.Length; k++)
            {
                await Execute(session, $"CREATE OR ALTER PROCEDURE dbo.sent AS SELECT g.c{i} AS x FROM dbo.g AS g WHERE g.k = {k};", token);
                var whole = Assert.IsType<string>((await Read(session, "EXEC dbo.sent;", token)).Value);
                foreach (var type in declared)
                {
                    var (error, value) = await Read(session, $"EXEC dbo.sent WITH RESULT SETS ((x {type}));", token);
                    Assert.Null(error);
                    if (Assert.IsType<string>(value).TrimEnd().Length < whole.TrimEnd().Length)
                        cut.Add((sources[i], type));
                }
            }

            for (var j = 0; j < declared.Length; j++)
                sql.Append(CultureInfo.InvariantCulture, $"\nGO\nCREATE PROCEDURE dbo.call{i}_{j} AS EXEC dbo.sent{i} WITH RESULT SETS ((x {declared[j]}));");
        }

        var said = SaidOf(sql.ToString(), database, sources, declared);

        Assert.Equal(cut.Order(), said.Order());
        Assert.NotEmpty(cut);
    }

    [Theory]
    [InlineData("ééé", "eee")]
    [InlineData("ｱｲｳ", "ｱｲｳ")]
    public async Task A_literal_whose_characters_take_one_byte_in_a_double_byte_page_is_warned_of_though_it_is_not_cut(string literal, string arrives)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Japanese);
        await using var session = await scratch.SessionAsync(token);
        var callee = $"CREATE PROCEDURE dbo.sent0 AS SELECT N'{literal}' AS x;";
        await Execute(session, callee, token);

        var (error, value) = await Read(session, "EXEC dbo.sent0 WITH RESULT SETS ((x varchar(3)));", token);

        Assert.Null(error);
        Assert.Equal(arrives, value);
        Assert.Single(SaidOf($"{callee}\nGO\nCREATE PROCEDURE dbo.call0_0 AS EXEC dbo.sent0 WITH RESULT SETS ((x varchar(3)));", Japanese, [literal], ["varchar(3)"]));
    }

    /// <summary>Each type haruspex says may be cut short, and through which.</summary>
    private static HashSet<(string Sent, string Declared)> SaidOf(string sql, string collation, string[] sources, string[] declared)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-sent-");
        try
        {
            // Each call is on a line of its own, which places its warning.
            File.WriteAllText(Path.Join(dir.FullName, "grid.sql"), sql);
            var lines = sql.Split('\n');
            var project = SqlProject.Load(dir.FullName, collation);
            return [.. project.Infer(project.Procedures).Diagnostics.Where(d => d.Code == InferenceCodes.NarrowerDeclaredColumn).Select(d =>
            {
                Assert.Contains("may be cut short", d.Message, StringComparison.Ordinal);
                var call = lines[int.Parse(d.ToString().Split(':')[1], CultureInfo.InvariantCulture) - 1].Split("dbo.call")[1].Split(' ')[0].Split('_');
                return (sources[int.Parse(call[0], CultureInfo.InvariantCulture)], declared[int.Parse(call[1], CultureInfo.InvariantCulture)]);
            })];
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}

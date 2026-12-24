using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests;

/// <summary>
/// SQL Server removes a backslash directly before a line break, and the line break, from a string or binary literal, and keeps both
/// in a name; before a carriage return that no line feed follows it removes the backslash alone (<see cref="ServerReading"/>). Observed the same at levels 130 and 170 on SQL
/// Server 2025 RTM-CU10.
/// </summary>
public class LineContinuationObservationTests(SqlServerFixture server)
{
    private static readonly string[] Characters = ["\\", "\r", "\n", "a", " "];

    /// <summary>Strings of every mix of five of the characters that matter, and some others.</summary>
    private static readonly string[] Strings =
    [
        .. Characters.SelectMany(a => Characters.SelectMany(b => Characters.SelectMany(c => Characters.SelectMany(d => Characters.Select(e => $"'x{a}{b}{c}{d}{e}y'"))))),
        "N'ab\\\ncd'", "N'ab\\\r\ncd'", "'a\\\n'", "'\\\na'", "'\\\n'", "'a\\\n''b'", "N'a\\\u2028c'", "N'a\\\u0085c'", "'a\\\fc'",
    ];

    private static readonly string[] Binaries = ["0xAB\\\nCD", "0xAB\\\r\nCD", "0xAB\\\n\\\nCD", "0xA\\\nBC", "0xAB\\\n"];

    [Fact]
    public async Task A_literal_holds_what_haruspex_reads()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(token);
        foreach (var texts in ((string[])[.. Strings, .. Binaries]).Chunk(100))
        {
            await using var command = session.Command($"SELECT {string.Join(", ", texts)};");
            await using var row = await command.ExecuteReaderAsync(token);
            Assert.True(await row.ReadAsync(token));
            foreach (var (i, text) in texts.Index())
            {
                using var reader = new StringReader(text);
                var literal = Assert.IsAssignableFrom<Literal>(ServerReading.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).ParseExpression(reader, out var errors)));
                Assert.Empty(errors);
                Assert.Equal(row.GetValue(i) is byte[] bytes ? $"0x{Convert.ToHexString(bytes)}" : row.GetValue(i), literal is BinaryLiteral { Value.Length: var length } && length % 2 != 0 ? $"0x0{literal.Value["0x".Length..]}" : literal.Value);
            }
        }
    }

    private const string Table = "CREATE TABLE dbo.lc (s varchar(10) NOT NULL CONSTRAINT df_lc DEFAULT 'q\\\nr' CONSTRAINT ck_lc CHECK (s IN ('a\\\nb', 'q\\\r\nr')), [c\\\nd] int NULL);";

    private const string Procedure = """
        CREATE PROCEDURE dbo.lc_read AS
        SELECT t.s, t.s AS filtered, 'ab\
        cd' AS lit, LEN('ab\
        cd') AS n, JSON_VALUE('{"key":"x\
        y"}', '$.k\
        ey') AS v, 1 AS 'out\
        side', 2 AS [in\
        side], 3 AS "up\
        side"
        FROM dbo.lc AS t WHERE t.s = 'a\
        b';
        """;

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task A_check_a_default_a_path_and_a_column_s_name_hold_it_so_too(string lineBreak)
    {
        var token = TestContext.Current.CancellationToken;
        var procedure = Procedure.ReplaceLineEndings(lineBreak);
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in (string[])[Table, "INSERT dbo.lc (s) VALUES ('ab');", "INSERT dbo.lc DEFAULT VALUES;", procedure])
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        await using (var command = session.Command("SELECT STRING_AGG(s, ',') WITHIN GROUP (ORDER BY s) FROM dbo.lc;"))
            Assert.Equal("ab,qr", await command.ExecuteScalarAsync(token));
        var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun("dbo.lc_read", "none", "dbo.lc_read", new Dictionary<string, RunArgument>()));
        var ir = InferProcedure.Infer("dbo.lc_read", ("t.sql", Table), ("p.sql", procedure));

        Assert.Empty(ir.Unknowns);
        Assert.Single(Assert.Single(observed).Rows);
        Assert.Empty(IrValidator.Validate(ir, "dbo.lc_read", observed).Violations);
    }

    [Fact]
    public async Task A_string_in_double_quotes_is_joined_and_a_name_in_them_is_not()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(token);

        await using (var text = session.Command("EXEC ('SET QUOTED_IDENTIFIER OFF; SELECT \"ab\\\ncd\";');"))
            Assert.Equal("abcd", await text.ExecuteScalarAsync(token));
        await using var name = session.Command("SET QUOTED_IDENTIFIER ON; SELECT 1 AS \"ab\\\ncd\";");
        await using var row = await name.ExecuteReaderAsync(token);
        Assert.Equal("ab\\\ncd", row.GetName(0));
    }

    [Theory]
    [InlineData("EXEC ('SELECT ''ab' + 'cd''');", "abcd")]
    [InlineData("EXEC ('SEL\\\nECT ''abcd''');", "abcd")]
    // The outer literal keeps one backslash and one line feed, which its script's own literal then loses.
    [InlineData("EXEC ('SELECT ''ab\\\\\n\ncd''');", "abcd")]
    // Joined by the outer literal, the inner one holds a backslash and nothing to lose.
    [InlineData("EXEC ('SELECT ''ab\\\\\ncd''');", "ab\\cd")]
    public async Task Dynamic_sql_is_joined_as_a_literal_and_then_as_a_script(string sql, string expected)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command(sql);

        Assert.Equal(expected, await command.ExecuteScalarAsync(token));
    }
}

using Haruspex.Diagnostics;
using Haruspex.SqlServer.Sources;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Sources;

/// <summary>
/// Each run of batches that start with one setting is parsed from its own text (<c>ScriptParser</c>), and every position in it is
/// still the script's own: whatever ends a line, and whatever stands before the run or on the line of its <c>GO</c>.
/// </summary>
public class ScriptParserTests
{
    private static TSqlScript Parsed(string text)
    {
        var problems = new List<Diagnostic>();
        var script = ScriptParser.Parse(text, "a.sql", quotedIdentifier: true, ScriptUse.Folder, problems);
        Assert.Empty(problems);
        return Assert.IsType<ParsedScript>(script).Script;
    }

    /// <summary>A script of three runs, whose lines end with <paramref name="line"/> and whose second starts after <paramref name="after"/>, on the line of its <c>GO</c>.</summary>
    private static string Runs(string line, string after) => string.Join(line,
        "\tSELECT N'😀' AS first_one; /* a comment", "over two lines */ SELECT [a", "b] FROM t1;", "SET QUOTED_IDENTIFIER OFF", $"GO{after}",
        "", "\tSELECT \"😀\", 1 AS second_one;", "SET QUOTED_IDENTIFIER ON", "GO", "SELECT \"third\" FROM t3;");

    [Theory]
    [InlineData("\n", "")]
    [InlineData("\r\n", "")]
    [InlineData("\r", "")]
    [InlineData("\r\n", " 2")]
    [InlineData("\n", " -- 😀 and a comment")]
    [InlineData("\n", " /* one\nover two */ ")]
    [InlineData("\r\n", "\t\t")]
    public void Every_position_is_the_script_s_own(string line, string after)
    {
        var text = Runs(line, after);
        var script = Parsed(text);

        Assert.Equal(3, script.Batches.Select(b => b.ScriptTokenStream).Distinct(ReferenceEqualityComparer.Instance).Count());
        foreach (var token in script.Batches.SelectMany(b => b.ScriptTokenStream).Where(t => t.TokenType != TSqlTokenType.EndOfFile))
        {
            // The token's text is what stands at its offset, and its line and column are that offset's.
            Assert.Equal(token.Text, text.Substring(token.Offset, token.Text.Length));
            var before = SourceLines.Of(text[..token.Offset]);
            var inCrLf = token.Offset > 0 && text[token.Offset - 1] == '\r' && text[token.Offset] == '\n';
            if (!inCrLf)
                Assert.Equal((before.Count, before[^1].Length + 1), (token.Line, token.Column));
        }

        foreach (var statement in script.Batches.SelectMany(b => b.Statements))
            Assert.Equal(statement.ScriptTokenStream[statement.FirstTokenIndex].Offset, statement.StartOffset);
    }

    [Theory]
    [InlineData("GO")]
    [InlineData("GO 2")]
    [InlineData("GO -- the end")]
    [InlineData("GO\r\n")]
    [InlineData("GO\nGO\n\nGO")]
    public void A_script_that_ends_with_a_separator_has_no_batch_after_it(string end)
    {
        // The setting changes in the last batch, so what follows the last GO, which is nothing, is a run of its own.
        var script = Parsed("SELECT 1 AS a;\nSET QUOTED_IDENTIFIER OFF\n" + end);

        Assert.Equal([1], script.Batches.Select(b => b.StartLine));
    }

    [Fact]
    public void An_error_in_a_later_run_is_placed_in_the_script()
    {
        var problems = new List<Diagnostic>();
        Assert.Null(ScriptParser.Parse("SELECT 1;\r\nSET QUOTED_IDENTIFIER OFF\r\nGO -- 😀\r\n  SELECT FROM t;\r\nGO\r\nSELECT 2;\r\n", "a.sql", quotedIdentifier: true, ScriptUse.Folder, problems));
        Assert.Equal<DiagnosticLocation?>(new SourceLocation("a.sql", 4, 10), Assert.Single(problems).At);
    }

    [Fact]
    public void A_run_cut_short_is_an_error_at_its_own_end()
    {
        var problems = new List<Diagnostic>();
        Assert.Null(ScriptParser.Parse("SET QUOTED_IDENTIFIER OFF\nGO\nSET QUOTED_IDENTIFIER ON\nBEGIN\n  SELECT 1;\nGO\nSELECT 2;\n", "a.sql", quotedIdentifier: true, ScriptUse.Folder, problems));
        // The BEGIN is never ended: the run stops at the GO of line 6, and the batch after it reads by itself.
        Assert.Equal<DiagnosticLocation?>(new SourceLocation("a.sql", 6, 1), Assert.Single(problems).At);
    }

    [Fact]
    public void Each_run_holds_its_own_tokens_alone()
    {
        // What reading a script costs, counted: parsed from the whole script, each run would hold as many tokens as the script, and
        // a script whose modules alternate between settings, as SSMS writes one, would cost the square of its length.
        static int Tokens(int modules)
        {
            var text = string.Concat(Enumerable.Range(0, modules).Select(i => $"SET QUOTED_IDENTIFIER {(i % 2 == 0 ? "OFF" : "ON")}\nGO\nCREATE PROCEDURE dbo.p{i} AS SELECT {i} AS a\nGO\n"));
            return Parsed(text).Batches.Select(b => b.ScriptTokenStream).Distinct(ReferenceEqualityComparer.Instance).Cast<IList<TSqlParserToken>>().Sum(s => s.Count);
        }

        Assert.InRange(Tokens(80), 1, (2 * Tokens(40)) + 10);
    }
}

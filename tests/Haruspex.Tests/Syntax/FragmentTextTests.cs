using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Syntax;

/// <summary>
/// A fragment's text: as a message shows it, with nothing a string or binary literal holds, and whole, to compare
/// (docs/decisions/0267-a-message-shows-no-string-the-sql-holds.md).
/// </summary>
public class FragmentTextTests
{
    /// <summary>What reads a fragment's whole text, each to compare it. A message made from it would show what a literal holds.</summary>
    private static readonly string[] Comparing =
        ["src/Haruspex.SqlServer.Inference/AggregateKey.cs", "src/Haruspex.SqlServer.Inference/GroupRefusals.cs", "src/Haruspex.SqlServer.Inference/TableTypes.cs"];

    [Theory]
    [InlineData("EXEC dbo.p 'secret', N'secret', 0xC0DE, 12, NULL", "EXEC dbo.p '…', N'…', 0x…, 12, NULL")]
    [InlineData("EXEC dbo.p @password = 'it''s secret'", "EXEC dbo.p @password = '…'")]
    [InlineData("EXEC dbo.p @password = secret, @again = [secret]", "EXEC dbo.p @password = …, @again = …")]
    [InlineData("EXEC dbo.p \"secret\"", "EXEC dbo.p …")]
    [InlineData("SELECT DATEADD(day, 1, '2026-01-01')", "SELECT DATEADD(day, 1, '…')")]
    [InlineData("EXEC dbo.p ''", "EXEC dbo.p '…'")]
    [InlineData("SELECT \"name\" /* secret */ FROM [dbo].t", "SELECT \"name\" FROM [dbo].t")]
    [InlineData("SELECT * FROM OPENROWSET('SQL', 'far';'reader';'secret', 'SELECT 1')", "SELECT * FROM OPENROWSET('…', '…';'…';'…', '…')")]
    public void A_message_shows_no_string_the_sql_holds(string sql, string shown) => Assert.Equal(shown, FragmentText.OneLine(Statement(sql)));

    [Fact]
    public void A_double_quoted_string_is_hidden_where_the_setting_makes_it_one() =>
        Assert.Equal("SELECT \"…\"", FragmentText.OneLine(Statement("SELECT \"secret\"", quotedIdentifiers: false)));

    [Fact]
    public void A_long_text_is_cut_after_its_strings_are_hidden()
    {
        var columns = string.Join(", ", Enumerable.Range(1, 10).Select(i => $"column{i}"));

        // Cut first, the text would end inside the literal, which nothing then shows to be one.
        Assert.Equal($"SELECT '…', {columns}"[..77] + "...", FragmentText.OneLine(Statement($"SELECT '{new string('s', 200)}', {columns}")));
    }

    [Fact]
    public void The_text_to_compare_holds_every_literal_whole() =>
        Assert.Equal($"SELECT 'a', N'b', 0x01, '{new string('s', 200)}'", FragmentText.Normalised(Statement($"SELECT 'a',\n  N'b', 0x01, '{new string('s', 200)}'")));

    [Fact]
    public void Only_a_comparison_reads_the_whole_text()
    {
        var reading = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(f => File.ReadAllText(f).Contains("FragmentText.Normalised(", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(RepositoryPaths.Root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

        Assert.Equal(Comparing, reading);
    }

    private static TSqlStatement Statement(string sql, bool quotedIdentifiers = true)
    {
        var script = Assert.IsType<TSqlScript>(new TSql170Parser(quotedIdentifiers).Parse(new StringReader(sql), out var errors));
        Assert.Empty(errors);
        return Assert.Single(Assert.Single(script.Batches).Statements);
    }
}

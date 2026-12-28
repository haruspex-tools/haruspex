using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Syntax;

/// <summary>What is said of SQL that doesn't parse, without what a string of it holds (docs/decisions/0267-a-message-shows-no-string-the-sql-holds.md).</summary>
public class SyntaxErrorsTests
{
    private const string OpenString = "Expected but did not find a closing quotation mark after the character string that starts here.";

    private static string Refused(int number) => $"The parser refuses the SQL here (its error {number}). What it stopped at isn't shown, since it may be part of a string.";

    [Theory]
    [InlineData("SELECT FROM t", "Incorrect syntax near 'FROM'.")]
    [InlineData("SELECT 1 FROM t WHERE a b c", "Incorrect syntax near 'b'.")]
    [InlineData("DECLARE @a varchar(MOST)", "Expected MAX but encountered MOST instead.")]
    [InlineData("SELECT /* open", "Expected but did not find an end comment mark '*/'.")]
    public void The_parser_s_own_message_is_given_where_no_string_can_be_in_it(string sql, string message) => Assert.Equal([message], Messages(sql));

    [Fact]
    public void A_hint_that_is_none_is_named() => Assert.StartsWith("UNLOCKED is not a ", Assert.Single(Messages("SELECT 1 FROM t WITH (UNLOCKED)")), StringComparison.Ordinal);

    [Theory]
    [InlineData("CREATE LOGIN a WITH PASSWORD = 'secret' 'secret'", "Incorrect syntax near '…'.")]
    [InlineData("CREATE LOGIN a WITH PASSWORD = 'secret' N'secret'", "Incorrect syntax near N'…'.")]
    [InlineData("SELECT 0x5EC2E7 0x5EC2E7", "Incorrect syntax near 0x….")]
    [InlineData("RAISERROR('secret')", "Incorrect syntax near ')'.")]
    [InlineData("PRINT 'secret'; SELECT FROM t", "Incorrect syntax near 'FROM'.")]
    [InlineData("PRINT 'secret'; \\", "Incorrect syntax near '\\'.")]
    public void A_string_it_stops_at_is_hidden(string sql, string message) => Assert.Equal([message], Messages(sql));

    [Theory]

    // The quote that is missing or left over makes a string of the code, and words of what the string holds.
    [InlineData("EXEC dbo.p 'secret")]
    [InlineData("EXEC dbo.p secret'")]
    [InlineData("SELECT 'a; EXEC dbo.p 'secret'")]
    [InlineData("PRINT 'it's'; EXEC dbo.p 'secret'")]
    public void An_unclosed_string_is_named_by_its_place_alone(string sql) => Assert.Equal([OpenString], Messages(sql));

    [Theory]
    [InlineData("SELECT [secret")]
    [InlineData("SELECT \"secret")]
    public void An_unclosed_name_is_named_by_its_place_alone(string sql) =>
        Assert.Equal(["Expected but did not find a closing bracket or quotation mark after the name that starts here."], Messages(sql));

    [Theory]

    // Two faults, so that the quotes are even in number and the parser reads on: what the second string holds is a word to it.
    [InlineData("SELECT 'a FROM t WHERE p = 'secret word' OR q = b'", 46010)]

    // A bracket too many, or one too few, makes a name of the code and the string in it.
    [InlineData("CREATE LOGIN [a] WITH [PASSWORD = 'secret', DEFAULT_DATABASE = [master];", 46010)]
    [InlineData("SELECT [a, 'secret' AS b FROM [t] secret more", 46010)]

    // No quotes at all.
    [InlineData("CREATE LOGIN a WITH PASSWORD = secret", 46010)]
    [InlineData("EXEC dbo.p reader, secret more", 46010)]
    [InlineData("ALTER LOGIN a WITH PASSWORD = 0x5EC secret HASHED", 46005)]
    public void A_word_that_may_be_a_string_s_is_not_shown(string sql, int number) => Assert.Equal([Refused(number)], Messages(sql));

    [Fact]
    public void An_error_that_is_not_known_here_is_given_by_its_number() =>
        Assert.Equal([Refused(46999)], SyntaxErrors.Shown([new ParseError(46999, 7, 1, 8, "The value secret is out of range.")], "SELECT secret").Select(e => e.Message));

    [Fact]
    public void The_place_is_counted_from_where_the_text_starts()
    {
        const string Sql = "SELECT 1 'a' 'secret'";
        new TSql170Parser(true).Parse(new StringReader(Sql), out var errors, 100, 5, 1);

        var (error, message) = Assert.Single(SyntaxErrors.Shown(errors, Sql, 100));

        Assert.Equal((5, 14, "Incorrect syntax near '…'."), (error.Line, error.Column, message));
    }

    private static string[] Messages(string sql)
    {
        new TSql170Parser(true).Parse(new StringReader(sql), out var errors);
        return [.. SyntaxErrors.Shown(errors, sql).Select(e => e.Message)];
    }
}

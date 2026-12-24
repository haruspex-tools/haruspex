using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Syntax;
using Haruspex.Tests.Sources;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Syntax;

/// <summary>
/// A literal continued on the next line with a backslash holds neither the backslash nor the line break, wherever its text is read from
/// (observed: <c>LineContinuationObservationTests</c>).
/// </summary>
public class LineContinuationTests
{
    [Theory]
    [InlineData("'ab\\\ncd'", "abcd")]
    [InlineData("'ab\\\r\ncd'", "abcd")]
    [InlineData("N'ab\\\ncd'", "abcd")]
    [InlineData("'a\\\n\\\nc'", "ac")]
    [InlineData("'a\\\n''b'", "a'b")]
    [InlineData("0xAB\\\nCD", "0xABCD")]
    // One pass: a backslash and a line break that a removal brings together stay.
    [InlineData("'a\\\\\nc'", "a\\c")]
    [InlineData("'a\\\\\n\nc'", "a\\\nc")]
    // Before a carriage return that isn't a line feed's, only the backslash goes.
    [InlineData("'ab\\\rcd'", "ab\rcd")]
    [InlineData("'ab\\\r\r\ncd'", "ab\r\r\ncd")]
    // Not a continuation: a space between, and either character without the other.
    [InlineData("'a\\ \nc'", "a\\ \nc")]
    [InlineData("'a\\c'", "a\\c")]
    [InlineData("'a\nc'", "a\nc")]
    public void A_literal_continued_on_the_next_line_is_joined(string text, string expected)
    {
        using var reader = new StringReader(text);
        var parsed = ServerReading.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).ParseExpression(reader, out var errors));

        Assert.Empty(errors);
        Assert.Equal(expected, Assert.IsAssignableFrom<Literal>(parsed).Value);
        // It still covers its own text, so a location taken from it, or after it, is right.
        Assert.Equal((0, text.Length), (parsed?.StartOffset, parsed?.FragmentLength));
    }

    [Fact]
    public void A_folder_s_literals_checks_descriptions_paths_and_column_names_are_joined()
    {
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", """
            CREATE TABLE dbo.t (s varchar(10) NOT NULL CHECK (s IN ('sh\
            ut', 'open')), f varchar(10) NOT NULL);
            GO
            EXEC sys.sp_addextendedproperty N'MS_Description', N'Whether it is \
            open', N'SCHEMA', N'dbo', N'TABLE', N't', N'COLUMN', N's';
            """.ReplaceLineEndings("\n")), ("p.sql", """
            CREATE PROCEDURE dbo.p AS
            SELECT t.s, 'ab\
            cd' AS lit, t.f, JSON_VALUE('{"key":"x\
            y"}', '$.k\
            ey') AS v, 1 AS 'out\
            side', 2 AS [in\
            side]
            FROM dbo.t AS t WHERE t.f = 'le\
            ft';
            """.ReplaceLineEndings("\r\n")));

        Assert.Equal(["open", "shut"], Values(doc, "s").Order(StringComparer.Ordinal));
        Assert.Equal("Whether it is open", Field(doc, "s").Description);
        Assert.Equal(["abcd"], Values(doc, "lit"));
        Assert.Equal("varchar(4)", Assert.IsType<IrScalar>(Field(doc, "lit").Type).Sql);
        Assert.Equal(["left"], Values(doc, "f"));
        Assert.Equal(["xy"], Values(doc, "v"));
        Assert.Equal(["1"], Values(doc, "outside"));
        Assert.Equal(["2"], Values(doc, "in\\\r\nside"));
    }

    [Fact]
    public void A_package_s_module_and_checks_are_joined()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "a.dacpac");
        TestPackage.Write(path, TestPackage.Table("dbo", "t", "s varchar")[..^"</Element>".Length] + "<AttachedAnnotation Disambiguator=\"1\" /></Element>"
            + TestPackage.Check("dbo", "t", "s IN ('sh\\\nut', 'open')") + TestPackage.Procedure("dbo", "p", "SELECT t.s, 'ab\\\ncd' AS lit FROM dbo.t AS t;"));
        var project = SqlProject.LoadPackage(path, []);
        Assert.Empty(project.Diagnostics);
        var doc = project.Infer(project.Procedures).Expected();

        Assert.Equal(["open", "shut"], Values(doc, "s").Order(StringComparer.Ordinal));
        Assert.Equal(["abcd"], Values(doc, "lit"));
    }

    [Fact]
    public void What_follows_a_continued_literal_is_still_where_the_script_has_it()
    {
        using var dir = new TempDirectory();
        const string Text = "CREATE PROCEDURE dbo.p AS\nSELECT 'ab\\\ncd' AS lit, 8 AS m,\n  9 AS n;";
        dir.File("p.sql", Text);
        var read = SqlScriptFolder.Read(dir.Path);
        var procedure = read.Model.FindProcedure(new ObjectName("dbo", "p"));
        var select = Assert.IsType<QuerySpecification>(Assert.IsType<SelectStatement>(Assert.Single(Assert.IsType<SqlBody>(procedure?.Body).Statements.Statements)).QueryExpression);

        Assert.Equal([(2, 8), (3, 13), (4, 3)], select.SelectElements.Select(e => (e.StartLine, e.StartColumn)));
        Assert.Equal(["'ab\\\ncd' AS lit", "8 AS m", "9 AS n"], select.SelectElements.Select(e => Text.Substring(e.StartOffset, e.FragmentLength)));
    }

    [Fact]
    public void A_string_in_double_quotes_is_joined_and_a_name_in_them_is_not()
    {
        const string Select = "SELECT \"ab\\\ncd\" AS x";
        var doc = InferProcedure.Infer("dbo.*", ("p.sql", $"CREATE TABLE dbo.t ([ab\\\ncd] int NOT NULL);\nGO\nSET QUOTED_IDENTIFIER OFF;\nGO\nCREATE PROCEDURE dbo.text AS {Select};\nGO\nSET QUOTED_IDENTIFIER ON;\nGO\nCREATE PROCEDURE dbo.name AS {Select} FROM dbo.t;"));

        var types = doc.Types.Values.SelectMany(t => t.Fields).Select(f => Assert.IsType<IrScalar>(f.Type).Sql);
        Assert.Equal(["int", "varchar(4)"], types.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_query_file_s_literals_are_joined_and_its_text_is_sent_as_written()
    {
        using var dir = new TempDirectory();
        const string Text = "SELECT 'ab\\\ncd' AS x;";
        var file = QueryFileReader.Read(dir.File("q.sql", Text), "q.sql").Expected();
        Assert.Equal(Text, file.Text);

        var select = Assert.IsType<QuerySpecification>(Assert.IsType<SelectStatement>(Assert.Single(file.Statements.Statements)).QueryExpression);
        Assert.Equal("abcd", Assert.IsType<StringLiteral>(Assert.IsType<SelectScalarExpression>(Assert.Single(select.SelectElements)).Expression).Value);
    }

    private static List<string> Values(IrDocument doc, string field) =>
        [.. (Assert.IsType<IrScalar>(Field(doc, field).Type).Facets?.Values?.Items ?? []).Select(i => i.Text)];
}

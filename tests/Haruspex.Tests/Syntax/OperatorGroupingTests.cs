using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;
using Haruspex.SqlServer.Syntax;
using Haruspex.Tests.Sources;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Syntax;

/// <summary>
/// The operators of an expression are grouped as SQL Server groups them, wherever its text is read from. The groupings are the server's
/// (observed: <c>OperatorGroupingObservationTests</c>, by value and by type).
/// </summary>
public class OperatorGroupingTests
{
    [Theory]
    [InlineData("8 - 1 << 2", "((8 - 1) << 2)")]
    [InlineData("1 << 2 + 3", "((1 << 2) + 3)")]
    [InlineData("a << 1 * b", "(a << (1 * b))")]
    [InlineData("a * b << c * d", "((a * b) << (c * d))")]
    [InlineData("a | b >> c & d", "(((a | b) >> c) & d)")]
    [InlineData("a || b << c", "((a || b) << c)")]
    [InlineData("a << b << c", "((a << b) << c)")]
    [InlineData("a / b >> c % d - e", "(((a / b) >> (c % d)) - e)")]
    // Parentheses stay as written, and what is in them is grouped by itself.
    [InlineData("8 - (1 << 2)", "(8 - ((1 << 2)))")]
    [InlineData("(8 - 1 << 2) * 3", "((((8 - 1) << 2)) * 3)")]
    // ~ is of its operand alone, and a sign stays where it is written.
    [InlineData("~a + b << c", "((~a + b) << c)")]
    [InlineData("a << -b + c", "((a << -b) + c)")]
    // Inside another expression's operand.
    [InlineData("ABS(8 - 1 << 2) << 1 * 2", "(ABS(8 - 1 << 2) << (1 * 2))")]
    public void A_shift_is_grouped_with_the_sums_from_left_to_right_after_the_products(string text, string expected)
    {
        using var reader = new StringReader(text);
        var parsed = OperatorGrouping.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).ParseExpression(reader, out var errors));

        Assert.Empty(errors);
        Assert.Equal(expected, Grouped(parsed));
        // Each part still covers its own text, so a location taken from it is right.
        Assert.Equal(text, FragmentText.Normalised(Assert.IsAssignableFrom<TSqlFragment>(parsed)));
        Assert.Equal((0, text.Length), (parsed?.StartOffset, parsed?.FragmentLength));
    }

    [Fact]
    public void An_argument_s_own_operators_are_grouped_too()
    {
        using var reader = new StringReader("ABS(8 - 1 << 2)");
        var call = Assert.IsType<FunctionCall>(OperatorGrouping.AsServer(new TSql170Parser(initialQuotedIdentifiers: true).ParseExpression(reader, out _)));

        Assert.Equal("((8 - 1) << 2)", Grouped(Assert.Single(call.Parameters)));
    }

    private const string Shift = "t.small << 1 * t.big";

    [Fact]
    public void A_folder_s_script_and_its_computed_columns_and_checks_are_grouped_so()
    {
        using var dir = new TempDirectory();
        dir.File("t.sql", $"CREATE TABLE dbo.t (small tinyint NOT NULL, big bigint NOT NULL, c AS (small << 1 * big), CHECK (small << 1 * big > 0));\nGO\nCREATE PROCEDURE dbo.p AS SELECT {Shift} AS x, t.c FROM dbo.t AS t;");
        var project = SqlProject.Load(dir.Path);

        Assert.Equal(["tinyint", "tinyint"], Types(project));
        var check = Assert.IsType<BooleanComparisonExpression>(Assert.Single(Assert.Single(SqlScriptFolder.Read(dir.Path).Model.Tables).Checks).Expression);
        Assert.Equal("(small << (1 * big))", Grouped(check.FirstExpression));
    }

    [Fact]
    public void A_package_s_module_is_grouped_so()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "a.dacpac");
        TestPackage.Write(path, TestPackage.Table("dbo", "t", "small tinyint", "big bigint")[..^"</Element>".Length] + "<AttachedAnnotation Disambiguator=\"1\" /></Element>" + TestPackage.Check("dbo", "t", "small << 1 * big > 0") + TestPackage.Procedure("dbo", "p", $"SELECT {Shift} AS x FROM dbo.t AS t;"));
        var project = SqlProject.LoadPackage(path, []);

        Assert.Equal(["tinyint"], Types(project));
        var check = Assert.IsType<BooleanComparisonExpression>(Assert.Single(Assert.Single(DacpacReader.Read(path).Model.Tables).Checks).Expression);
        Assert.Equal("(small << (1 * big))", Grouped(check.FirstExpression));
    }

    [Fact]
    public void A_query_file_is_grouped_so()
    {
        using var dir = new TempDirectory();
        var file = QueryFileReader.Read(dir.File("q.sql", "SELECT 8 - 1 << 2 AS x;"), "q.sql").Expected();

        var select = Assert.IsType<QuerySpecification>(Assert.IsType<SelectStatement>(Assert.Single(file.Statements.Statements)).QueryExpression);
        Assert.Equal("((8 - 1) << 2)", Grouped(Assert.IsType<SelectScalarExpression>(Assert.Single(select.SelectElements)).Expression));
    }

    private static List<string?> Types(SqlProject project)
    {
        Assert.Empty(project.Diagnostics);
        var document = project.Infer(project.Procedures).Expected();
        var row = Assert.IsType<IrRef>(Assert.IsType<IrArray>(Assert.Single(Assert.Single(document.Objects).Results ?? []).Type).Items);
        return [.. document.Types[row.Name].Fields.Select(f => (f.Type as IrScalar)?.Sql)];
    }

    private static string Grouped(ScalarExpression? expression) => expression switch
    {
        BinaryExpression binary => $"({Grouped(binary.FirstExpression)} {Symbol(binary.BinaryExpressionType)} {Grouped(binary.SecondExpression)})",
        ParenthesisExpression inner => $"({Grouped(inner.Expression)})",
        { } other => FragmentText.Normalised(other),
        null => "",
    };

    private static string Symbol(BinaryExpressionType type) => type switch
    {
        BinaryExpressionType.Multiply => "*",
        BinaryExpressionType.Divide => "/",
        BinaryExpressionType.Modulo => "%",
        BinaryExpressionType.Add => "+",
        BinaryExpressionType.Subtract => "-",
        BinaryExpressionType.BitwiseAnd => "&",
        BinaryExpressionType.BitwiseOr => "|",
        BinaryExpressionType.LeftShift => "<<",
        BinaryExpressionType.RightShift => ">>",
        BinaryExpressionType.Concat => "||",
        _ => "?",
    };
}

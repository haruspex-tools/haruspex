using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Semantics;

// Names that differ only in case (decision 0107): their presence proves the database compares names by case, so a reference
// in one's own case is that one, under a collation not known as under one that compares by case (decision 0220). Reading
// reports a table's or a body's such names as an error (HAR1022, decision 0119); the binder is given them anyway here, as a
// model built otherwise may hold them.
public partial class BinderTests
{
    private const string CaseVariantColumns = "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, Code varchar(10) NOT NULL, code int NULL);";

    [Theory]
    [InlineData("Code")]
    [InlineData("code")]
    public void A_column_whose_name_another_differs_from_only_in_case_binds_to_its_own(string written)
    {
        var column = Assert.IsType<TableColumn>(new Sample($"SELECT {written}, id FROM dbo.item;", CaseVariantColumns, caseVariants: true).Resolve(written));

        Assert.Equal(written, column.Column.Name);
    }

    [Fact]
    public void A_column_whose_name_another_differs_from_only_in_case_in_neither_case_binds_to_neither() =>
        Assert.IsType<AmbiguousColumn>(new Sample("SELECT CODE, id FROM dbo.item;", CaseVariantColumns, caseVariants: true).Resolve("CODE"));

    [Fact]
    public void A_column_of_a_table_with_case_variants_elsewhere_still_binds() =>
        Assert.IsType<TableColumn>(new Sample("SELECT Code, id FROM dbo.item;", CaseVariantColumns, caseVariants: true).Resolve("id"));

    [Fact]
    public void A_star_binds_columns_that_differ_only_in_case_each_to_its_own()
    {
        var sample = new Sample("SELECT * FROM dbo.item;", CaseVariantColumns, caseVariants: true);
        var star = (SelectStarExpression)((QuerySpecification)((SelectStatement)sample.Statement).QueryExpression).SelectElements[0];
        var scope = ((BoundSpecification)sample.Query()).Scope;

        var columns = Assert.IsType<ExpandedStar>(sample.Binder.Star(star, scope)).Columns;

        Assert.Equal(["id", "Code", "code"], columns.Select(c => c.Name));
        Assert.All(columns, c => Assert.Equal(c.Name, Assert.IsType<TableColumn>(c.Column).Column.Name));
    }

    // Each part is as the source and the column are declared, or nothing here says that the database takes it for them.
    [Theory]
    [InlineData("name", "dbo.t", true)]
    [InlineData("NAME", "dbo.t", false)]
    [InlineData("t.name", "dbo.t", true)]
    [InlineData("T.name", "dbo.t", false)]
    [InlineData("X.name", "dbo.t AS x", false)]
    [InlineData("X.name", "(SELECT name FROM dbo.t) AS x", false)]
    [InlineData("x.name", "(SELECT name FROM dbo.t) AS x", true)]
    [InlineData("dbo.t.name", "dbo.t", true)]
    [InlineData("DBO.t.name", "dbo.t", false)]
    [InlineData("dbo.T.name", "dbo.t", false)]
    [InlineData("dbo.t.NAME", "dbo.t", false)]
    public void A_column_is_surely_the_one_named_only_where_every_part_of_its_name_is(string written, string source, bool surely)
    {
        var sample = new Sample($"SELECT {written} AS v FROM {source};");
        var column = Columns(((QuerySpecification)((SelectStatement)sample.Statement).QueryExpression).SelectElements[0]).Single();

        Assert.Equal(surely, DefinitionReads.IsSurely(sample.Resolve(written), column, sample.Model));
    }

    [Theory]
    [InlineData("@Total int", "DECLARE @total varchar(10);", "@Total", "@Total|@total")]
    [InlineData("@Total int", "DECLARE @total varchar(10);", "@TOTAL", "@Total|@total")]
    [InlineData("", "DECLARE @n int; DECLARE @N int;", "@n", "@n|@N")]
    [InlineData("", "DECLARE @rows TABLE (a int); DECLARE @Rows int;", "@rows", "@Rows|@rows")]
    public void A_variable_whose_name_another_differs_from_only_in_case_is_neither(string parameters, string body, string written, string variants)
    {
        var (declarations, _) = Declarations(parameters, body, caseVariants: true);

        var resolved = Assert.IsType<CaseVariantVariable>(Binder.Resolve(new VariableReference { Name = written }, NameEnvironment.Empty.WithDeclarations(declarations)));

        Assert.Equal(variants, string.Join("|", resolved.Variants));
    }

    [Fact]
    public void A_variable_declared_twice_with_one_spelling_is_still_one_variable()
    {
        var (declarations, _) = Declarations("", "DECLARE @n int;\nIF 1 = 0 DECLARE @n int;");

        Assert.IsType<LocalVariable>(Binder.Resolve(new VariableReference { Name = "@n" }, NameEnvironment.Empty.WithDeclarations(declarations)));
    }
}

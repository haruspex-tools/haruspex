using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A source not modelled that puts more names in scope than its own alias. The server's scoping is observed in
// A_source_not_modelled_has_the_names_it_puts_in_scope, A_write_through_a_name_inside_another_source_changes_the_table_it_names and
// A_write_names_a_source_inside_an_odbc_join_or_a_vector_search_and_never_the_table_predict_reads.
public partial class ConstructTests
{
    /// <summary>A table whose id is text, so that reading it in place of <c>dbo.t</c>'s shows.</summary>
    private const string Outer = "CREATE TABLE dbo.d (id nvarchar(5) NULL, n int NOT NULL);\nGO\n";

    private static IrDocument BesideD(string body) => Infer(("tables.sql", Tables + "\n" + Outer), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));

    [Theory]
    [InlineData("{oj dbo.t AS d LEFT OUTER JOIN dbo.u AS e ON e.id = d.id}")]
    [InlineData("{oj dbo.u AS e LEFT OUTER JOIN dbo.t AS d ON e.id = d.id}")]
    [InlineData("{oj dbo.d LEFT OUTER JOIN dbo.u AS e ON e.id = 1}")]
    [InlineData("PREDICT(MODEL = 0x00, DATA = dbo.t AS d) WITH (score float) AS p")]
    [InlineData("PREDICT(MODEL = 0x00, DATA = dbo.d) WITH (score float) AS p")]
    [InlineData("VECTOR_SEARCH(TABLE = dbo.t AS d, COLUMN = e, SIMILAR_TO = @v, METRIC = 'cosine', TOP_N = 1) AS s")]
    [InlineData("OPENDATASOURCE('MSOLEDBSQL', 'Server=elsewhere;').shop.dbo.d")]
    [InlineData("SEMANTICKEYPHRASETABLE(dbo.d, *)")]
    [InlineData("::d(1)")]
    public void A_name_inside_a_source_not_modelled_is_never_read_from_the_enclosing_query(string from)
    {
        var doc = BesideD($"DECLARE @v varbinary(10); SELECT (SELECT TOP (1) d.id FROM {from}) AS x, d.n FROM dbo.d AS d;");
        AssertUnknown(doc, "results[0][].x", IrUnknownReason.UnsupportedSource);
        Assert.IsType<IrScalar>(RowFields(doc)[1].Type);
    }

    [Theory]
    [InlineData("OPENQUERY(d, N'SELECT 1 AS id')")]
    [InlineData("CHANGETABLE(CHANGES dbo.d, 0) AS c")]
    [InlineData("dbo.t AS d PIVOT (MAX(code) FOR name IN ([x])) AS p")]
    public void A_name_a_source_hides_is_read_from_the_enclosing_query(string from)
    {
        // The server reads the enclosing query's d, the text.
        var doc = BesideD($"SELECT (SELECT TOP (1) d.id FROM {from}) AS x FROM dbo.d AS d;");
        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(RowFields(doc)[0].Type).Kind);
    }

    [Theory]
    [InlineData("{oj #t AS d LEFT OUTER JOIN dbo.u AS e ON e.id = d.id}")]
    [InlineData("VECTOR_SEARCH(TABLE = #t AS d, COLUMN = e, SIMILAR_TO = 0x, METRIC = 'cosine', TOP_N = 1) AS s")]
    public void A_write_through_a_name_inside_another_source_changes_what_is_known_of_its_table(string from)
    {
        // Read as a write of dbo.d, the NULL stored in #t would be lost, and its n claimed to be 1.
        var doc = BesideD($"""
            CREATE TABLE #t (id int NOT NULL, n int NULL);
            INSERT INTO #t (id, n) VALUES (1, 1);
            UPDATE d SET n = NULL FROM {from};
            SELECT n FROM #t;
            """);
        Assert.NotEmpty(RowFields(doc)[0].NullableBecause);
    }

    [Fact]
    public void Output_of_a_write_through_a_name_inside_an_odbc_join_is_of_its_table()
    {
        var doc = BesideD("DELETE d OUTPUT deleted.id FROM {oj dbo.t AS d LEFT OUTER JOIN dbo.u AS e ON e.id = d.id};");
        Assert.Equal(IrScalarKind.Number, Assert.IsType<IrScalar>(RowFields(doc)[0].Type).Kind);
    }

    [Theory]
    [InlineData("UPDATE d SET n = 1 OUTPUT deleted.id FROM PREDICT(MODEL = 0x00, DATA = dbo.t AS d) WITH (score float) AS p;")]
    [InlineData("DELETE d OUTPUT deleted.id FROM PREDICT(MODEL = 0x00, DATA = dbo.t AS d) WITH (score float) AS p;")]
    [InlineData("WITH c AS (SELECT id, n FROM dbo.d) UPDATE c SET n = 1 OUTPUT deleted.id FROM PREDICT(MODEL = 0x00, DATA = dbo.t AS c) WITH (score float) AS p;")]
    public void A_write_to_the_name_of_the_table_predict_reads_is_to_the_table_of_that_name(string body)
    {
        // dbo.d's id, the text, and not dbo.t's.
        var doc = BesideD(body);
        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(RowFields(doc)[0].Type).Kind);
    }
}

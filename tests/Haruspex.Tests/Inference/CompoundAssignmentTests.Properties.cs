namespace Haruspex.Tests.Inference;

// A SET names a property of a column by two parts, g.STSrid, and changes a column by a method, .WRITE or .modify. Both set the column (observed:
// SetColumnObservationTests).
public partial class CompoundAssignmentTests
{
    private const string Plot = "(g geometry, h geometry, w geography, x xml, n nvarchar(max), m nvarchar(max), STSrid int, a int)";

    /// <summary>Lists that set each of their columns once.</summary>
    public static TheoryData<string> SetOnce =>
        ["g.STSrid = 1, h.STSrid = 2", "[g].[STSrid] = 1, [h].[STSrid] = 2", "g.STSrid = 1, STSrid = 2", "STSrid = 2, g.STSrid = 1", "w.STSrid = 4326, g.STSrid = 1", "g.STSrid = 1, h = NULL", "n.WRITE('b', 0, 1), m.WRITE('c', 0, 1)"];

    /// <summary>Lists that set one column twice, and the column.</summary>
    public static TheoryData<string, string> SetTwice => new()
    {
        { "g.STSrid = 1, g.STSrid = 2", "g" },
        { "g = NULL, g.STSrid = 2", "g" },
        { "g.STSrid = 2, g = NULL", "g" },
        { "w.STSrid = 4326, w = NULL", "w" },
        { "n.WRITE('b', 0, 1), n.WRITE('c', 0, 1)", "n" },
        { "n.WRITE('b', 0, 1), n = 'c'", "n" },
        { "x.modify('insert <b/> into (/a)[1]'), x = NULL", "x" },
        { "x = NULL, x.modify('insert <b/> into (/a)[1]')", "x" },
    };

    [Theory]
    [MemberData(nameof(SetOnce))]
    public void A_property_or_a_method_of_each_of_two_columns_sets_each_once(string set)
    {
        foreach (var body in new[] { $"CREATE TABLE #t {Plot};\nUPDATE #t SET {set};", $"CREATE TABLE #t {Plot};\nUPDATE t SET {set} FROM #t AS t;", $"DECLARE @t TABLE {Plot};\nUPDATE @t SET {set};", $"DECLARE @t TABLE {Plot};\nMERGE @t AS t USING (SELECT 1 AS id) AS s ON t.a = s.id WHEN MATCHED THEN UPDATE SET {set};" })
        {
            var doc = Procedure(new(AnsiWarnings: true), $"{body}\nSELECT 2 AS after;");

            Assert.Empty(doc.Unknowns);
            Assert.Single(IrNavigation.Results(doc));
        }
    }

    [Theory]
    [MemberData(nameof(SetTwice))]
    public void A_column_set_by_its_property_or_a_method_and_again_is_set_twice(string set, string column)
    {
        var local = Procedure(new(AnsiWarnings: true), $"CREATE TABLE #t {Plot};\nUPDATE #t SET {set};\nSELECT 2 AS after;");

        Assert.Empty(local.Unknowns);
        Assert.Empty(IrNavigation.Results(local));
        foreach (var body in new[] { $"UPDATE @t SET {set};", $"UPDATE t SET {set} FROM @t AS t;", $"MERGE @t AS t USING (SELECT 1 AS id) AS s ON t.a = s.id WHEN MATCHED THEN UPDATE SET {set};" })
        {
            var doc = Procedure(new(AnsiWarnings: true), $"DECLARE @t TABLE {Plot};\n{body}\nSELECT 2 AS after;");

            Assert.Contains($"both set the column {column}, which SQL Server refuses (error 264)", Assert.Single(doc.Unknowns, u => u.Path == "results").Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("int")]
    [InlineData("geometry")]
    [InlineData("xml")]
    public void A_name_that_is_the_target_s_and_a_column_s_too_names_the_target_s_column(string type)
    {
        foreach (var write in new[] { "UPDATE f SET f.a = NULL FROM #t AS f;", "MERGE #t AS f USING (SELECT 1 AS id) AS s ON s.id = f.id WHEN MATCHED THEN UPDATE SET f.a = NULL;" })
        {
            var doc = Procedure(new(AnsiWarnings: true), $"CREATE TABLE #t (id int NULL, a int NULL, f {type} NULL);\nINSERT INTO #t VALUES (1, 1, NULL);\n{write}\nSELECT a FROM #t;");

            Assert.True(IrNavigation.Field(doc, "a").Nullable, write);
        }

        var twice = Procedure(new(AnsiWarnings: true), $"DECLARE @t TABLE (id int, a int, f {type});\nUPDATE f SET f.a = 1, a = 2 FROM @t AS f;\nSELECT 2 AS after;");

        Assert.Contains("both set the column a, which SQL Server refuses (error 264)", Assert.Single(twice.Unknowns, u => u.Path == "results").Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_another_source_has_too_may_be_a_property_where_the_table_s_columns_are_not_known()
    {
        // #t is made on one path alone, so its columns aren't known, and it may have a column g: the server runs this (observed).
        var doc = Procedure(new(AnsiWarnings: true), "DECLARE @n int = 1;\nIF @n = 1 CREATE TABLE #t (id int, g geometry, STSrid int);\nUPDATE t SET g.STSrid = 1, STSrid = 2 FROM #t AS t JOIN (SELECT 1 AS id) AS g ON g.id = t.id;\nSELECT 2 AS after;");

        Assert.Empty(doc.Unknowns);
        Assert.Single(IrNavigation.Results(doc));
    }

    [Theory]
    [InlineData("UPDATE g SET g.STSrid = 1, h.STSrid = 2 FROM @t AS g;")]
    [InlineData("UPDATE t SET t.g.STSrid = 1, t.h.STSrid = 2 FROM @t AS t;")]
    [InlineData("UPDATE t SET g.STSrid = 1, STSrid = 2 FROM @t AS t JOIN (SELECT 1 AS id) AS g ON g.id = t.a;")]
    [InlineData("UPDATE @t SET y.STSrid = 1, z.STSrid = 2;")]
    [InlineData("UPDATE @t SET a.b = 1, a = 2;")]
    [InlineData("UPDATE @t SET g.STX = 1, g = NULL;")]
    [InlineData("UPDATE @t SET g.StsRid = 1, g = NULL;")]
    [InlineData("UPDATE @t SET a.WRITE('b', 0, 1), a = 2;")]
    [InlineData("UPDATE @t SET n.WRITE('b'), n = 'c';")]
    [InlineData("UPDATE @t SET n.modify('b'), n = 'c';")]
    [InlineData("UPDATE @t SET x.MODIFY('insert <b/> into (/a)[1]'), x = NULL;")]
    public void A_name_the_server_refuses_for_another_reason_sets_no_column_twice(string update)
    {
        // Observed: 326, 4104, 209, 6595, 6592, 258, 313 and 227, none of which is checked.
        var doc = Procedure(new(AnsiWarnings: true), $"DECLARE @t TABLE {Plot};\n{update}\nSELECT 2 AS after;");

        Assert.DoesNotContain(doc.Unknowns, u => u.Detail.Contains("264", StringComparison.Ordinal));
    }

    [Fact]
    public void A_temporary_table_keeps_its_columns_types_after_a_property_is_set()
    {
        var doc = Procedure(new(AnsiWarnings: true), "SELECT CAST(NULL AS geometry) AS g, 1 AS a INTO #t;\nUPDATE #t SET g.STSrid = 1;\nSELECT a FROM #t;");

        Assert.Empty(doc.Unknowns);
        Assert.Equal("a", Assert.Single(IrNavigation.Fields(doc, 0)).Name);
    }
}

using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The set of values, and the range, of a value that may be null and that SQL Server may compute again (decision 0150): none is
/// claimed for a whole number, a <c>float</c> or <c>money</c>, since the value may not be one the query gives. Its type's own range stays.
/// </summary>
public class ComputedAgainValueSetTests
{
    private static readonly (string, string)[] Schema =
    [
        ("grade.sql", "CREATE TYPE inv.grade FROM int NOT NULL;"),
        ("item.sql", """
            CREATE TABLE inv.item (
                id int NOT NULL PRIMARY KEY,
                t tinyint NOT NULL CHECK (t IN (1, 2)), s smallint NOT NULL CHECK (s IN (1, 2)), i int NOT NULL CHECK (i IN (1, 2)), b bigint NOT NULL CHECK (b IN (1, 2)),
                g inv.grade NOT NULL CHECK (g IN (1, 2)), d decimal(5, 0) NOT NULL CHECK (d IN (1, 2)), w varchar(5) NOT NULL CHECK (w IN ('on', 'off')),
                seen int NULL CHECK (seen IN (1, 2)));
            """),
        ("flip.sql", "CREATE FUNCTION inv.flip(@id int) RETURNS int AS EXTERNAL NAME Inventory.Inventory.Flip;"),
        ("shelf.sql", "CREATE TABLE inv.shelf (id int NOT NULL PRIMARY KEY, r AS (IIF(inv.flip(id) = 1, 1, NULL)));"),
        ("tried.sql", """
            CREATE VIEW inv.tried AS
            SELECT k.id, IIF(inv.flip(k.id) = 1, k.t, NULL) AS t, IIF(inv.flip(k.id) = 1, k.s, NULL) AS s, IIF(inv.flip(k.id) = 1, k.i, NULL) AS i, IIF(inv.flip(k.id) = 1, k.b, NULL) AS b,
                IIF(inv.flip(k.id) = 1, k.g, NULL) AS g, IIF(inv.flip(k.id) = 1, k.d, NULL) AS d, IIF(inv.flip(k.id) = 1, k.w, NULL) AS w
            FROM inv.item AS k;
            """),
    ];

    private static IrField Read(string query)
    {
        var doc = InferProcedure.Infer("dbo.p", [.. Schema, ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{query}")]);
        AllTyped(doc);
        return Field(doc, "r");
    }

    private static IrFacets? Facets(IrField field) => Assert.IsType<IrScalar>(field.Type).Facets;

    private static string? Set(string query) =>
        Facets(Read(query))?.Values is { } values ? string.Join(",", values.Items.Select(v => v.Text)) : null;

    // ---- the types ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("t")]
    [InlineData("s")]
    [InlineData("i")]
    [InlineData("b")]
    [InlineData("g")]
    public void A_whole_number_that_may_be_computed_again_and_may_be_null_has_no_set(string column)
    {
        Assert.Null(Set($"SELECT o.{column} AS r FROM inv.tried AS o;"));
        Assert.Null(Set($"SELECT o.{column} AS r FROM inv.tried AS o WHERE o.{column} IS NOT NULL;"));
        Assert.Null(Set($"SELECT ISNULL(o.{column}, 1) AS r FROM inv.tried AS o WHERE o.{column} IS NOT NULL;"));
    }

    [Theory]
    [InlineData("d", "1,2")]
    [InlineData("w", "off,on")]
    public void A_decimal_and_a_string_keep_their_set(string column, string set)
    {
        var second = column == "d" ? "1" : "o.w";

        Assert.Equal(set, Set($"SELECT o.{column} AS r FROM inv.tried AS o WHERE o.{column} IS NOT NULL;"));
        Assert.Equal(set, Set($"SELECT ISNULL(o.{column}, {second}) AS r FROM inv.tried AS o WHERE o.{column} IS NOT NULL;"));
    }

    [Fact]
    public void The_types_own_range_stays_and_a_functions_goes()
    {
        var counted = Facets(Read("SELECT x.n AS r FROM (SELECT BIT_COUNT(inv.flip(k.id)) AS n FROM inv.item AS k) AS x;"));

        Assert.Equal(("-9223372036854775808", IrFactSourceKind.Type), (counted?.Min?.Value, counted?.Min?.From.Kind));
        Assert.Equal(("9223372036854775807", IrFactSourceKind.Type), (counted?.Max?.Value, counted?.Max?.From.Kind));

        // One that nothing computes again keeps the function's.
        Assert.Equal("32", Facets(Read("SELECT x.n AS r FROM (SELECT BIT_COUNT(k.seen) AS n FROM inv.item AS k) AS x;"))?.Max?.Value);
    }

    // ---- where the mark comes from ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT x.n AS r FROM inv.item AS k CROSS APPLY (VALUES (IIF(inv.flip(k.id) = 1, 1, NULL)), (2)) AS x(n);")]
    [InlineData("SELECT x.n AS r FROM (VALUES (IIF(CHECKSUM(NEWID()) > 0, 1, NULL)), (2)) AS x(n);")]
    [InlineData("SELECT x.n AS r FROM (SELECT IIF(CHECKSUM(NEWID()) > 0, 1, NULL) AS n UNION ALL SELECT 2) AS x;")]
    [InlineData("SELECT IIF(inv.flip(k.id) = 1, 1, NULL) AS r FROM inv.item AS k UNION ALL SELECT 2;")]
    [InlineData("SELECT IIF(inv.flip(k.id) = 1, 1, 2) AS r FROM inv.item AS k UNION ALL SELECT k.seen FROM inv.item AS k;")]
    [InlineData("SELECT x.n AS r FROM inv.item AS k CROSS APPLY (VALUES (IIF(inv.flip(k.id) = 1, 1, 2)), (k.seen)) AS x(n);")]
    [InlineData("SELECT u.r FROM (SELECT o.id, o.i FROM inv.tried AS o) AS y UNPIVOT (r FOR c IN (i)) AS u;")]
    public void A_list_a_union_all_and_an_unpivot_over_such_a_value_have_no_set(string query) => Assert.Null(Set(query));

    [Fact]
    public void An_isnull_goes_by_either_argument_and_its_own_type()
    {
        Assert.Null(Set("SELECT ISNULL(k.seen, o.d) AS r FROM inv.item AS k JOIN inv.tried AS o ON o.id = k.id WHERE o.d IS NOT NULL;"));

        // Stored values, a plain decimal among them.
        Assert.Equal("1,2", Set("SELECT ISNULL(k.seen, k.i) AS r FROM inv.item AS k;"));
        Assert.Equal("1,2", Set("SELECT ISNULL(k.seen, k.d) AS r FROM inv.item AS k;"));
    }

    [Fact]
    public void A_value_read_twice_has_no_set_through_an_isnull_and_keeps_it_elsewhere()
    {
        Assert.Null(Set("SELECT ISNULL(COALESCE((SELECT MAX(k.seen) FROM inv.item AS k), 2), k.seen) AS r FROM inv.item AS k;"));
        Assert.Null(Set("SELECT ISNULL(k.seen, COALESCE((SELECT MAX(k.seen) FROM inv.item AS k), 2)) AS r FROM inv.item AS k;"));
        Assert.Equal("1,2", Set("SELECT COALESCE((SELECT MAX(k.seen) FROM inv.item AS k), 2) AS r;"));
        Assert.Equal("1,2", Set("SELECT COALESCE((SELECT MAX(k.seen) FROM inv.item AS k), 2) AS r UNION ALL SELECT 1;"));
    }

    // ---- what reads it ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT CASE WHEN o.id > 0 THEN ISNULL(o.i, 1) ELSE 2 END AS r FROM inv.tried AS o WHERE o.i IS NOT NULL;")]
    [InlineData("SELECT COALESCE(ISNULL(o.i, 1), 2) AS r FROM inv.tried AS o WHERE o.i IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (SELECT ISNULL(o.i, 1) AS r FROM inv.tried AS o WHERE o.i IS NOT NULL) AS x WHERE x.r IN (1, 2);")]
    [InlineData("SELECT x.r FROM (SELECT ISNULL(o.i, 1) AS r FROM inv.tried AS o WHERE o.i IS NOT NULL) AS x UNION ALL SELECT 1;")]
    [InlineData("UPDATE k SET k.seen = 1 OUTPUT ISNULL(o.i, 1) AS r FROM inv.item AS k JOIN inv.tried AS o ON o.id = k.id WHERE o.i IS NOT NULL;")]
    [InlineData("UPDATE k SET k.seen = 1 OUTPUT o.i AS r FROM inv.item AS k JOIN inv.tried AS o ON o.id = k.id WHERE o.i IS NOT NULL;")]
    [InlineData("DELETE k OUTPUT ISNULL(o.i, 1) AS r FROM inv.item AS k JOIN inv.tried AS o ON o.id = k.id WHERE o.i IS NOT NULL;")]
    [InlineData("MERGE inv.item AS k USING (SELECT o.id, o.i FROM inv.tried AS o WHERE o.i IS NOT NULL) AS s ON s.id = k.id WHEN MATCHED THEN UPDATE SET k.seen = 1 OUTPUT ISNULL(s.i, 1) AS r;")]
    [InlineData("SELECT x.r INTO #k FROM (SELECT ISNULL(o.i, 1) AS r FROM inv.tried AS o WHERE o.i IS NOT NULL) AS x; SELECT k.r FROM #k AS k;")]
    [InlineData("CREATE TABLE #k (r int NULL); INSERT #k SELECT o.i FROM inv.tried AS o; SELECT k.r FROM #k AS k WHERE k.r IS NOT NULL;")]
    public void No_set_comes_back_in_what_reads_it(string query) => Assert.Null(Set(query));

    [Fact]
    public void A_stored_value_loses_its_set_by_its_reason_and_keeps_one_its_own_column_gives_it()
    {
        // SELECT INTO gives the column the value's reasons, so a number made of it has them too, though the rows are stored.
        const string into = "SELECT o.id, ISNULL(o.i, 1) AS i, ISNULL(o.d, 1) AS d INTO #k FROM inv.tried AS o;";
        Assert.Null(Set($"{into} SELECT k.i AS r FROM #k AS k;"));
        Assert.Null(Set($"{into} SELECT k.i AS r FROM #k AS k WHERE k.i IS NOT NULL;"));
        Assert.Null(Set($"{into} SELECT ISNULL(j.seen, k.d) AS r FROM inv.item AS j JOIN #k AS k ON k.id = j.id;"));

        // A declared column is null for its own reason, and its CHECK holds of what is stored.
        const string declared = "CREATE TABLE #k (r int NULL CHECK (r IN (1, 2))); INSERT #k SELECT o.i FROM inv.tried AS o; SELECT k.r FROM #k AS k";
        Assert.Equal("1,2", Set($"{declared};"));
        Assert.Equal("1,2", Set($"{declared} WHERE k.r IS NOT NULL;"));
    }

    [Theory]
    [InlineData("SELECT {0} FROM inv.shelf AS s;", "s")]
    [InlineData("SELECT {0} FROM inv.item AS j LEFT JOIN (SELECT k.id AS n, CASE WHEN inv.flip(k.id) = 1 THEN 1 ELSE 0 END AS r FROM inv.item AS k) AS x ON x.n = j.id;", "x")]
    public void A_star_gives_such_a_column_no_set_as_its_name_does(string query, string alias)
    {
        // Its own computed column, and a flag that an outer join may make NULL.
        Assert.Null(Set(query.Replace("{0}", $"{alias}.r", StringComparison.Ordinal)));
        Assert.Null(Set(query.Replace("{0}", $"{alias}.*", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_star_keeps_the_set_of_a_column_that_is_not_computed_again() =>
        Assert.Equal("1,2", Set("SELECT y.* FROM (SELECT k.seen AS r FROM inv.item AS k) AS y;"));

    [Fact]
    public void A_value_never_null_keeps_its_set()
    {
        const string flag = "SELECT x.f AS r FROM (SELECT CASE WHEN inv.flip(k.id) = 1 THEN 1 ELSE 0 END AS f FROM inv.item AS k) AS x";

        Assert.Equal("0,1", Set(flag + ";"));
        Assert.Equal("0,1", Set(flag + " WHERE x.f IS NOT NULL;"));
        Assert.Empty(Read(flag + ";").NullableBecause);

        // One an outer join may make NULL is no longer such a value.
        Assert.Null(Set("SELECT x.f AS r FROM inv.item AS j LEFT JOIN (SELECT k.id, CASE WHEN inv.flip(k.id) = 1 THEN 1 ELSE 0 END AS f FROM inv.item AS k) AS x ON x.id = j.id;"));
    }

    [Fact]
    public void A_whole_number_with_no_set_keeps_its_reasons_and_its_type()
    {
        var field = Read("SELECT ISNULL(o.i, 1) AS r FROM inv.tried AS o WHERE o.i IS NOT NULL;");

        Assert.Equal("int", Assert.IsType<IrScalar>(field.Type).Sql);
        Assert.Contains(field.NullableBecause, r => r.Rule == IrNullRule.ComputedAgain);
    }
}

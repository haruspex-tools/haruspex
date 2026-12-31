namespace Haruspex.Tests.Inference;

// A module that compares values of a type that can't be compared, with no operator (observed: ComparedTypeObservationTests;
// docs/decisions/0235).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("SELECT DISTINCT w.id, w.x FROM dbo.w AS w", "SELECT DISTINCT compares values of xml in column 2, which SQL Server refuses (error 421), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT w.id AS z FROM dbo.w AS w ORDER BY w.x", "ORDER BY w.x compares values of xml, which SQL Server refuses (error 305), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT w.j AS z FROM dbo.w AS w ORDER BY z", "ORDER BY z compares values of json, which SQL Server refuses (error 13636), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT w.id, w.j FROM dbo.w AS w ORDER BY 2", "ORDER BY 2 compares values of json, which SQL Server refuses (error 13636), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY w.x", "GROUP BY w.x compares values of xml, which SQL Server refuses (error 305), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT SUM(w.id) OVER (PARTITION BY w.x) AS z FROM dbo.w AS w", "PARTITION BY w.x compares values of xml, which SQL Server refuses (error 305), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT w.x FROM dbo.w AS w UNION SELECT w.x FROM dbo.w AS w", "UNION compares values of xml in column 1, which SQL Server refuses (error 5335), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT w.x FROM dbo.w AS w UNION ALL SELECT w.x FROM dbo.w AS w ORDER BY x", "ORDER BY x compares values of xml, which SQL Server refuses (error 305), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY w.id, CAST(w.vm AS geography)", "GROUP BY CAST(w.vm AS geography) compares values of geography, which SQL Server refuses (error 249), so the procedure cannot be created; convert them to `varbinary(max)`.")]
    [InlineData("SELECT w.id AS z FROM dbo.w AS w ORDER BY CAST(NULL AS geometry)", "ORDER BY CAST(NULL AS geometry) compares values of geometry, which SQL Server refuses (error 249), so the procedure cannot be created; convert them to `varbinary(max)`.")]
    [InlineData("SELECT DISTINCT CAST(NULL AS geography) AS z FROM dbo.w AS w", "SELECT DISTINCT compares values of geography in column 1, which SQL Server refuses (error 421), so the procedure cannot be created; convert them to `varbinary(max)`.")]
    [InlineData("SELECT w.id AS z FROM dbo.w AS w UNION SELECT CAST(NULL AS geography)", "UNION compares values of geography in column 1, which SQL Server refuses (error 5335), so the procedure cannot be created; convert them to `varbinary(max)`.")]
    [InlineData("SELECT CAST(NULL AS hierarchyid) AS z UNION SELECT CAST(NULL AS geography)", "column 1 of its UNION converts geography to hierarchyid implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT CAST('a' AS text) AS z UNION SELECT CAST(NULL AS hierarchyid)", "column 1 of its UNION converts text to hierarchyid implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    // A list of three with a hierarchyid first, in the middle and last; with an xml among them, and an untyped NULL.
    [InlineData("SELECT CAST(NULL AS hierarchyid) AS z UNION SELECT CAST(NULL AS geography) UNION SELECT CAST(NULL AS hierarchyid)", "column 1 of its UNION converts geography to hierarchyid implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT CAST(NULL AS geography) AS z UNION SELECT CAST(NULL AS hierarchyid) UNION SELECT CAST(NULL AS geography)", "UNION compares values of geography in column 1, which SQL Server refuses (error 5335), so the procedure cannot be created; convert them to `varbinary(max)`.")]
    // Two of one type and collation beside it.
    [InlineData("SELECT CAST('a' AS text) AS z UNION SELECT CAST(NULL AS hierarchyid) UNION SELECT CAST('a' AS text)", "column 1 of its UNION converts text to hierarchyid implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT CAST('a' AS text) AS z UNION SELECT CAST('a' AS text) UNION SELECT CAST(NULL AS hierarchyid)", "column 1 of its UNION converts text to hierarchyid implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT CAST(NULL AS geography) AS z UNION SELECT CAST(NULL AS geography) UNION SELECT CAST(NULL AS hierarchyid)", "UNION compares values of geography in column 1, which SQL Server refuses (error 5335), so the procedure cannot be created; convert them to `varbinary(max)`.")]
    [InlineData("SELECT CAST(NULL AS hierarchyid) AS z UNION SELECT CAST('a' AS text) UNION SELECT CAST(NULL AS xml)", "UNION compares values of xml in column 1, which SQL Server refuses (error 5335), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT NULL AS z UNION SELECT CAST(NULL AS hierarchyid) UNION SELECT CAST('a' AS text)", "column 1 of its UNION converts text to hierarchyid implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT DISTINCT CAST(w.vm AS text) AS z FROM dbo.w AS w", "SELECT DISTINCT compares values of text in column 1, which SQL Server refuses (error 421), so the procedure cannot be created; convert them to `varchar(max)`.")]
    [InlineData("SELECT DISTINCT CAST(w.b AS image) AS z FROM dbo.w AS w", "SELECT DISTINCT compares values of image in column 1, which SQL Server refuses (error 421), so the procedure cannot be created; convert them to `varbinary(max)`.")]
    // A column whose type isn't known changes nothing: the error is one for them all.
    [InlineData("SELECT DISTINCT PARSENAME(N'a', 1) AS a, w.x FROM dbo.w AS w", "SELECT DISTINCT compares values of xml in column 2, which SQL Server refuses (error 421), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT w.* FROM dbo.w AS w)", "SELECT DISTINCT compares values of xml in column 4, which SQL Server refuses (error 421), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT w.x FROM dbo.w AS w)", "SELECT DISTINCT compares values of xml in column 1, which SQL Server refuses (error 421), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    // A DISTINCT after the sort, and a sort after the select list.
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION SELECT CAST(NULL AS vector(3))", "UNION compares values of vector(3) in column 1, which SQL Server refuses (error 5335), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION ALL SELECT w.j FROM dbo.w AS w ORDER BY z", "ORDER BY z compares values of json, which SQL Server refuses (error 13636), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION SELECT w.j FROM dbo.w AS w EXCEPT SELECT CAST(NULL AS vector(3)) ORDER BY z", "UNION compares values of json in column 1, which SQL Server refuses (error 5335), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("SELECT DISTINCT w.x FROM dbo.w AS w ORDER BY w.x", "ORDER BY w.x compares values of xml, which SQL Server refuses (error 305), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    public void Values_that_cannot_be_compared_refuse_the_module_that_compares_them(string query, string message)
    {
        var (outcome, reader) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    [InlineData("SELECT w.x FROM dbo.w AS w")]
    [InlineData("SELECT w.x FROM dbo.w AS w UNION ALL SELECT w.x FROM dbo.w AS w")]
    [InlineData("SELECT DISTINCT w.id, w.vm FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(w.x) AS z FROM dbo.w AS w WHERE w.x IS NOT NULL")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w WINDOW a AS (PARTITION BY w.x)")]
    // A vector beside a string is taken as the string, wherever in the operation the two are.
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION SELECT w.vm FROM dbo.w AS w")]
    [InlineData("SELECT w.vm AS z FROM dbo.w AS w EXCEPT SELECT CAST(NULL AS vector(3))")]
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION SELECT CAST(NULL AS vector(3)) UNION SELECT w.vm FROM dbo.w AS w")]
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION ALL SELECT w.vm FROM dbo.w AS w ORDER BY z")]
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION SELECT CAST(NULL AS vector(3)) UNION (SELECT CAST(NULL AS vector(3)) UNION ALL SELECT w.vm FROM dbo.w AS w)")]
    // What stands beside the vector may be a string.
    [InlineData("SELECT CAST(NULL AS vector(3)) AS z UNION SELECT dbo.missing(1)")]
    // The select list's x is an int, and its first column is.
    [InlineData("SELECT w.id AS x FROM dbo.w AS w ORDER BY x")]
    [InlineData("SELECT w.id AS x FROM dbo.w AS w ORDER BY (x)")]
    [InlineData("SELECT w.id, w.x FROM dbo.w AS w ORDER BY 1")]
    // Which column this names isn't known.
    [InlineData("SELECT w.id AS y, w.x AS y FROM dbo.w AS w ORDER BY y")]
    // EXISTS doesn't read a star's columns.
    [InlineData("SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT * FROM dbo.w AS w)")]
    [InlineData("SELECT 5 AS z WHERE NOT EXISTS ((SELECT DISTINCT w.id, * FROM dbo.w AS w))")]
    // A query over a table that isn't there waits until it runs.
    [InlineData("SELECT DISTINCT n.x, CAST(NULL AS xml) AS y FROM dbo.nowhere AS n")]
    public void Values_that_are_not_compared_or_of_no_known_type_refuse_nothing(string query)
    {
        var (outcome, _) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData(90, 0)]
    [InlineData(100, 1)]
    [InlineData(null, 1)]
    [InlineData(180, 0)]
    public void Values_that_cannot_be_compared_are_refused_at_every_level_it_was_observed_at(int? level, int refused) =>
        Assert.Equal(refused, Refusals(InKind("procedure", "", "SELECT DISTINCT w.x FROM dbo.w AS w", "Latin1_General_100_CI_AS", level, Typed).Outcome).Count);
}

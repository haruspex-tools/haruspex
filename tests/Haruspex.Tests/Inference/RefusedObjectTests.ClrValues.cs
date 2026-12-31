using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// A module that uses a value of a CLR type as no such value can be used (observed: ClrValueObservationTests; docs/decisions/0301).
public partial class RefusedObjectTests
{
    private const string Places = "CREATE TABLE dbo.place (id int NOT NULL PRIMARY KEY, at geography NULL, shape geometry NULL, node hierarchyid NULL, label nvarchar(20) NULL, raw varbinary(max) NULL, note text NULL, doc xml NULL);";

    [Theory]
    [InlineData("SELECT DISTINCT COALESCE(p.at, 'POINT(1 1)') AS z FROM dbo.place AS p", "421")]
    [InlineData("SELECT DISTINCT COALESCE(p.label, p.at) AS z FROM dbo.place AS p", "421")]
    [InlineData("SELECT p.id FROM dbo.place AS p ORDER BY CASE WHEN p.id = 1 THEN p.shape WHEN p.id = 2 THEN NULL ELSE p.raw END", "249")]
    [InlineData("SELECT DISTINCT CHOOSE(p.id, p.label, p.at) AS z FROM dbo.place AS p", "421")]
    [InlineData("SELECT DISTINCT v.z FROM dbo.place AS p CROSS APPLY (VALUES (p.label), (p.at)) AS v (z)", "421")]
    [InlineData("SELECT DISTINCT d.z FROM (SELECT p.at AS z FROM dbo.place AS p UNION ALL SELECT p.label FROM dbo.place AS p) AS d", "421")]
    [InlineData("SELECT CAST(IIF(p.id = 1, p.node, '/') AS int) AS z FROM dbo.place AS p", "529")]
    [InlineData("WITH r AS (SELECT p.id, p.at FROM dbo.place AS p UNION ALL SELECT r.id + 1, r.at FROM r WHERE r.id < 9) SELECT DISTINCT r.at FROM r", "421")]
    // What a method, a property and a call on the type give is of the type listed for it. One written on a column's name may be refused first, for a function of that name (327).
    [InlineData("SELECT p.id FROM dbo.place AS p ORDER BY p.at.STBuffer(1)", "249, unless it finds another error first")]
    [InlineData("SELECT p.id FROM dbo.place AS p ORDER BY at.STBuffer(1)", "249, unless it finds another error first")]
    [InlineData("SELECT DISTINCT (p.at).STAsText() AS z, p.shape.STCentroid() AS y FROM dbo.place AS p", "421, unless it finds another error first")]
    [InlineData("DECLARE @g geography; SELECT CAST(@g.STAsText() AS image) AS z", "529")]
    [InlineData("SELECT CAST((p.at).Lat AS date) AS z FROM dbo.place AS p", "529")]
    [InlineData("SELECT DISTINCT sys.geography::Parse(p.label) AS z FROM dbo.place AS p", "421")]
    [InlineData("SELECT DISTINCT geometry::[Null] AS z FROM dbo.place AS p", "421")]
    // What it is sorted by is refused first where it isn't selected (145) or is there twice (169), which isn't always said.
    [InlineData("SELECT DISTINCT p.id + 1 AS a, p.at FROM dbo.place AS p ORDER BY p.id", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.id + 1 AS a, p.at FROM dbo.place AS p ORDER BY p.id FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT (SELECT DISTINCT p.id + 1 AS a, p.at FROM dbo.place AS p ORDER BY p.id FOR XML PATH) AS z", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT 'a' + p.label AS a, p.at FROM dbo.place AS p ORDER BY 'A' + p.label", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT (SELECT p.id) AS a, p.at FROM dbo.place AS p ORDER BY (SELECT p.id)", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.id AS a, p.at FROM dbo.place AS p ORDER BY a, p.id FOR XML PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.at FROM dbo.place AS p ORDER BY p.id, p.id DESC", "145, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.at FROM dbo.place AS p ORDER BY p.id, p.raw", "145")]
    [InlineData("SELECT DISTINCT p.id AS a, p.at FROM dbo.place AS p ORDER BY a + 1 FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.label AS a, p.at FROM dbo.place AS p ORDER BY a COLLATE Latin1_General_BIN FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.id AS a, p.at FROM dbo.place AS p ORDER BY dbo.place.id FOR XML PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT ROW_NUMBER() OVER (ORDER BY p.id) AS a, p.at FROM dbo.place AS p ORDER BY ROW_NUMBER() OVER (ORDER BY p.id) FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT ROW_NUMBER() OVER (ORDER BY p.id) AS a, p.at FROM dbo.place AS p ORDER BY a FOR JSON PATH", "421")]
    [InlineData("SELECT DISTINCT p.id + 1 AS a, p.at FROM dbo.place AS p ORDER BY a", "421")]
    [InlineData("SELECT DISTINCT p.id + 1 AS a, p.at FROM dbo.place AS p ORDER BY p.id + 1 FOR XML PATH", "421")]
    [InlineData("SELECT DISTINCT p.id AS a, p.id AS b, p.at FROM dbo.place AS p ORDER BY a, b", "421")]
    [InlineData("SELECT DISTINCT p.* FROM dbo.place AS p ORDER BY p.id", "421")]
    [InlineData("SELECT DISTINCT p.at AS a FROM dbo.place AS p ORDER BY 1 FOR JSON PATH", "249")]
    // A table variable takes no CLR value in an expression, nor a DEFAULT of a CLR column (2785), which isn't said.
    [InlineData("DECLARE @t TABLE (h hierarchyid DEFAULT hierarchyid::GetRoot()); SELECT ABS(GETDATE()) AS z", "257 or 260, unless it finds another error first")]
    [InlineData("DECLARE @t TABLE (h hierarchyid DEFAULT NULL, n int DEFAULT ABS(GETDATE())); SELECT 1 AS z", "257 or 260, unless it finds another error first")]
    [InlineData("DECLARE @t TABLE (n int DEFAULT ABS(GETDATE()), h geography, c AS h.STArea()); SELECT 1 AS z", "257 or 260, unless it finds another error first")]
    [InlineData("DECLARE @t TABLE (h hierarchyid CHECK (h IS NOT NULL)); SELECT ABS(GETDATE()) AS z", "257 or 260, unless it finds another error first")]
    [InlineData("DECLARE @t TABLE (h hierarchyid, n int DEFAULT ABS(GETDATE())); SELECT 1 AS z", "257 or 260")]
    [InlineData("SELECT ABS(GETDATE()) AS z; DECLARE @t TABLE (h hierarchyid DEFAULT NULL)", "257 or 260")]
    // Under a FOR clause it compares its own columns, not the document's one.
    [InlineData("SELECT DISTINCT p.at FROM dbo.place AS p FOR XML PATH", "421")]
    [InlineData("SELECT DISTINCT p.at FROM dbo.place AS p FOR JSON PATH", "421")]
    [InlineData("SELECT (SELECT DISTINCT p.at FROM dbo.place AS p FOR XML PATH) AS z", "421")]
    [InlineData("SELECT (SELECT DISTINCT p.at FROM dbo.place AS p FOR JSON PATH) AS z", "421")]
    [InlineData("DECLARE @g geography; SELECT 1 AS z FROM dbo.place AS p GROUP BY @g.STBuffer(1)", "164")]
    [InlineData("SELECT 1 AS z FROM dbo.place AS p GROUP BY p.at.STBuffer(1)", "249, unless it finds another error first")]
    [InlineData("SELECT 1 AS z FROM dbo.place AS p GROUP BY (SELECT TOP (1) q.at FROM dbo.place AS q).STBuffer(1)", "144")]
    [InlineData("SELECT p.at.STAsText() AS z FROM dbo.place AS p GROUP BY p.id", "8120, unless it finds another error first")]
    public void A_clr_value_is_refused_as_one_of_its_type(string query, string error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(OverPlaces(query))).Message, StringComparison.Ordinal);

    [Theory]
    // A hierarchyid can be compared, and any of the three can be read.
    [InlineData("SELECT DISTINCT COALESCE(p.node, '/') AS z FROM dbo.place AS p")]
    [InlineData("SELECT COALESCE(p.at, p.label) AS z FROM dbo.place AS p")]
    [InlineData("SELECT DISTINCT COALESCE(dbo.missing(p.id), p.at) AS z FROM dbo.place AS p")]
    // A method's name is read exactly, and with its number of arguments. A project's own function of the name isn't taken for one.
    [InlineData("SELECT p.id FROM dbo.place AS p ORDER BY p.at.stBuffer(1)")]
    [InlineData("SELECT p.id FROM dbo.place AS p ORDER BY p.at.STBuffer(1, 2)")]
    [InlineData("SELECT p.id FROM dbo.place AS p ORDER BY p.node.GetLevel(), p.at.STAsText(), (p.at).Lat")]
    [InlineData("SELECT p.at.STAsText() AS z FROM dbo.place AS p GROUP BY p.at.STAsText()")]
    // Which columns an aggregate of theirs takes isn't followed.
    [InlineData("SELECT geography::UnionAggregate(p.at) AS z, MAX(p.id) AS y FROM dbo.place AS p")]
    // The parts of a recursive query are of two types, which the server refuses for that (240).
    [InlineData("WITH r AS (SELECT p.id, p.at AS z FROM dbo.place AS p UNION ALL SELECT r.id + 1, p.label FROM r INNER JOIN dbo.place AS p ON p.id = r.id) SELECT DISTINCT r.z FROM r")]
    [InlineData("WITH r AS (SELECT p.id, p.label AS z FROM dbo.place AS p UNION ALL SELECT r.id + 1, p.at FROM r INNER JOIN dbo.place AS p ON p.id = r.id) SELECT CAST(r.z AS int) AS y FROM r")]
    [InlineData("WITH r AS (SELECT p.id, p.doc AS z FROM dbo.place AS p UNION ALL SELECT r.id + 1, p.label FROM r INNER JOIN dbo.place AS p ON p.id = r.id) SELECT DISTINCT r.z FROM r")]
    public void A_clr_value_that_can_be_used_so_or_may_be_of_another_type_refuses_nothing(string query) => Assert.Empty(Refusals(OverPlaces(query)));

    [Theory]
    [InlineData("SELECT (SELECT p.id, p.at FROM dbo.place AS p FOR JSON PATH) AS j", "13604")]
    [InlineData("SELECT (SELECT p.id, p.at.STBuffer(1) AS b FROM dbo.place AS p FOR JSON AUTO) AS j", "13604, unless it finds another error first")]
    [InlineData("SELECT (SELECT p.at, p.id + 1 FROM dbo.place AS p FOR JSON PATH) AS j", "13604")]
    [InlineData("SELECT (SELECT p.id + 1, p.at FROM dbo.place AS p FOR JSON PATH) AS j", "13605")]
    [InlineData("SELECT (SELECT p.id AS a, p.id AS a, p.at FROM dbo.place AS p FOR JSON PATH) AS j", "13604")]
    [InlineData("SELECT (SELECT geography::Point(1, 1, 4326) AS g FOR JSON AUTO) AS j", "13600")]
    // A column whose type isn't known may be refused before a name is, and a function's own string may not.
    [InlineData("SELECT (SELECT CHOOSE(1, p.id, 2) AS v, p.id AS a, p.id AS a FROM dbo.place AS p FOR JSON PATH) AS j", "13601, unless it finds another error first")]
    [InlineData("SELECT (SELECT PARSENAME(p.label, 1) AS v, p.id AS a, p.id AS a FROM dbo.place AS p FOR JSON PATH) AS j", "13601")]
    public void A_document_with_a_spatial_column_is_refused_in_its_place(string query, string error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(OverPlaces(query))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT p.id, p.at FROM dbo.place AS p FOR JSON PATH")]
    [InlineData("SELECT (SELECT p.id, p.at.STAsText() AS b, p.node FROM dbo.place AS p FOR JSON PATH) AS j")]
    [InlineData("INSERT dbo.place (id, label) SELECT (SELECT p.at FROM dbo.place AS p FOR JSON PATH)")]
    [InlineData("INSERT dbo.place (label) SELECT (SELECT p.at FROM dbo.place AS p FOR JSON PATH), 1")]
    public void A_document_that_waits_or_is_written_or_comes_after_a_count_refuses_nothing(string query) => Assert.Empty(Refusals(OverPlaces(query)));

    /// <summary>A name the server doesn't find is refused before what a CLR value is refused for, unless it is in a later statement.</summary>
    [Theory]
    [InlineData("SELECT DISTINCT p.at, z.id AS z FROM dbo.place AS p FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.at FROM dbo.place AS p WHERE z.id = 1 FOR XML PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT COALESCE(p.at, 'x') AS g FROM dbo.place AS p JOIN dbo.place AS q ON q.id = z.id", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.at FROM dbo.place AS p JOIN dbo.place AS q ON q.id = p.id WHERE id = 1 FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT z.id AS z FROM dbo.place AS p; SELECT DISTINCT p.at FROM dbo.place AS p FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT p.at FROM dbo.place AS p FOR JSON PATH; SELECT z.id AS z FROM dbo.place AS p", "421")]
    [InlineData("SELECT z.id AS z, (SELECT p.at FROM dbo.place AS p FOR JSON PATH) AS j FROM dbo.place AS q", "13604, unless it finds another error first")]
    [InlineData("SELECT (SELECT p.at FROM dbo.place AS p FOR JSON PATH) AS j; SELECT z.id AS z FROM dbo.place AS p", "13604")]
    [InlineData("SELECT p.at AS a, z.id AS z FROM dbo.place AS p ORDER BY 1 FOR JSON PATH", "249, unless it finds another error first")]
    public void A_name_that_is_not_there_comes_before_what_a_clr_value_is_refused_for(string query, string error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(OverPlaces(query))).Message, StringComparison.Ordinal);

    /// <summary>A computed column is the same as its own expression, and as the column it is made of alone, so a query sorted by both is refused for that first (169).</summary>
    [Theory]
    [InlineData("SELECT DISTINCT s.id + 1 AS a, s.* FROM dbo.site AS s ORDER BY s.next, s.id + 1 FOR JSON PATH", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT s.id + 1 AS a, s.next, s.at FROM dbo.site AS s ORDER BY 1, s.next", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT s.id, s.same, s.at FROM dbo.site AS s ORDER BY s.same, s.id", "421, unless it finds another error first")]
    [InlineData("SELECT DISTINCT s.id, s.next, s.at FROM dbo.site AS s ORDER BY s.next, s.id", "421")]
    [InlineData("SELECT DISTINCT d.a, d.next, d.at FROM (SELECT s.id + 1 AS a, s.next, s.at FROM dbo.site AS s) AS d ORDER BY d.a, d.next", "421")]
    public void A_computed_column_may_be_sorted_by_twice(string query, string error)
    {
        var refused = Refusals(InferProcedure.Inferred(
            "dbo.p",
            ("t.sql", "CREATE TABLE dbo.site (id int NOT NULL, at geography NULL, next AS id + 1, same AS id);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS {query};")));

        Assert.Contains($"(error {error})", Assert.Single(refused).Message, StringComparison.Ordinal);
    }

    /// <summary>A computed column or a <c>CHECK</c> may call a method, and a table with one is refused for another expression alone.</summary>
    [Theory]
    [InlineData("level AS node.GetLevel()", null)]
    [InlineData("around AS at.STBuffer(1), CHECK (at.STSrid = 4326)", null)]
    [InlineData("level AS (node).GetLevel(), day AS CAST(node AS date)", "529")]
    [InlineData("level AS node.GetLevel(), day AS CAST(node AS date)", "529, unless it finds another error first")]
    [InlineData("day AS CAST(node AS date), level AS node.GetLevel()", "529")]
    [InlineData("day AS CAST((node).GetLevel() AS date)", "529")]
    public void A_table_with_a_clr_method_is_refused_for_another_expression_alone(string columns, string? error)
    {
        var refused = Refusals(InferProcedure.Inferred(
            "dbo.p",
            ("t.sql", $"CREATE TABLE dbo.site (id int NOT NULL, node hierarchyid NULL, at geography NULL, {columns});"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT s.id FROM dbo.site AS s;")));

        Assert.Equal(error is null ? [] : [$"(error {error})"], refused.Select(r => System.Text.RegularExpressions.Regex.Match(r.Message, @"\(error [^)]*\)").Value));
    }

    private static Outcome<IrDocument> OverPlaces(string query) => InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, Places).Outcome;
}

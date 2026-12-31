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
    public void A_clr_value_beside_a_string_or_a_binary_is_refused_as_one_of_its_type(string query, string error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(OverPlaces(query))).Message, StringComparison.Ordinal);

    [Theory]
    // A hierarchyid can be compared, and any of the three can be read.
    [InlineData("SELECT DISTINCT COALESCE(p.node, '/') AS z FROM dbo.place AS p")]
    [InlineData("SELECT COALESCE(p.at, p.label) AS z FROM dbo.place AS p")]
    [InlineData("SELECT DISTINCT COALESCE(dbo.missing(p.id), p.at) AS z FROM dbo.place AS p")]
    // The parts of a recursive query are of two types, which the server refuses for that (240).
    [InlineData("WITH r AS (SELECT p.id, p.at AS z FROM dbo.place AS p UNION ALL SELECT r.id + 1, p.label FROM r INNER JOIN dbo.place AS p ON p.id = r.id) SELECT DISTINCT r.z FROM r")]
    [InlineData("WITH r AS (SELECT p.id, p.label AS z FROM dbo.place AS p UNION ALL SELECT r.id + 1, p.at FROM r INNER JOIN dbo.place AS p ON p.id = r.id) SELECT CAST(r.z AS int) AS y FROM r")]
    [InlineData("WITH r AS (SELECT p.id, p.doc AS z FROM dbo.place AS p UNION ALL SELECT r.id + 1, p.label FROM r INNER JOIN dbo.place AS p ON p.id = r.id) SELECT DISTINCT r.z FROM r")]
    public void A_clr_value_that_can_be_used_so_or_may_be_of_another_type_refuses_nothing(string query) => Assert.Empty(Refusals(OverPlaces(query)));

    private static Outcome<IrDocument> OverPlaces(string query) => InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, Places).Outcome;
}

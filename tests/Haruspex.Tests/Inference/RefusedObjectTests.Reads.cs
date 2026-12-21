namespace Haruspex.Tests.Inference;

// A module that names a view or function SQL Server doesn't create, or not surely before it: the server then may defer the statement
// that names it, so nothing says that the module is refused (observed: BindingObservationTests.RefusedReads).
public partial class RefusedObjectTests
{
    /// <summary>Each view or function the server doesn't create, the level it is so at, a query that reads it, and the error warned of, if any.</summary>
    public static TheoryData<string, int, string, string?> NotCreated { get; } = new()
    {
        { "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", 170, "SELECT 5 AS z FROM dbo.item WHERE dbo.f() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)", "264" },
        { "CREATE FUNCTION dbo.f() RETURNS @r TABLE (k int NULL) AS BEGIN UPDATE @r SET k = 1, k = 2; RETURN; END;", 170, "SELECT 5 AS z FROM dbo.f() AS m CROSS JOIN (SELECT 1) AS d", "264" },
        { "CREATE VIEW dbo.f AS SELECT 5 AS k WHERE REGEXP_LIKE(N'a', N'a');", 160, "SELECT 5 AS z FROM dbo.f CROSS JOIN (SELECT 1) AS d", "195" },
        { "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT s.value AS k FROM STRING_SPLIT(N'a', N',') AS s;", 120, "SELECT 5 AS z FROM dbo.f() AS i CROSS JOIN (SELECT 1) AS d", "208" },
        { "CREATE VIEW dbo.f AS SELECT 5 AS k FROM dbo.nowhere;", 170, "SELECT 5 AS z FROM dbo.f CROSS JOIN (SELECT 1) AS d", null },
        { "CREATE FUNCTION dbo.f() RETURNS int WITH SCHEMABINDING AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.nowhere); END;", 170, "SELECT 5 AS z FROM dbo.item WHERE dbo.f() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)", null },
    };

    [Theory]
    [MemberData(nameof(NotCreated))]
    public void A_procedure_that_reads_what_the_server_does_not_create_is_unknown_and_not_warned_of(string definition, int level, string query, string? error)
    {
        var (outcome, reader) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", level, definition);

        var warnings = Refusals(outcome).Select(w => w.Message).ToList();
        if (error is null)
            Assert.Empty(warnings);
        else
            Assert.Contains($"(error {error})", Assert.Single(warnings), StringComparison.Ordinal);
        Assert.Contains("(error 8155), but it also names something that may not exist when it is created, so SQL Server either refuses to create the procedure or creates it and fails when it reaches the statement at", Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.item); END;", "SELECT 5 AS z FROM dbo.item WHERE dbo.f() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id AS k FROM dbo.item;\nGO\nCREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT k FROM dbo.v;", "SELECT 5 AS z FROM dbo.f() AS i CROSS JOIN (SELECT 1) AS d")]
    public void A_refused_procedure_that_reads_what_the_server_creates_is_warned_of(string definitions, string query)
    {
        var (outcome, _) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, definitions);

        Assert.StartsWith("dbo.p1: ", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    // A chain read by a procedure: its last view is over a missing table, refused itself, or created.
    [InlineData("CREATE VIEW dbo.{0} AS SELECT id FROM dbo.{1};", "CREATE VIEW dbo.{1} AS SELECT id FROM dbo.{2};", "CREATE VIEW dbo.{2} AS SELECT id FROM dbo.nowhere;", "SELECT 5 AS z FROM dbo.{0} CROSS JOIN (SELECT 1) AS d", "")]
    [InlineData("CREATE VIEW dbo.{0} AS SELECT id FROM dbo.{1};", "CREATE VIEW dbo.{1} AS SELECT id FROM dbo.{2};", "CREATE VIEW dbo.{2} AS SELECT 7 AS id FROM (SELECT 1) AS d;", "SELECT 5 AS z FROM dbo.{0} CROSS JOIN (SELECT 1) AS d", "dbo.{2}")]
    [InlineData("CREATE VIEW dbo.{0} AS SELECT id FROM dbo.{1};", "CREATE VIEW dbo.{1} AS SELECT id FROM dbo.{2};", "CREATE VIEW dbo.{2} AS SELECT id FROM dbo.item;", "SELECT 5 AS z FROM dbo.{0} CROSS JOIN (SELECT 1) AS d", "dbo.p1")]
    // Two or three that read each other: one is created before what it reads, and which isn't known, so none is said to be refused.
    [InlineData("CREATE FUNCTION dbo.{0}() RETURNS int AS BEGIN RETURN (SELECT 5 FROM dbo.item WHERE dbo.{1}() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)); END;", "CREATE FUNCTION dbo.{1}() RETURNS int AS BEGIN RETURN dbo.{0}(); END;", "", "SELECT 1 AS one", "")]
    [InlineData("CREATE FUNCTION dbo.{0}() RETURNS int AS BEGIN RETURN (SELECT 5 FROM dbo.item WHERE dbo.{1}() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)); END;", "CREATE FUNCTION dbo.{1}() RETURNS int AS BEGIN RETURN (SELECT 5 FROM dbo.item WHERE dbo.{2}() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)); END;", "CREATE FUNCTION dbo.{2}() RETURNS int AS BEGIN RETURN dbo.{0}(); END;", "SELECT 1 AS one", "")]
    // One that calls itself is created before it exists.
    [InlineData("CREATE FUNCTION dbo.{0}() RETURNS int AS BEGIN RETURN (SELECT 5 FROM dbo.item WHERE dbo.{0}() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)); END;", "", "", "SELECT 1 AS one", "")]
    // Two views over each other, neither of which can be created, one read by a procedure.
    [InlineData("CREATE VIEW dbo.{0} AS SELECT 1 AS id FROM dbo.{1};", "CREATE VIEW dbo.{1} AS SELECT 1 AS id FROM dbo.{0};", "", "SELECT 5 AS z FROM dbo.{0} CROSS JOIN (SELECT 1) AS d", "")]
    [InlineData("CREATE VIEW dbo.{0} AS SELECT 1 AS id FROM dbo.{1};", "CREATE VIEW dbo.{1} AS SELECT 1 AS id FROM dbo.{0};", "", "SELECT 5 AS z FROM dbo.{1} CROSS JOIN (SELECT 1) AS d", "")]
    public void Whether_a_module_is_surely_refused_is_the_same_whichever_is_asked_about_first(string first, string second, string third, string query, string warned)
    {
        foreach (var names in new string[][] { ["a", "b", "c"], ["a", "c", "b"], ["b", "a", "c"], ["b", "c", "a"], ["c", "a", "b"], ["c", "b", "a"] })
        {
            string Named(string text) => string.Format(System.Globalization.CultureInfo.InvariantCulture, text, names[0], names[1], names[2]);
            var definitions = new[] { first, second, third }.Where(d => d.Length > 0).Select(Named).ToList();
            foreach (var text in new[] { definitions, [.. definitions.AsEnumerable().Reverse()] })
            {
                var (outcome, _) = InKind("procedure", "", Named(query), "Latin1_General_100_CI_AS", 170, string.Join("\nGO\n", text));
                Assert.Equal(warned.Length == 0 ? [] : [Named(warned)], Refusals(outcome).Select(w => w.Message[..w.Message.IndexOf(':', StringComparison.Ordinal)]));
            }
        }
    }
}

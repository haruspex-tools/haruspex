using Haruspex.Cli;
using Haruspex.Tests.Sources;
namespace Haruspex.Tests.Inference;

// A module that names a view or function SQL Server doesn't create, or not surely before it: the server then may defer the statement
// that names it, so nothing says that the module is refused (observed: RefusedObjectObservationTests.Reads).
public partial class RefusedObjectTests
{
    /// <summary>Each view or function the server doesn't create, the level it is so at, a query that reads it, and the error warned of, if any.</summary>
    public static TheoryData<string, int, string, string?> NotCreated { get; } = new()
    {
        { "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", 170, "SELECT 5 AS z FROM dbo.item WHERE dbo.f() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)", "264" },
        { "CREATE FUNCTION dbo.f() RETURNS @r TABLE (k int NULL) AS BEGIN UPDATE @r SET k = 1, k = 2; RETURN; END;", 170, "SELECT 5 AS z FROM dbo.f() AS m CROSS JOIN (SELECT 1) AS d", "264" },
        { "CREATE VIEW dbo.f AS SELECT 5 AS k WHERE REGEXP_LIKE(N'a', N'a');", 160, "SELECT 5 AS z FROM dbo.f CROSS JOIN (SELECT 1) AS d", "195" },
        { "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT s.value AS k FROM STRING_SPLIT(N'a', N',') AS s;", 120, "SELECT 5 AS z FROM dbo.f() AS i CROSS JOIN (SELECT 1) AS d", "208" },
        { "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = 5; RETURN 1; END;", 170, "SELECT 5 AS z FROM dbo.item WHERE dbo.f() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)", "422" },
        { "CREATE VIEW dbo.f AS SELECT id AS k FROM dbo.item FOR BROWSE;", 170, "SELECT 5 AS z FROM dbo.f CROSS JOIN (SELECT 1) AS d", "176" },
        { "CREATE VIEW dbo.f AS SELECT (SELECT 1 AS a FOR XML AUTO) AS k;", 170, "SELECT 5 AS z FROM dbo.f CROSS JOIN (SELECT 1) AS d", "6800" },
        { "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT (SELECT 1 AS a, 2 AS [a.b] FOR JSON PATH) AS k;", 170, "SELECT 5 AS z FROM dbo.f() AS i CROSS JOIN (SELECT 1) AS d", "13601" },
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
    // The module's own document waits too, but what its text alone decides doesn't.
    [InlineData("SELECT (SELECT 1 AS a FOR XML AUTO) AS z FROM dbo.f", 6800, false)]
    [InlineData("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z FROM dbo.f", 13601, false)]
    [InlineData("SELECT 5 AS z FROM dbo.f; WITH c AS (SELECT 1 AS x) SELECT 5 AS z", 422, true)]
    [InlineData("SELECT 5 AS z FROM dbo.f CROSS JOIN (SELECT 1 AS a FOR BROWSE) AS d", 176, true)]
    public void A_procedure_s_own_refusal_over_a_view_that_is_not_created_is_sure_only_where_the_text_decides_it(string query, int error, bool sure)
    {
        var (outcome, reader) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, "CREATE VIEW dbo.f AS SELECT (SELECT 1 AS a FOR JSON AUTO) AS k;");

        Assert.Equal(sure ? ["dbo.f", "dbo.p1"] : ["dbo.f"], Refusals(outcome).Select(w => w.Message[..w.Message.IndexOf(':', StringComparison.Ordinal)]).Order());
        Assert.Contains($"(error {error})", Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS SELECT id AS k FROM dbo.item;\nGO\nCREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT k FROM dbo.v;", "SELECT 5 AS z FROM dbo.f() AS i CROSS JOIN (SELECT 1) AS d")]
    public void A_refused_procedure_that_reads_what_the_server_creates_is_warned_of(string definitions, string query)
    {
        var (outcome, _) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, definitions);

        Assert.StartsWith("dbo.p1: ", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    // The server creates each, but what a function's statements may not do isn't looked at (decision 0260).
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.item); END;", "SELECT 5 AS z FROM dbo.item WHERE dbo.f() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @r TABLE (k int NULL) AS BEGIN RETURN; END;", "SELECT 5 AS z FROM dbo.f() AS i CROSS JOIN (SELECT 1) AS d")]
    public void A_refused_procedure_that_reads_a_function_with_a_body_is_not_warned_of(string definitions, string query)
    {
        var (outcome, reader) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, definitions);

        Assert.Empty(Refusals(outcome));
        Assert.Contains("(error 8155), but it also names something that may not exist", Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader).Detail, StringComparison.Ordinal);
    }

    [Theory]
    // Each in a file of its own, since which of two files runs first isn't known. A chain read by a procedure: its last view is over a missing table, refused itself, or created.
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
                var (outcome, _) = InKind("procedure", "", Named(query), "Latin1_General_100_CI_AS", 170, files: text);
                Assert.Equal(warned.Length == 0 ? [] : [Named(warned)], Refusals(outcome).Select(w => w.Message[..w.Message.IndexOf(':', StringComparison.Ordinal)]));
            }
        }
    }

    [Theory]
    // A table whose computed column, CHECK or DEFAULT names what the server doesn't create, or holds an operator it refuses, isn't created, so
    // the procedure over it is. A scalar function is never sure to be created, so a table that calls one isn't either (decision 0260).
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", "id int NOT NULL, x AS dbo.f(1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, x AS dbo.f(1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", "id int NOT NULL, x int NULL DEFAULT dbo.f(1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, x int NULL DEFAULT dbo.f(1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", "id int NOT NULL, CHECK (dbo.f(1) = 1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, CHECK (dbo.f(1) = 1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", "id int NOT NULL CHECK (dbo.f(id) = 1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL CHECK (dbo.f(id) = 1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, x int NULL DEFAULT NEXT VALUE FOR dbo.nowhere", false)]
    [InlineData("CREATE SEQUENCE dbo.numbers AS int START WITH 1;", "id int NOT NULL, x int NULL DEFAULT NEXT VALUE FOR dbo.numbers", true)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, x datetime NULL DEFAULT GETDATE(), y AS (id + 1), CHECK (id > 0), z varchar(5) NULL CHECK (LEN(z) > 1 AND z LIKE 'a%')", true)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, d float NULL, x AS (d & 1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, x int NULL CHECK (x & 1.5 = 1)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, x int NULL DEFAULT ('a' & 'b')", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, d date NULL, CHECK (d > id)", false)]
    [InlineData("CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a; END;", "id int NOT NULL, d float NULL, x AS (d / 1), y int NULL DEFAULT (3 & 1), CHECK (id & 1 = 1 OR 1 << 2 * id > 0)", true)]
    public void A_procedure_over_a_table_is_warned_of_only_where_what_the_table_names_is_created(string definition, string columns, bool warned)
    {
        foreach (var definitions in new string[][] { [definition, $"CREATE TABLE dbo.t ({columns});"], [$"CREATE TABLE dbo.t ({columns});", definition] })
        {
            var (outcome, reader) = InKind("procedure", "", "SELECT 5 AS z FROM dbo.t AS q CROSS JOIN (SELECT 1) AS d", "Latin1_General_100_CI_AS", 170, files: definitions);

            Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void A_function_over_a_table_whose_check_calls_it_is_not_warned_of()
    {
        // The function is created first, over a table that isn't there yet, whose statement then waits until it runs.
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, "CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.t CROSS JOIN (SELECT 1) AS d); END;\nGO\nCREATE TABLE dbo.t (id int NOT NULL, CHECK (dbo.f(1) = 1));");

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.t (id int NOT NULL, x AS dbo.f());", false)]
    [InlineData("CREATE TABLE dbo.t (id int NOT NULL, x AS (id + 1));", true)]
    public void A_trigger_is_warned_of_only_where_the_server_creates_its_table(string table, bool warned)
    {
        // Observed: A_trigger_is_refused_for_its_table_before_its_body.
        var (outcome, _) = InKind(
            "procedure",
            "",
            "SELECT 1 AS one",
            "Latin1_General_100_CI_AS",
            170,
            $"{RefusedFunction}\nGO\n{table}\nGO\nCREATE TRIGGER dbo.g ON dbo.t AFTER INSERT AS SELECT i.id FROM inserted AS i CROSS JOIN (SELECT 1) AS d;");

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith("dbo.g: ", StringComparison.Ordinal)));
    }

    [Theory]
    // A constraint written in the CREATE TABLE refuses the table; a DEFAULT added after it leaves the table there.
    [InlineData("default", true, "dbo.f()", false)]
    [InlineData("default", false, "dbo.f()", true)]
    [InlineData("default", true, "1 + 1", true)]
    // A DEFAULT its column, an int, can't take (257).
    [InlineData("default", true, "getdate()", false)]
    [InlineData("default", false, "getdate()", true)]
    [InlineData("check", true, "dbo.f() = 1", false)]
    [InlineData("check", true, "id > 0", true)]
    public void A_procedure_over_a_package_s_table_is_warned_of_only_where_what_the_table_names_is_created(string constraint, bool inline, string expression, bool warned)
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "a.dacpac");
        var body = RefusedFunction[RefusedFunction.IndexOf("BEGIN", StringComparison.Ordinal)..];
        var table = TestPackage.Table("dbo", "t", "id int");
        if (inline)
            table = table[..^"</Element>".Length] + "<AttachedAnnotation Disambiguator=\"1\" /></Element>";
        TestPackage.Write(
            path,
            TestPackage.ScalarFunction("dbo", "f", body) + table
                + (constraint == "default" ? TestPackage.Default("dbo", "t", "id", expression, inline) : TestPackage.Check("dbo", "t", expression))
                + TestPackage.Procedure("dbo", "p", "SELECT 5 AS z FROM dbo.t AS q CROSS JOIN (SELECT 1) AS d;"));
        var project = SqlProject.LoadPackage(path, []);
        Assert.Empty(project.Diagnostics);

        Assert.Equal(warned, Refusals(project.Infer(project.Procedures)).Any(w => w.Message.StartsWith("dbo.p: ", StringComparison.Ordinal)));
    }

    private const string RefusedFunction = "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;";
}

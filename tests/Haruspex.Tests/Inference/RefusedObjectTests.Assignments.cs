using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A module that sets a variable beside a column it can't hold (425, 426, 4187, 549), sets a column twice (264) or sets a variable
// beside a column in a MERGE (10723) never exists: what reads it is unknown, in every kind that can hold such a write, and the
// module is warned of where the refusal is sure, in its place in the server's order (observed:
// RefusedObjectObservationTests.Assignments). Why: docs/decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md.
public partial class RefusedObjectTests
{
    /// <summary>Every kind that can write a table variable, and a query file.</summary>
    private static readonly string[] WritingKinds = ["multi", "scalar", "procedure", "trigger", "file"];

    /// <summary>Each refused body over a table variable, why SQL Server refuses it and what creates it.</summary>
    private static readonly (string Body, string Why, string Remedy)[] RefusedBodies =
    [
        ("DECLARE @t TABLE (n int NOT NULL); DECLARE @v decimal(5,2); UPDATE @t SET @v = n += 1", "@v = n += 1 sets @v (decimal(5,2)) with the column n (int), of another type, which SQL Server refuses (error 425)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (s nvarchar(10) NULL); DECLARE @v nvarchar(5); UPDATE @t SET @v = s = s", "@v = s = s sets @v (nvarchar(5)) with the column s (nvarchar(10)), shorter than the column, which SQL Server refuses (error 426)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (d decimal(9,2) NULL); DECLARE @v decimal(5,2); UPDATE @t SET @v = d = d", "@v = d = d sets @v (decimal(5,2)) with the column d (decimal(9,2)), which can't hold every value of the column's type, which SQL Server refuses (error 4187)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (s nvarchar(5) COLLATE Latin1_General_100_CS_AS NULL); DECLARE @v nvarchar(5); UPDATE @t SET @v = s = s", "@v = s = s sets @v (nvarchar(5)) with the column s (nvarchar(5)), whose collation, Latin1_General_100_CS_AS, is not the variable's, the database's Latin1_General_100_CI_AS, which SQL Server refuses (error 549)", "set the variable in a statement of its own"),
        ("DECLARE @t TABLE (c nvarchar(max) NULL); DECLARE @v json; UPDATE @t SET @v = c = NULL", "@v = c = NULL sets @v (json) with the column c (nvarchar(max)), of another type, which SQL Server refuses (error 425)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (c json NULL); DECLARE @v vector(3); UPDATE @t SET @v = c = NULL", "@v = c = NULL sets @v (vector(3)) with the column c (json), of another type, which SQL Server refuses (error 425)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (c vector(4) NULL); DECLARE @v vector(3); UPDATE @t SET @v = c = NULL", "@v = c = NULL sets @v (vector(3)) with the column c (vector(4)), of another number of dimensions, which SQL Server refuses (error 42204)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (c geometry NULL); DECLARE @v geography; UPDATE @t SET @v = c = NULL", "@v = c = NULL sets @v (geography) with the column c (geometry), of another type, which SQL Server refuses (error 425)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (c int NULL); DECLARE @v sql_variant; UPDATE @t SET @v = c = NULL", "@v = c = NULL sets @v (sql_variant) with the column c (int), of another type, which SQL Server refuses (error 425)", "declare the variable with the column's type"),
        ("DECLARE @t TABLE (n int NULL); UPDATE @t SET n = 1, n = 2", "n = 1 and n = 2 both set the column n, which SQL Server refuses (error 264)", "set each column once"),
        ("DECLARE @t TABLE (k int NULL, n int NULL); DECLARE @v int; MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET @v = n = 1;", "@v = n = 1 sets a variable with a column in a MERGE, which SQL Server refuses (error 10723)", "set the variable in a statement of its own"),
    ];

    /// <summary>Each refused body in each kind.</summary>
    public static TheoryData<string, string, string, string> RefusedBodyInEachKind { get; } = BodiesCrossed();

    [Theory]
    [MemberData(nameof(RefusedBodyInEachKind))]
    public void A_module_whose_write_sql_server_refuses_at_create_is_unknown_and_warned_of(string kind, string body, string why, string remedy)
    {
        var (outcome, reader) = BodyIn(kind, body);
        var doc = outcome.Expected();
        var (name, noun) = Named(kind);

        if (kind == "trigger")
        {
            // Its body returns nothing, so the write's results stay as they are, whether or not the trigger exists (decision 0225).
            Assert.DoesNotContain(doc.Unknowns, u => u.Object == reader);
        }
        else
        {
            Assert.Contains(doc.Unknowns, u => u.Object == reader && u.Detail == $"{name}: {why}, so the {noun}; {remedy}.");
            if (kind is "procedure" or "file")
                Assert.Null(Object(doc, reader).Results);
        }

        if (kind == "file")
        {
            Assert.Empty(Refusals(outcome));
            return;
        }

        Assert.Equal($"{name}: {why}, so the {noun}; {remedy}.", Assert.Single(Refusals(outcome)).Message);
    }

    [Theory]
    [MemberData(nameof(WritingKindsData))]
    public void A_module_whose_writes_sql_server_accepts_is_typed_and_not_warned_of(string kind)
    {
        foreach (var body in new[] { "DECLARE @t TABLE (n int NOT NULL); DECLARE @v int; UPDATE @t SET @v = n += 1", "DECLARE @t TABLE (n int NULL); UPDATE @t SET n = 1", "DECLARE @t TABLE (c vector(3) NULL); DECLARE @v vector(3); UPDATE @t SET @v = c = NULL", "DECLARE @t TABLE (c json NULL); DECLARE @v json; UPDATE @t SET @v = c = NULL", "DECLARE @t TABLE (c geometry NULL); DECLARE @v geometry; UPDATE @t SET @v = c = NULL" })
        {
            var (outcome, reader) = BodyIn(kind, body);

            Assert.Empty(Refusals(outcome));
            Assert.All(outcome.Expected().Unknowns.Where(u => u.Object == reader), u => Assert.DoesNotContain("refuse", u.Detail, StringComparison.Ordinal));
        }
    }

    /// <summary>Each kind that can write a table variable, and a query file.</summary>
    public static TheoryData<string> WritingKindsData { get; } = [.. WritingKinds];

    [Theory]
    // The server's order (observed: Where_an_assignment_and_a_derived_table_are_refused_the_server_reports_one_first).
    [InlineData("DECLARE @v decimal(5,2); UPDATE i SET @v = qty += 1 FROM dbo.item AS i CROSS JOIN (SELECT 1) AS d", 8155)]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1 WHERE EXISTS (SELECT * FROM (SELECT 1) AS d)", 8155)]
    [InlineData("UPDATE dbo.item SET qty = (SELECT COUNT(*) FROM (SELECT 1) AS d), qty = 2", 8155)]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1; SELECT 5 AS z FROM (SELECT 1) AS d", 425)]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d; DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1", 8155)]
    [InlineData("DECLARE @v int; MERGE dbo.item AS t USING (SELECT 1) AS s ON t.id = 1 WHEN MATCHED THEN UPDATE SET @v = qty = 1;", 10723)]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d; DECLARE @v int; MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET @v = qty = 1;", 10723)]
    [InlineData("MERGE dbo.item AS t USING (SELECT 1) AS s ON t.id = 1 WHEN MATCHED THEN UPDATE SET qty = 1, qty = 2;", 8155)]
    [InlineData("MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET qty = (SELECT COUNT(*) FROM (SELECT 1) AS d), qty = 2;", 264)]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1, qty = 2", 425)]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET qty = 2, @v = qty += 1", 425)]
    public void Where_a_write_and_a_derived_table_are_refused_the_warning_names_the_one_sql_server_reports(string body, int error)
    {
        var (outcome, reader) = BodyIn("procedure", body);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
        Assert.Null(Object(outcome.Expected(), reader).Results);
    }

    [Theory]
    // A missing table the UPDATE reads defers it: the procedure is created, and fails when it reaches the statement (observed:
    // An_assignment_after_a_missing_table_is_refused_for_that_or_fails_when_it_runs).
    [InlineData("DECLARE @v decimal(5,2); UPDATE i SET @v = qty += 1 FROM dbo.item AS i JOIN dbo.nowhere AS n ON n.id = i.id")]
    [InlineData("UPDATE i SET qty = 1, qty = 2 FROM dbo.item AS i JOIN dbo.nowhere AS n ON n.id = i.id")]
    [InlineData("DECLARE @v decimal(5,2); UPDATE dbo.item SET @v = qty += 1 WHERE EXISTS (SELECT 1 FROM dbo.nowhere)")]
    public void A_procedure_whose_refused_write_reads_a_missing_table_is_unknown_and_not_warned_of(string body)
    {
        var (outcome, reader) = BodyIn("procedure", body);

        Assert.Empty(Refusals(outcome));
        Assert.Matches(
            @"^dbo\.p1: .*, but it also names something that may not exist when it is created, so SQL Server either refuses to create the procedure or creates it and fails when it reaches the statement at defined\.sql:1:\d+; .*\.$",
            Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader && u.Path == "results").Detail);
    }

    /// <summary>Each refused write of a statement that calls no function; the server gives each error at CREATE whether or not a function another statement calls is there (observed: <c>A_refused_assignment_is_refused_whether_or_not_a_function_another_statement_calls_is_there</c>).</summary>
    public static TheoryData<string, int> BesideAFunction { get; } = new()
    {
        { "UPDATE @t SET a = 1, a = 2", 264 },
        { "INSERT INTO @t (a, a) VALUES (1, 2)", 264 },
        { "DELETE dbo.item OUTPUT deleted.id, 1 INTO @t (a, a)", 264 },
        { "MERGE @t AS t USING (SELECT 1 AS k) AS s ON s.k = t.a WHEN MATCHED THEN UPDATE SET a = 1, a = 2;", 264 },
        { "UPDATE @t SET @i = a = 5", 425 },
        { "UPDATE @t SET @s = c = NULL", 426 },
        { "UPDATE @t SET @d = n = NULL", 4187 },
        { "UPDATE @t SET @o = b = NULL", 549 },
        { "UPDATE @t SET @w = v = NULL", 42204 },
        { "UPDATE dbo.item SET @i = qty = 5", 425 },
    };

    private const string WrittenTo = "DECLARE @i tinyint, @s varchar(5), @d decimal(5,2), @o varchar(10), @w vector(4), @r int; DECLARE @t TABLE (a int, c varchar(10), n decimal(9,2), v vector(3), b varchar(10) COLLATE Latin1_General_BIN2); ";

    [Theory]
    [MemberData(nameof(BesideAFunction))]
    public void A_refused_write_is_warned_of_though_another_statement_calls_a_function_that_may_not_be_there(string write, int error)
    {
        var ended = write.TrimEnd(';');
        foreach (var body in new[]
        {
            $"{ended}; WITH e AS (SELECT dbo.gone(1) AS z) SELECT z FROM e",
            $"{ended}; MERGE dbo.item AS t USING (SELECT dbo.gone(1) AS k) AS s ON s.k = t.id WHEN MATCHED THEN DELETE;",
            $"WITH e AS (SELECT 1 AS z) SELECT z, dbo.gone(1) AS y FROM e; {write}",
            $"SELECT dbo.gone(1) AS y; {write}",
            $"{write}; SELECT dbo.gone(1) AS y", $"IF dbo.gone(1) = 1 {write}", $"SET @r = dbo.gone(1); {write}",
        })
        {
            var (outcome, reader) = BodyIn("procedure", WrittenTo + body);
            Assert.Contains($"(error {error}), so the procedure cannot be created", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
            Assert.Null(Object(outcome.Expected(), reader).Results);
        }
    }

    [Theory]
    // The statement waits for the function, or the table variable's own declaration is refused for it (4105), or the module names something else that may be missing.
    [InlineData("UPDATE @t SET a = dbo.gone(1), a = 2")]
    [InlineData("UPDATE @t SET a = 1, a = 2 WHERE a = dbo.gone(1)")]
    [InlineData("DECLARE @u TABLE (a int DEFAULT dbo.gone(1)); UPDATE @u SET a = 1, a = 2")]
    [InlineData("SELECT y FROM dbo.gone(1); UPDATE @t SET a = 1, a = 2")]
    [InlineData("SELECT dbo.gone(1) AS y FROM dbo.nowhere; UPDATE @t SET a = 1, a = 2")]
    // A call in a CTE or a MERGE before the write may be refused for its arguments, and then for that alone.
    [InlineData("WITH e AS (SELECT dbo.gone(1) AS z) SELECT z FROM e; UPDATE @t SET a = 1, a = 2")]
    [InlineData("WITH e AS (SELECT dbo.gone(1) AS z) DELETE dbo.item FROM e; UPDATE @t SET @i = a = 5")]
    [InlineData("MERGE dbo.item AS t USING (SELECT dbo.gone(1) AS k) AS s ON s.k = t.id WHEN MATCHED THEN DELETE; UPDATE @t SET a = 1, a = 2")]
    [InlineData("MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON s.k = t.id WHEN MATCHED THEN UPDATE SET qty = dbo.gone(1); UPDATE dbo.item SET @i = qty = 5")]
    public void A_refused_write_is_not_warned_of_where_the_function_or_another_name_may_come_first(string body)
    {
        var (outcome, reader) = BodyIn("procedure", WrittenTo + body);

        Assert.Empty(Refusals(outcome));
        Assert.Null(Object(outcome.Expected(), reader).Results);
    }

    [Fact]
    public void A_merge_that_sets_a_variable_beside_a_temporary_table_s_column_is_warned_of()
    {
        // 10723 is refused at CREATE whatever the MERGE writes (observed:
        // A_variable_set_beside_a_permanent_table_s_column_it_can_not_hold_is_refused_at_create).
        var (outcome, _) = BodyIn("procedure", "CREATE TABLE #m (k int NULL, n int NULL); DECLARE @v int; MERGE #m AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET @v = n = 1;");

        Assert.Equal(
            "dbo.p1: @v = n = 1 sets a variable with a column in a MERGE, which SQL Server refuses (error 10723), so the procedure cannot be created; set the variable in a statement of its own.",
            Assert.Single(Refusals(outcome)).Message);
    }

    [Fact]
    public void A_procedure_setting_two_columns_that_may_be_one_is_unknown_and_not_warned_of()
    {
        var (outcome, reader) = BodyIn("procedure", "DECLARE @t TABLE (r\u00e9sum\u00e9 int NULL, resume int NULL); UPDATE @t SET r\u00e9sum\u00e9 = 1, resume = 2", collation: null);

        Assert.Empty(Refusals(outcome));
        Assert.Contains("may set one column", Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader && u.Path == "results").Detail, StringComparison.Ordinal);
    }

    private static TheoryData<string, string, string, string> BodiesCrossed()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var kind in WritingKinds)
        {
            foreach (var (body, why, remedy) in RefusedBodies)
                data.Add(kind, body, why, remedy);
        }

        return data;
    }

    /// <summary>
    /// Inference of <paramref name="body"/> as a module of <paramref name="kind"/> (or a query file), over the standard tables, with
    /// the id of what reads it, as <see cref="InKind"/> gives it.
    /// </summary>
    private static (Outcome<IrDocument> Outcome, string Reader) BodyIn(string kind, string body, string? collation = "Latin1_General_100_CI_AS", int? level = null, string? more = null)
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        if (more is not null)
            dir.File("more.sql", more);
        var definition = kind switch
        {
            // It writes its RETURNS table by its column list, as nearly every one does, which names only what it declares.
            "multi" => ($"CREATE FUNCTION dbo.m() RETURNS @r TABLE (z int NOT NULL) AS BEGIN {body}; INSERT INTO @r (z) VALUES (5); RETURN; END;", "SELECT * FROM dbo.m();"),
            "scalar" => ($"CREATE FUNCTION dbo.m() RETURNS int AS BEGIN {body}; RETURN 1; END;", "SELECT dbo.m() AS v;"),
            "trigger" => ($"CREATE TRIGGER dbo.m ON dbo.audit AFTER INSERT AS {body};", "INSERT INTO dbo.audit (id) VALUES (1); SELECT 1 AS done;"),
            _ => ("", "SELECT 1 AS one;"),
        };
        if (kind == "procedure")
        {
            dir.File("defined.sql", $"CREATE PROCEDURE dbo.p1 AS {body};");
        }
        else if (kind != "file")
        {
            dir.File("defined.sql", definition.Item1);
            dir.File("p1.sql", $"CREATE PROCEDURE dbo.p1 AS {definition.Item2}");
        }

        List<QueryFile> queries = kind == "file" ? [QueryFileReader.Parse(SourceLines.WithLineFeeds($"{body};"), "queries/q.sql").Expected()] : [];
        var project = SqlProject.Load(dir.Path, collation, compatibilityLevel: level, queries: queries);
        Assert.True(project.Diagnostics.Count == 0, string.Join("\n", project.Diagnostics));
        var selected = kind == "file" ? [] : project.Select([ObjectPattern.Parse("dbo.p*")]).Procedures;
        var outcome = (queries.Count > 0 ? project.WithQueries(dir.Path, queries) : project).Infer(selected, HaruspexConfig.None("."));
        return (outcome, kind == "file" ? "queries/q.sql" : "dbo.p1");
    }
}

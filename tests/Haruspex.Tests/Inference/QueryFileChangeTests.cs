using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A query file of the application may run at any time, before or after any procedure, so what it may change counts as a
/// deployment script's does: read with the project, before its model is settled (WeakeningStatements.ReadQuery).
/// </summary>
public class QueryFileChangeTests
{
    /// <summary>A check of 1 to 9 on <c>loft.box.n</c>, and the view <c>loft.ant</c> that hides <c>dbo.ant</c> from <c>loft</c>'s procedures.</summary>
    private const string Database = """
        CREATE SCHEMA loft;
        GO
        CREATE TABLE loft.box (n int NOT NULL CONSTRAINT ck_box_n CHECK (n BETWEEN 1 AND 9));
        GO
        CREATE TABLE dbo.ant (v int NULL);
        GO
        CREATE VIEW loft.ant AS SELECT CAST(1 AS int) AS v;
        GO
        CREATE PROCEDURE loft.box_n AS SELECT n FROM loft.box;
        GO
        CREATE PROCEDURE loft.ant_v AS SELECT v FROM ant;
        GO
        CREATE PROCEDURE loft.fire AS INSERT INTO loft.box (n) VALUES (3);
        """;

    /// <summary>Every procedure of <see cref="Database"/> and the query file <c>sql/load.sql</c>, holding <paramref name="query"/>.</summary>
    private static IrDocument Infer(string query, string database = Database)
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", database);
        dir.File("sql/load.sql", query);
        return InferQuery.Module(dir.Path, Path.Combine(dir.Path, "db"), "sql", withProcedures: true);
    }

    private static IrScalar Field(IrDocument doc, string procedure, string field) =>
        (IrScalar)doc.Types.Values.Single(t => t.Identity is { Path: "results[0][]" } identity && identity.Object == procedure).Fields.Single(f => f.Name == field).Type;

    [Theory]
    [InlineData("ALTER TABLE loft.box NOCHECK CONSTRAINT ck_box_n;\nINSERT loft.box VALUES (42);")]
    [InlineData("ALTER TABLE box NOCHECK CONSTRAINT ALL;")]
    [InlineData("BULK INSERT loft.box FROM '/tmp/box.csv';")]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';")]
    [InlineData("EXEC ('ALTER TABLE loft.box NOCHECK CONSTRAINT ALL');")]
    [InlineData("INSERT loft.box WITH (IGNORE_CONSTRAINTS) (n) SELECT n FROM OPENROWSET(BULK '/tmp/box.csv', FORMATFILE = '/tmp/box.fmt') AS f;")]
    public void A_query_file_s_disable_or_bulk_load_leaves_a_procedure_no_check_bounds(string query)
    {
        // It writes rows no check has seen, and the procedure may run after it. A table without a schema is the caller's, any.
        var doc = Infer(query);

        Assert.NotEqual(IrFactSourceKind.Check, Field(doc, "loft.box_n", "n").Facets?.Max?.From.Kind);
    }

    [Fact]
    public void A_query_file_that_checks_again_after_its_disable_leaves_the_bounds()
    {
        // Within the one batch the check is validated after the disable, as in a script of the database.
        var doc = Infer("ALTER TABLE loft.box NOCHECK CONSTRAINT ck_box_n;\nALTER TABLE loft.box WITH CHECK CHECK CONSTRAINT ck_box_n;");

        Assert.Equal(IrFactSourceKind.Check, Field(doc, "loft.box_n", "n").Facets?.Max?.From.Kind);
    }

    [Fact]
    public void A_query_file_without_a_disable_leaves_the_bounds()
    {
        var doc = Infer("SELECT n FROM loft.box;");

        Assert.Equal(IrFactSourceKind.Check, Field(doc, "loft.box_n", "n").Facets?.Max?.From.Kind);
    }

    [Theory]
    [InlineData("DROP VIEW loft.ant;", "DROP VIEW")]
    [InlineData("DROP VIEW ant;", "DROP VIEW")]
    [InlineData("EXEC sp_rename 'loft.ant', 'ant_old';", "sp_rename")]
    public void A_name_a_query_file_may_take_away_is_unknown_to_a_procedure(string query, string statement)
    {
        // Observed of a body: A_name_a_body_takes_away_is_read_from_dbo_afterwards. A query file is a batch the application runs.
        var doc = Infer(query);

        var unknown = Assert.Single(doc.Unknowns, u => u.Object == "loft.ant_v" && u.Path == "results[0][].v");
        Assert.Contains($"the {statement} at sql/load.sql:1:", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Literal_dynamic_sql_in_a_query_file_counts()
    {
        var doc = Infer("EXEC sp_executesql N'ALTER TABLE box NOCHECK CONSTRAINT ALL';");

        Assert.NotEqual(IrFactSourceKind.Check, Field(doc, "loft.box_n", "n").Facets?.Max?.From.Kind);
    }

    [Theory]
    [InlineData("EXEC (N'CREATE TRIGGER loft.box_says ON loft.box AFTER INSERT AS SELECT 1 AS said;');")]
    [InlineData("EXEC (N'CREATE TRIGGER box_says ON box AFTER INSERT AS SELECT 1 AS said;');")]
    public void A_trigger_a_query_file_may_create_counts(string query)
    {
        // It may be there when the procedure runs, and it returns a result set (decision 0216 counts what can be seen). A query file
        // that begins with the definition itself is refused (HAR1027), so it is made through an EXEC.
        var doc = Infer(query);

        Assert.Contains(doc.Unknowns, u => u.Object == "loft.fire" && u.Reason == IrUnknownReason.TriggerResults);
    }

    [Theory]
    [InlineData("EXEC (N'CREATE OR ALTER PROCEDURE loft.box_n AS SELECT ''x'' AS n;');")]
    [InlineData("EXEC (N'CREATE OR ALTER PROCEDURE box_n AS SELECT ''x'' AS n;');")]
    [InlineData("DROP PROCEDURE loft.box_n;")]
    public void A_procedure_a_query_file_may_change_is_not_typed_from_its_definition(string query)
    {
        var doc = Infer(query);

        Assert.Contains(doc.Unknowns, u => u.Object == "loft.box_n" && u.Reason == IrUnknownReason.Redefined);
    }
}

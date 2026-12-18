using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// A write to a table whose trigger in the project SQL Server refuses to create (its WITH names a CTE twice, error 239). That
// trigger is never created as written, so the write doesn't fire it (observed:
// A_write_to_a_table_whose_trigger_was_refused_fires_no_trigger). What its body would do is still left unknown, as before, since a
// trigger rewritten so that it is created may do it: the reasons say which trigger can't be created, and why. Only a refusal
// that is sure says the trigger never exists: one whose body reads a name the project lacks may be created, and fail when it
// runs. A trigger the collation only may refuse may exist, so its reasons say it may fire.
public partial class DmlTests
{
    private const string AuditTables = """
        CREATE TABLE dbo.audit (id int NOT NULL);
        GO
        """;

    private const string RefusedTrigger = "SQL Server refuses to create the project's trigger dbo.t on dbo.audit (trigger.sql:1:1): its WITH names the CTE a twice, which SQL Server refuses (error 239).";

    [Fact]
    public void A_write_whose_trigger_sql_server_refuses_to_create_says_so_where_its_body_returns_results()
    {
        // The reason used to say the write fires the trigger, which can never exist.
        var doc = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "dbo.p",
            ("tables.sql", AuditTables),
            ("trigger.sql", "CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS\nWITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nINSERT INTO dbo.audit (id) VALUES (1);\nSELECT 1 AS done;"));

        var unknown = Assert.Single(doc.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
        Assert.Equal(
            $"The write at p.sql:2:1 writes dbo.audit, but {RefusedTrigger} As written, that trigger never exists, so the write doesn't fire it; the results are left unknown because its body returns a result set at trigger.sql:2:1, which it may still do once it is rewritten so that SQL Server creates it.",
            unknown.Detail);
    }

    [Fact]
    public void A_temporary_table_a_trigger_sql_server_refuses_to_create_may_change_says_so()
    {
        // The body changes #t, a name the project doesn't define, so the refusal is not sure (Binder.Refusal): the server refuses
        // this one (a temporary table in another statement than the WITH's, as observed for a procedure), but the reason says only
        // what holds either way.
        var doc = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "dbo.p",
            ("tables.sql", AuditTables),
            ("trigger.sql", "CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS\nDECLARE @x int;\nWITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT @x = v FROM a;\nUPDATE #t SET n = @x;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nCREATE TABLE #t (id int NOT NULL, n int NOT NULL);\nINSERT INTO dbo.audit (id) VALUES (1);\nSELECT t.n FROM #t AS t;"));

        Assert.Equal(
            $"#t is left unknown after the statement at p.sql:3:1: {MayBeRefused} As written, either that trigger never exists, or the statement fires it and it may fail; but its body may change #t, which it may still do once it is rewritten so that it runs.",
            Assert.Single(doc.Unknowns, u => u.Object == "dbo.p").Detail);
    }

    [Fact]
    public void A_rollback_in_a_trigger_sql_server_refuses_to_create_says_so()
    {
        var doc = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "dbo.p",
            ("tables.sql", AuditTables),
            ("trigger.sql", "CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS\nDECLARE @x int;\nWITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT @x = v FROM a;\nROLLBACK;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nCREATE TABLE #t (id int NOT NULL, n int NOT NULL);\nINSERT INTO #t VALUES (1, 2);\nBEGIN TRY\nINSERT INTO dbo.audit (id) VALUES (1);\nEND TRY\nBEGIN CATCH\nEND CATCH;\nSELECT t.n FROM #t AS t;"));

        Assert.Equal(
            $"The statement at p.sql:5:1 may undo what the procedure did to it: {RefusedTrigger} As written, that trigger never exists, so the statement doesn't fire it; but its body runs the ROLLBACK at trigger.sql:4:1, which it may still do once it is rewritten so that SQL Server creates it.",
            Assert.Single(doc.Unknowns, u => u.Object == "dbo.p").Detail);
    }

    private const string MayBeRefused = "the project's trigger dbo.t on dbo.audit (trigger.sql:1:1) is either refused by SQL Server or fails when it reaches its WITH: its WITH names the CTE a twice, which SQL Server refuses (error 239).";

    [Theory]
    // Its body reads a table the project lacks, or a temporary table, in the CTE: the server creates it, and it fails when it runs
    // (observed: A_module_over_a_missing_object_is_refused_for_that_or_created), so nothing says it never exists.
    [InlineData("SELECT v FROM dbo.nowhere")]
    [InlineData("SELECT v FROM #w")]
    public void A_write_whose_trigger_sql_server_may_create_over_a_missing_name_says_it_may_fire_and_fail(string read)
    {
        var doc = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "dbo.p",
            ("tables.sql", AuditTables),
            ("trigger.sql", $"CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS\nWITH a AS ({read}), a AS (SELECT 2 AS v) SELECT v FROM a;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nINSERT INTO dbo.audit (id) VALUES (1);\nSELECT 1 AS done;"));

        Assert.Equal(
            $"The write at p.sql:2:1 writes dbo.audit, but {MayBeRefused} As written, either that trigger never exists, or the write fires it and it may fail; the results are left unknown because its body returns a result set at trigger.sql:2:1, which it may still do once it is rewritten so that it runs.",
            Assert.Single(doc.Unknowns, u => u.Object == "dbo.p").Detail);
    }

    [Fact]
    public void A_temporary_table_and_a_rollback_of_a_trigger_sql_server_may_create_say_it_may_fire_and_fail()
    {
        var changes = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "dbo.p",
            ("tables.sql", AuditTables),
            ("trigger.sql", "CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS\nDECLARE @x int;\nWITH a AS (SELECT v FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT @x = v FROM a;\nUPDATE #t SET n = @x;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nCREATE TABLE #t (id int NOT NULL, n int NOT NULL);\nINSERT INTO dbo.audit (id) VALUES (1);\nSELECT t.n FROM #t AS t;"));
        var rollsBack = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "dbo.p",
            ("tables.sql", AuditTables),
            ("trigger.sql", "CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS\nDECLARE @x int;\nWITH a AS (SELECT v FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT @x = v FROM a;\nROLLBACK;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nCREATE TABLE #t (id int NOT NULL, n int NOT NULL);\nINSERT INTO #t VALUES (1, 2);\nBEGIN TRY\nINSERT INTO dbo.audit (id) VALUES (1);\nEND TRY\nBEGIN CATCH\nEND CATCH;\nSELECT t.n FROM #t AS t;"));

        Assert.Equal(
            $"#t is left unknown after the statement at p.sql:3:1: {MayBeRefused} As written, either that trigger never exists, or the statement fires it and it may fail; but its body may change #t, which it may still do once it is rewritten so that it runs.",
            Assert.Single(changes.Unknowns, u => u.Object == "dbo.p").Detail);
        Assert.Equal(
            $"The statement at p.sql:5:1 may undo what the procedure did to it: {MayBeRefused} As written, either that trigger never exists, or the statement fires it and it may fail; but its body runs the ROLLBACK at trigger.sql:4:1, which it may still do once it is rewritten so that it runs.",
            Assert.Single(rollsBack.Unknowns, u => u.Object == "dbo.p").Detail);
    }

    [Theory]
    [InlineData("SELECT v FROM a;", "The write at p.sql:3:1 fires the trigger dbo.t on dbo.audit (trigger.sql:1:1), which returns a result set at trigger.sql:3:1")]
    [InlineData("SELECT @x = v FROM a;\nUPDATE #t SET n = @x;", "#t may be changed by the trigger dbo.t, which the statement at p.sql:3:1 may fire.")]
    public void A_trigger_the_collation_only_may_refuse_may_fire(string body, string why)
    {
        // Under a collation neither the project nor the config file names, a and A may be two names, and the trigger created.
        var doc = InferProcedure.InferUnder(
            null,
            "dbo.p",
            ("tables.sql", AuditTables),
            ("trigger.sql", $"CREATE TRIGGER dbo.t ON dbo.audit AFTER INSERT AS\nDECLARE @x int;\nWITH a AS (SELECT 1 AS v), A AS (SELECT 2 AS v) {body}"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS\nCREATE TABLE #t (id int NOT NULL, n int NOT NULL);\nINSERT INTO dbo.audit (id) VALUES (1);\nSELECT t.n FROM #t AS t;"));

        Assert.Equal(why, Assert.Single(doc.Unknowns, u => u.Object == "dbo.p").Detail);
    }
}

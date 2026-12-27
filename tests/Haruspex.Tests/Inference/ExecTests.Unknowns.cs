using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

public partial class ExecTests
{
    [Theory]
    [InlineData("DECLARE @sql nvarchar(max) = N'SELECT 1 AS a'; EXEC (@sql);")]
    [InlineData("EXEC (N'SELECT 1 AS a');")]
    [InlineData("EXECUTE (N'SELECT ' + N'1 AS a');")]
    [InlineData("EXEC sp_executesql N'SELECT 1 AS a';")]
    [InlineData("EXEC sys.sp_executesql N'SELECT 1 AS a';")]
    [InlineData("DECLARE @rc int; EXEC @rc = dbo.sp_executesql N'SELECT 1 AS a';")]
    [InlineData("EXEC \uFF53\uFF50\uFF3F\uFF45\uFF58\uFF45\uFF43\uFF55\uFF54\uFF45\uFF53\uFF51\uFF4C N'SELECT 1 AS a';")] // In full-width letters, which most server collations take for the plain ones.
    public void Dynamic_sql_makes_the_results_unknown(string call)
    {
        var why = ResultsUnknown(Infer(("p", $"CREATE PROCEDURE dbo.p AS SELECT t.id FROM dbo.t AS t; {call}")));

        Assert.Equal(IrUnknownReason.DynamicSql, why.Reason);
        Assert.Contains("dynamic SQL", why.Detail, StringComparison.Ordinal);
        Assert.StartsWith("p.sql:1:", why.At, StringComparison.Ordinal);
    }

    /// <summary>No collation takes it for <c>sp_executesql</c>, which is as long and which no list of the server's folds can compare it with.</summary>
    [Fact]
    public void A_procedure_named_in_as_many_full_width_letters_as_sp_executesql_is_followed()
    {
        const string Saplings = "\uFF54\uFF41\uFF4C\uFF4C\uFF3F\uFF53\uFF41\uFF50\uFF4C\uFF49\uFF4E\uFF47\uFF53";

        var document = Infer("dbo.p", (Saplings, $"CREATE PROCEDURE dbo.{Saplings} AS SELECT 1 AS n;"), ("p", $"CREATE PROCEDURE dbo.p AS EXEC dbo.{Saplings};"));

        Assert.Empty(document.Unknowns);
        Assert.Equal("n", Assert.Single(IrNavigation.Fields(document, Assert.Single(document.Objects[0].Results!).Type)).Name);
    }

    [Fact]
    public void A_procedure_named_in_a_variable_is_unknown()
    {
        var why = ResultsUnknown(Infer(("p", "CREATE PROCEDURE dbo.p AS DECLARE @name sysname = N'dbo.q'; EXEC @name;")));

        Assert.Equal(IrUnknownReason.ProcedureVariable, why.Reason);
    }

    [Theory]
    [InlineData("EXEC sp_who;")]
    [InlineData("EXEC sys.sp_who;")]
    [InlineData("EXEC dbo.sp_help N'dbo.t';")]
    [InlineData("EXEC master.dbo.xp_fixeddrives;")]
    [InlineData("EXEC xp_fixeddrives;")]
    public void A_system_procedure_is_unknown(string call)
    {
        var why = ResultsUnknown(Infer(("p", $"CREATE PROCEDURE dbo.p AS {call}")));

        Assert.Equal(IrUnknownReason.SystemProcedure, why.Reason);
    }

    [Fact]
    public void A_procedure_of_the_project_named_like_a_system_procedure_is_unknown()
    {
        // Observed: A_system_procedures_name_runs_the_system_procedure_whatever_the_project_defines. Which system procedures
        // exist is not known here, so any sp_ name may be one.
        var why = ResultsUnknown(Infer(
            ("sp_mine", "CREATE PROCEDURE dbo.sp_mine AS SELECT t.id FROM dbo.t AS t;"),
            ("p", "CREATE PROCEDURE dbo.p AS EXEC dbo.sp_mine;")));

        Assert.Equal(IrUnknownReason.SystemProcedure, why.Reason);
        Assert.Contains("dbo.sp_mine", why.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EXEC dbo.nowhere;")]
    [InlineData("EXEC nowhere;")]
    [InlineData("EXEC other_db.dbo.q;")]
    [InlineData("EXEC remote_server.other_db.dbo.q;")]
    [InlineData("EXEC (N'SELECT 1') AT remote_server;")]
    public void A_procedure_not_in_the_project_is_unknown(string call)
    {
        var why = ResultsUnknown(Infer(
            ("q", "CREATE PROCEDURE dbo.q AS SELECT t.id FROM dbo.t AS t;"),
            ("p", $"CREATE PROCEDURE dbo.p AS {call}")));

        Assert.Equal(IrUnknownReason.MissingProcedure, why.Reason);
    }

    [Fact]
    public void An_unqualified_name_two_schemas_have_is_ambiguous()
    {
        var why = ResultsUnknown(Infer(
            "dbo.p",
            ("q", "CREATE PROCEDURE dbo.q AS SELECT t.id FROM dbo.t AS t;"),
            ("q2", "CREATE SCHEMA other;\nGO\nCREATE PROCEDURE other.q AS SELECT t.name FROM dbo.t AS t;"),
            ("p", "CREATE PROCEDURE dbo.p AS EXEC q;")));

        Assert.Equal(IrUnknownReason.AmbiguousProcedure, why.Reason);
    }

    [Fact]
    public void A_clr_procedure_is_unknown()
    {
        var why = ResultsUnknown(Infer(
            ("q", "CREATE PROCEDURE dbo.q AS EXTERNAL NAME Lib.[Lib.Procs].Q;"),
            ("p", "CREATE PROCEDURE dbo.p AS EXEC dbo.q;")));

        Assert.Equal(IrUnknownReason.ExternalCode, why.Reason);
    }

    [Fact]
    public void A_callees_reason_reaches_its_caller_naming_the_call()
    {
        var doc = Infer(
            ("q", "CREATE PROCEDURE dbo.q AS DECLARE @sql nvarchar(max) = N'SELECT 1 AS a'; EXEC (@sql);"),
            ("p", "CREATE PROCEDURE dbo.p AS EXEC dbo.q;"));

        var why = ResultsUnknown(doc);
        Assert.Equal(IrUnknownReason.DynamicSql, why.Reason);
        Assert.StartsWith("q.sql:1:", why.At, StringComparison.Ordinal);
        Assert.Contains("dbo.q", why.Detail, StringComparison.Ordinal);
        Assert.Contains("p.sql:1:", why.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_redefined_callee_is_unknown()
    {
        // Created in one script and altered in another, whose order a folder doesn't give.
        var why = ResultsUnknown(Infer(
            ("q", "CREATE PROCEDURE dbo.q AS SELECT t.id FROM dbo.t AS t;"),
            ("q_altered", "ALTER PROCEDURE dbo.q AS SELECT t.name FROM dbo.t AS t;"),
            ("p", "CREATE PROCEDURE dbo.p AS EXEC dbo.q;")));

        Assert.Equal(IrUnknownReason.Redefined, why.Reason);
    }

    // An EXEC without a schema looks for an object of any kind, not only a procedure: the first schema searched that has one decides
    // (observed: An_exec_without_a_schema_runs_whatever_object_takes_the_name). Each case has a procedure of the name in another
    // schema, which main took.
    [Theory]
    [InlineData("CREATE SYNONYM sales.report FOR dbo.other_report;", "the synonym sales.report")]
    [InlineData("CREATE FUNCTION sales.report() RETURNS int AS BEGIN RETURN 1; END;", "the function sales.report")]
    [InlineData("CREATE TABLE sales.report (a int NOT NULL);", "the table sales.report")]
    public void An_exec_without_a_schema_passes_over_no_object_another_schema_has_of_the_name(string rival, string named)
    {
        // A caller whose default schema is sales runs sales's object; one whose default is dbo, dbo's procedure.
        var why = ResultsUnknown(Infer(
            ("other", "CREATE PROCEDURE dbo.other_report AS SELECT CAST('x' AS varchar(5)) AS b;"),
            ("report", "CREATE PROCEDURE dbo.report AS SELECT CAST(1 AS int) AS a;"),
            ("rival", $"CREATE SCHEMA sales;\nGO\n{rival}"),
            ("p", "CREATE PROCEDURE dbo.p AS EXEC report;")));

        Assert.Equal(IrUnknownReason.AmbiguousProcedure, why.Reason);
        Assert.Contains(named, why.Detail, StringComparison.Ordinal);
        Assert.Contains("the procedure dbo.report", why.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE SYNONYM dbo.report FOR dbo.other_report;", "runs the synonym dbo.report")]
    [InlineData("CREATE SYNONYM sales.report FOR dbo.other_report;", "runs the synonym sales.report")]
    [InlineData("CREATE FUNCTION sales.report() RETURNS int AS BEGIN RETURN 1; END;", "runs the function sales.report, which returns no result set")]
    [InlineData("CREATE FUNCTION sales.report() RETURNS TABLE AS RETURN SELECT 1 AS a;", "names the function sales.report, which SQL Server refuses to run")]
    [InlineData("CREATE TABLE sales.report (a int NOT NULL);", "names the table sales.report, which SQL Server refuses to run")]
    public void An_exec_without_a_schema_of_one_object_that_is_no_procedure_is_unknown(string only, string detail)
    {
        var why = ResultsUnknown(Infer(
            ("other", "CREATE PROCEDURE dbo.other_report AS SELECT CAST('x' AS varchar(5)) AS b;"),
            ("only", $"CREATE SCHEMA sales;\nGO\n{only}"),
            ("p", "CREATE PROCEDURE dbo.p AS EXEC report;")));

        Assert.Equal(IrUnknownReason.MissingProcedure, why.Reason);
        Assert.Contains(detail, why.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exec_of_a_name_two_schemas_have_names_both_in_name_order_whatever_order_they_are_defined_in()
    {
        // b.p is defined first in source order and a.p second; the caller's default schema decides which runs.
        var json = IrJsonWriter.Write(InferProcedure.Infer(
            "dbo.caller",
            ("a.sql", "CREATE PROCEDURE b.p AS SELECT 1 AS x;"),
            ("z.sql", "CREATE PROCEDURE a.p AS SELECT 2 AS x;"),
            ("caller.sql", "CREATE PROCEDURE dbo.caller AS EXEC p;")));

        Assert.Contains("names p without a schema, and a.p and b.p have that name", json, StringComparison.Ordinal);
    }
}

using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// What EXEC @r = … is claimed to leave in @r: never null only where a procedure surely runs
// (docs/decisions/0306-a-return-code-is-never-null-only-where-a-procedure-surely-runs.md). Each rule is observed in ExecObservationTests.ReturnCodes.cs.
public partial class ExecTests
{
    private static readonly (string Name, string Sql)[] Callees =
    [
        ("f", "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN NULL; END"),
        ("q", "CREATE PROCEDURE dbo.q @v int = NULL OUTPUT AS SET @v = NULL; RETURN 300;"),
        ("sf", "CREATE SYNONYM dbo.sf FOR dbo.f;"),
        ("sq", "CREATE SYNONYM dbo.sq FOR dbo.q;"),
        ("a_twice", "CREATE SCHEMA a;\nGO\nCREATE PROCEDURE a.twice AS RETURN 1;"),
        ("b_twice", "CREATE SCHEMA b;\nGO\nCREATE FUNCTION b.twice() RETURNS int AS BEGIN RETURN 1; END"),
    ];

    private static IrDocument Body(string body) => Infer("dbo.p", [.. Callees, ("p", $"CREATE PROCEDURE dbo.p AS {body}")]);

    [Theory]
    [InlineData("EXEC @r = dbo.f WITH RESULT SETS NONE;", "EXEC @r = dbo.f runs the scalar function dbo.f, whose value is assigned to @r and may be NULL")]
    [InlineData("EXEC @r = f WITH RESULT SETS NONE;", "EXEC @r = f runs the scalar function dbo.f, whose value is assigned to @r and may be NULL")]
    [InlineData("DECLARE @t TABLE (a int); INSERT INTO @t EXEC @r = dbo.f;", "EXEC @r = dbo.f runs the scalar function dbo.f, whose value is assigned to @r and may be NULL")]
    [InlineData("CREATE TABLE #t (a int); INSERT INTO #t EXEC @r = dbo.f;", "EXEC @r = dbo.f runs the scalar function dbo.f, whose value is assigned to @r and may be NULL")]
    [InlineData("EXEC @r = dbo.nowhere WITH RESULT SETS NONE;", "EXEC @r = dbo.nowhere isn't known to run a procedure: a scalar function's value, which may be NULL, would be assigned to @r")]
    [InlineData("EXEC @r = twice WITH RESULT SETS NONE;", "EXEC @r = twice isn't known")]
    [InlineData("EXEC @r = dbo.sf WITH RESULT SETS NONE;", "EXEC @r = dbo.sf isn't known")]
    [InlineData("EXEC @r = dbo.sq WITH RESULT SETS NONE;", "EXEC @r = dbo.sq isn't known")]
    [InlineData("DECLARE @name sysname = N'dbo.q'; EXEC @r = @name WITH RESULT SETS NONE;", "EXEC @r = @name isn't known")]
    [InlineData("EXEC @r = dbo.q;2 WITH RESULT SETS NONE;", "EXEC @r = dbo.q;2 isn't known")]
    [InlineData("EXEC @r = other_db.dbo.q WITH RESULT SETS NONE;", "EXEC @r = other_db.dbo.q isn't known")]
    [InlineData("EXEC @r = remote_server.other_db.dbo.q WITH RESULT SETS NONE;", "EXEC @r = remote_server.other_db.dbo.q isn't known")]
    [InlineData("EXEC @r = remote_server.other_db.dbo.sp_executesql N'' WITH RESULT SETS NONE;", "EXEC @r = remote_server.other_db.dbo.sp_executesql N'…' isn't known")]
    [InlineData("EXEC @r = sp_who WITH RESULT SETS NONE;", "EXEC @r = sp_who isn't known")]
    [InlineData("EXEC @r = dbo.sp_mine WITH RESULT SETS NONE;", "EXEC @r = dbo.sp_mine isn't known")]
    [InlineData("EXEC @r = xp_fixeddrives WITH RESULT SETS NONE;", "EXEC @r = xp_fixeddrives isn't known")]
    public void What_a_call_not_known_to_run_a_procedure_assigns_may_be_null(string call, string why)
    {
        // Observed: An_exec_of_a_scalar_function_assigns_its_value_which_may_be_null.
        var doc = Body($"DECLARE @r int = 1; {call} SELECT @r AS r;");

        var r = Field(doc, "r");
        Assert.True(r.Nullable);
        Assert.Equal("int", Assert.IsType<IrScalar>(r.Type).Sql);
        var reason = Assert.Single(r.NullableBecause);
        Assert.Equal(IrNullRule.FunctionResult, reason.Rule);
        Assert.StartsWith("p.sql:1:", reason.At, StringComparison.Ordinal);
        Assert.StartsWith(why, reason.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EXEC @r = dbo.q;")]
    [InlineData("EXEC @r = q;")]
    [InlineData("EXEC @r = dbo.q;1;")]
    [InlineData("EXEC @r = dbo.q WITH RESULT SETS NONE;")]
    [InlineData("DECLARE @t TABLE (a int); INSERT INTO @t EXEC @r = dbo.q;")]
    [InlineData("EXEC @r = sp_getapplock N'a', 'Shared';")]
    [InlineData("EXEC @r = dbo.sp_getapplock N'a', 'Shared';")]
    [InlineData("EXEC @r = other_db.sys.sp_getapplock N'a', 'Shared';")]
    [InlineData("EXEC @r = sp_executesql N'' WITH RESULT SETS NONE;")]
    [InlineData("EXEC @r = sys.sp_executesql N'' WITH RESULT SETS NONE;")]
    [InlineData("EXEC @r = other_db.dbo.sp_executesql N'' WITH RESULT SETS NONE;")]
    [InlineData("DECLARE @t TABLE (a int); INSERT INTO @t EXEC @r = sp_executesql N'SELECT 1';")]
    public void The_return_code_of_what_surely_is_a_procedure_is_never_null(string call) =>
        // Observed: The_return_code_is_never_null, Sp_executesql_s_return_code_is_never_null,
        // The_servers_own_procedures_run_where_the_database_has_a_function_of_the_name.
        Assert.False(Field(Body($"DECLARE @r int; {call} SELECT @r AS r;"), "r").Nullable);

    [Theory]
    [InlineData("sp_getapplock N'a', 'Shared'")]
    [InlineData("sp_executesql N''")]
    public void A_schema_that_only_looks_like_dbo_may_hold_a_function(string call)
    {
        // Observed: The_servers_own_procedures_run_where_the_database_has_a_function_of_the_name.
        bool IsNullable(string schema) => Field(
            InferProcedure.InferUnder(
                "Latin1_General_100_CS_AS",
                "dbo.p",
                ("s.sql", "CREATE SCHEMA [DBO];"),
                ("one.sql", "CREATE FUNCTION [DBO].sp_getapplock(@a nvarchar(9), @b varchar(9)) RETURNS int AS BEGIN RETURN NULL; END"),
                ("two.sql", "CREATE FUNCTION [DBO].sp_executesql(@a nvarchar(9)) RETURNS int AS BEGIN RETURN NULL; END"),
                ("p.sql", $"CREATE PROCEDURE dbo.p AS DECLARE @r int = 1; EXEC @r = {schema}.{call} WITH RESULT SETS NONE; SELECT @r AS r;")),
            "r").Nullable;

        Assert.True(IsNullable("[DBO]"));
        Assert.False(IsNullable("dbo"));
    }

    [Fact]
    public void A_listed_procedure_s_name_in_a_schema_that_only_looks_like_dbo_is_not_the_server_s()
    {
        var doc = InferProcedure.InferUnder("Latin1_General_100_CS_AS", "dbo.p",
            ("s.sql", "CREATE SCHEMA [DBO];"),
            ("q.sql", "CREATE PROCEDURE dbo.q AS SELECT 1 AS one;"),
            ("one.sql", "CREATE SYNONYM [DBO].sp_getapplock FOR dbo.q;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS EXEC [DBO].sp_getapplock;"));

        ResultsUnknown(doc);
    }

    [Fact]
    public void A_test_for_null_of_what_a_function_gave_keeps_both_branches()
    {
        var doc = Body("DECLARE @r int = 1; EXEC @r = dbo.f WITH RESULT SETS NONE; IF @r IS NULL SELECT N'none' AS a; ELSE SELECT @r AS b;");

        var either = Assert.IsType<IrUnion>(Assert.Single(Results(doc)).Type);
        Assert.Equal(["a", "b"], either.Variants.Select(v => Assert.Single(Names(doc, v))));
        Assert.False(Assert.Single(Fields(doc, either.Variants[1])).Nullable);
    }

    [Fact]
    public void Json_a_function_gave_is_unknown_and_says_which_call()
    {
        var doc = Body("DECLARE @r nvarchar(max) = N'{\"a\":1}'; EXEC @r = dbo.f WITH RESULT SETS NONE; SELECT JSON_QUERY(@r) AS j FOR JSON PATH;");

        Assert.Contains("EXEC @r = dbo.f runs the scalar function dbo.f", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vector_a_function_gave_is_unknown()
    {
        var doc = Body("DECLARE @r vector(3); EXEC @r = dbo.f WITH RESULT SETS NONE; SELECT @r AS r;");

        Assert.Contains("vector of another length", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tinyint", true)]
    [InlineData("smallint", true)]
    [InlineData("smallmoney", true)]
    [InlineData("decimal(11, 2)", true)]
    [InlineData("decimal(12, 2)", false)]
    [InlineData("nvarchar(10)", true)]
    [InlineData("nvarchar(11)", false)]
    [InlineData("nvarchar(max)", false)]
    [InlineData("sysname", false)]
    [InlineData("varchar(1)", false)]
    [InlineData("bit", false)]
    [InlineData("bigint", false)]
    [InlineData("datetime", true)]
    public void A_return_code_that_may_not_fit_may_leave_what_the_variable_held(string type, bool nullable)
    {
        // Observed: A_return_code_that_does_not_fit_leaves_its_variable_in_a_try_where_an_output_value_is_an_error, These_types_hold_every_return_code. The TRY may be a caller's.
        Assert.Equal(nullable, Field(Body($"DECLARE @r {type}; EXEC @r = dbo.q; SELECT @r AS r;"), "r").Nullable);
        Assert.Equal(nullable, Field(Body($"DECLARE @r {type}; BEGIN TRY EXEC @r = dbo.q; SELECT @r AS r; END TRY BEGIN CATCH THROW; END CATCH"), "r").Nullable);
    }

    [Fact]
    public void A_return_code_that_may_not_fit_leaves_a_number_where_the_variable_held_one()
    {
        // With ANSI_WARNINGS on, as 0 converted to a tinyint may be NULL under a caller's off.
        var doc = InferProcedure.Infer("dbo.p", new SessionOptions(AnsiWarnings: true), [
            .. Callees.Select(c => ($"{c.Name}.sql", c.Sql)),
            ("p.sql", "CREATE PROCEDURE dbo.p AS DECLARE @r tinyint = 0; EXEC @r = dbo.q; SELECT @r AS r;")]);

        Assert.False(Field(doc, "r").Nullable);
    }

    [Theory]
    [InlineData("EXEC @r = dbo.q @v OUTPUT WITH RESULT SETS ((a int));", false, true)]
    [InlineData("EXEC @r = dbo.f WITH RESULT SETS ((a int));", true, false)]
    public void A_catch_reads_what_a_call_assigned_before_it_failed(string call, bool r, bool v)
    {
        // Observed: A_call_that_fails_after_it_assigned_leaves_what_it_assigned.
        var doc = Body($"DECLARE @r int = 5, @v int = 5; BEGIN TRY {call} END TRY BEGIN CATCH SELECT @r AS r, @v AS v; END CATCH");

        var last = Results(doc).Count - 1;
        Assert.Equal((r, v), (Field(doc, "r", last).Nullable, Field(doc, "v", last).Nullable));
    }

    [Fact]
    public void A_catch_reads_a_code_that_may_not_fit_as_what_the_variable_held()
    {
        var doc = Body("DECLARE @r tinyint; BEGIN TRY EXEC @r = dbo.q WITH RESULT SETS ((a int)); END TRY BEGIN CATCH SELECT @r AS r; END CATCH");

        Assert.True(Field(doc, "r", Results(doc).Count - 1).Nullable);
    }

    [Fact]
    public void A_scalar_function_run_by_exec_is_named_as_one_however_it_is_written()
    {
        foreach (var name in new[] { "dbo.f", "f" })
        {
            var why = ResultsUnknown(Body($"EXEC {name};"));
            Assert.Equal(IrUnknownReason.MissingProcedure, why.Reason);
            Assert.Contains("runs the function dbo.f, which returns no result set", why.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_function_that_runs_a_function_by_exec_is_its_declared_type()
    {
        // Observed: A_function_may_run_a_scalar_function_by_exec.
        var doc = Infer("dbo.p", [
            .. Callees,
            ("g", "CREATE FUNCTION dbo.g() RETURNS int AS BEGIN DECLARE @r int = 5; EXEC @r = dbo.f; RETURN @r; END"),
            ("h", "CREATE FUNCTION dbo.h() RETURNS @t TABLE (r int NULL) AS BEGIN DECLARE @r int = 5; EXEC @r = dbo.f; INSERT @t VALUES (@r); RETURN; END"),
            ("p", "CREATE PROCEDURE dbo.p AS SELECT dbo.g() AS a, h.r AS b FROM dbo.h() AS h;")]);

        AllTyped(doc);
        Assert.True(Field(doc, "a").Nullable);
        Assert.True(Field(doc, "b").Nullable);
    }
}

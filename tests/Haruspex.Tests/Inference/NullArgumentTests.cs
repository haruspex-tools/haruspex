using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Whether a NULL argument fails every call of a procedure, so its parameter is required: only where every path the NULL takes
/// ends in an error, before any statement with an effect outside the procedure. Each rule is observed in the differential tests'
/// <c>StatementFlowObservationTests.Refusals.cs</c>, named where it matters; decision 0158 gives the reasons.
/// </summary>
public partial class NullArgumentTests
{
    private const string Tables = """
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, name nvarchar(10) NULL);
        GO
        CREATE PROCEDURE dbo.other AS SELECT 1 AS one;
        GO
        """;

    /// <summary>Infers <c>dbo.p</c>, whose body is <paramref name="body"/>.</summary>
    private static IrParameter[] Parameters(string body, string parameters = "@x int, @y int") =>
        [.. InferProcedure.Infer("*.*", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p {parameters} AS\n{body}")).Objects.Single(o => o.Id == "dbo.p").Parameters];

    private static IrParameter Parameter(string body, string name = "@x", string parameters = "@x int, @y int") =>
        Parameters(body, parameters).Single(p => p.Name == name);

    [Theory]
    [InlineData("IF @x IS NULL THROW 50001, N'x is required', 1;\nSELECT @x AS x;")]
    [InlineData("IF @x IS NULL BEGIN THROW 50001, N'x is required', 1; END\nSELECT @x AS x;")]
    [InlineData("IF NOT (@x IS NOT NULL) THROW 50001, N'x is required', 1;")]
    [InlineData("IF @x IS NOT NULL SELECT @x AS x; ELSE THROW 50001, N'x is required', 1;")]
    [InlineData("IF ISNULL(@x, 0) = 0 THROW 50001, N'x is required', 1;")]
    [InlineData("IF COALESCE(@x, 7) = 7 THROW 50001, N'x is required', 1;")]
    [InlineData("IF @x IS NULL OR @x < 0 THROW 50001, N'x is required', 1;")]
    [InlineData("IF @x IS NULL BEGIN IF @y > 0 THROW 50001, N'x', 1; ELSE THROW 50002, N'x', 1; END\nSELECT @x AS x;")]
    [InlineData("IF @x IS NULL BEGIN RAISERROR(N'x is required', 16, 1); RETURN; END\nSELECT @x AS x;")]
    [InlineData("SELECT @y AS y;\nIF @x IS NULL RAISERROR(N'x is required', 16, 1);")]
    [InlineData("BEGIN TRY\n  IF @x IS NULL THROW 50001, N'x is required', 1;\nEND TRY\nBEGIN CATCH\n  THROW;\nEND CATCH\nSELECT @x AS x;")]
    [InlineData("SET NOCOUNT ON;\nDECLARE @n int = 1;\nSET @n = @y;\nPRINT N'checking';\nIF @x IS NULL THROW 50001, N'x is required', 1;")]
    [InlineData("SELECT t.id FROM dbo.t AS t;\nIF @x IS NULL THROW 50001, N'x is required', 1;")]
    [InlineData("CREATE TABLE #seen (id int);\nINSERT INTO #seen VALUES (1);\nIF @x IS NULL THROW 50001, N'x is required', 1;")]
    [InlineData("DECLARE @seen TABLE (id int);\nINSERT INTO @seen VALUES (1);\nIF @x IS NULL THROW 50001, N'x is required', 1;")]
    [InlineData("SET STATISTICS XML OFF;\nSET STATISTICS IO, TIME ON;\nSET IDENTITY_INSERT dbo.t ON;\nIF @x IS NULL THROW 50001, N'x is required', 1;")]
    public void A_parameter_whose_every_null_path_ends_in_an_error_is_refused(string body)
    {
        var parameter = Parameter(body);

        Assert.True(parameter.RefusesNull);
        Assert.NotEmpty(parameter.RefusedBy);
        Assert.Empty(parameter.AcceptedBecause);
    }

    [Fact]
    public void A_refusal_names_each_error_that_ends_a_null_path_where_it_is()
    {
        var parameter = Parameter("IF @x IS NULL\nBEGIN\n  IF @y > 0 THROW 50001, N'x', 1;\n  RAISERROR(N'x', 16, 1);\nEND");

        Assert.Equal(["p.sql:4:13 THROW 50001", "p.sql:5:3 RAISERROR severity 16"], parameter.RefusedBy.Select(r => $"{r.At} {r.Error}"));
    }

    [Fact]
    public void A_condition_that_may_raise_names_its_error_beside_the_throw()
    {
        // A_condition_that_raises_an_error_takes_the_else_arm_and_the_procedure_goes_on: the call fails either way, and nothing follows.
        var parameter = Parameter("IF COALESCE(@x, '7') = '7' THROW 50001, N'x', 1;\nSELECT @x AS x;");

        Assert.Equal(["p.sql:2:1 an error the IF's condition may raise", "p.sql:2:28 THROW 50001"], parameter.RefusedBy.Select(r => $"{r.At} {r.Error}"));
    }

    [Fact]
    public void A_test_of_two_parameters_joined_by_or_refuses_each_and_one_joined_by_and_neither()
    {
        // A_test_of_two_parameters_joined_by_or_refuses_either_null_and_one_joined_by_and_only_both.
        Assert.All(Parameters("IF @x IS NULL OR @y IS NULL THROW 50001, N'both', 1;"), p => Assert.True(p.RefusesNull));
        Assert.All(Parameters("IF @x IS NULL AND @y IS NULL THROW 50001, N'either', 1;"), p => Assert.False(p.RefusesNull));
    }

    [Theory]
    [InlineData("IF @x IS NULL RETURN;\nSELECT @x AS x;", "the RETURN at p.sql:2:15")]
    [InlineData("IF @x IS NULL RAISERROR(N'x', 10, 1);", "the end of the procedure")]
    [InlineData("IF @x IS NULL PRINT N'no x';\nELSE THROW 50001, N'x', 1;", "the end of the procedure")]
    [InlineData("BEGIN TRY\n  IF @x IS NULL THROW 50001, N'x', 1;\nEND TRY\nBEGIN CATCH\nEND CATCH\nSELECT @x AS x;", "the CATCH of the TRY at p.sql:2:1 having ended without one")]
    [InlineData("INSERT INTO dbo.t (id) VALUES (1);\nIF @x IS NULL THROW 50001, N'x', 1;", "the INSERT at p.sql:2:1 may change something outside the procedure")]
    [InlineData("EXEC dbo.other;\nIF @x IS NULL THROW 50001, N'x', 1;", "the EXEC at p.sql:2:1")]
    [InlineData("ALTER TABLE dbo.t NOCHECK CONSTRAINT ALL;\nIF @x IS NULL THROW 50001, N'x', 1;", "the ALTER at p.sql:2:1 may change something outside the procedure")]
    [InlineData("CREATE TABLE dbo.made (id int);\nIF @x IS NULL THROW 50001, N'x', 1;", "the CREATE at p.sql:2:1 may change something outside the procedure")]
    [InlineData("ALTER FULLTEXT INDEX ON dbo.t DISABLE;\nIF @x IS NULL THROW 50001, N'x', 1;", "the ALTER at p.sql:2:1 may change something outside the procedure")]
    [InlineData("DROP LOGIN app_reader;\nIF @x IS NULL THROW 50001, N'x', 1;", "the DROP at p.sql:2:1 may change something outside the procedure")]
    [InlineData("BEGIN TRANSACTION;\nIF @x IS NULL THROW 50001, N'x', 1;", "the BEGIN at p.sql:2:1")]
    [InlineData("INSERT INTO #caller VALUES (1);\nIF @x IS NULL THROW 50001, N'x', 1;", "the INSERT at p.sql:2:1")]
    [InlineData("IF @x IS NULL RAISERROR(N'x', 16, 1);\nINSERT INTO dbo.t (id) VALUES (1);", "lets the procedure go on to the INSERT at p.sql:3:1")]
    [InlineData("IF @x IS NULL RAISERROR(N'x', @y, 1);", "has a severity that is not a literal")]
    [InlineData("IF @x IS NULL RAISERROR(N'x', 20, 1) WITH LOG;", "has severity 20")]
    [InlineData("SET @x = @y;\nIF @x IS NULL THROW 50001, N'x', 1;", "SET at p.sql:2:1 assigns @x")]
    [InlineData("SELECT @x = t.id FROM dbo.t AS t;\nIF @x IS NULL THROW 50001, N'x', 1;", "SELECT at p.sql:2:1 assigns @x")]
    [InlineData("WAITFOR DELAY '00:00:01';\nIF @x IS NULL THROW 50001, N'x', 1;", "the WAITFOR at p.sql:2:1 may change something outside the procedure")]
    [InlineData("DECLARE c CURSOR FOR SELECT t.id FROM dbo.t AS t;\nOPEN c;\nFETCH NEXT FROM c;\nIF @x IS NULL THROW 50001, N'x', 1;", "the DECLARE at p.sql:2:1 may change something outside the procedure")]
    [InlineData("SELECT NEXT VALUE FOR dbo.ticket_numbers AS n;\nIF @x IS NULL THROW 50001, N'x', 1;", "the SELECT at p.sql:2:1 may change something outside the procedure")]
    [InlineData("IF COALESCE(@x, '7') = '7' THROW 50001, N'x', 1;\nINSERT INTO dbo.t (id) VALUES (1);", "an error the IF's condition may raise at p.sql:2:1 lets the procedure go on to the INSERT at p.sql:3:1")]
    [InlineData("IF @x IS NULL OR @y / 0 = 1 THROW 50001, N'x', 1;\nINSERT INTO dbo.t (id) VALUES (1);", "an error the IF's condition may raise at p.sql:2:1 lets the procedure go on to the INSERT at p.sql:3:1")]
    [InlineData("WHILE @y > 0 SET @y -= 1;\nIF @x IS NULL THROW 50001, N'x', 1;", "the WHILE at p.sql:2:1 changes where the body goes next")]
    [InlineData("BEGIN TRY\n  IF @x IS NULL THROW 50001, N'x', 1;\nEND TRY\nBEGIN CATCH\n  INSERT INTO dbo.t (id) VALUES (1);\n  THROW;\nEND CATCH", "the INSERT at p.sql:6:3")]
    public void A_null_test_that_lets_a_null_path_succeed_or_act_first_is_accepted_with_why(string body, string why)
    {
        // A_write_before_the_throw_stays_at_either_xact_abort_setting_unless_a_callers_transaction_is_rolled_back, Raiserror_on_a_null_argument_carries_on_into_the_statements_after_it,
        // A_catch_that_rethrows_fails_the_call_and_one_that_writes_first_leaves_the_write, A_throw_caught_in_the_same_procedure_lets_the_null_past.
        var parameter = Parameter(body);

        Assert.False(parameter.RefusesNull);
        Assert.Empty(parameter.RefusedBy);
        var reason = Assert.Single(parameter.AcceptedBecause);
        Assert.Equal(IrNullRule.NullAccepted, reason.Rule);
        Assert.Contains(why, reason.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IF @x < 0 THROW 50001, N'x', 1;")]
    [InlineData("IF @x = 0 THROW 50001, N'x', 1;")]
    [InlineData("IF ISNULL(@x, 5) = 5 THROW 50001, N'x', 1;")]
    [InlineData("SELECT @x AS x;")]
    public void A_test_that_is_never_true_for_null_proves_nothing_and_says_nothing(string body)
    {
        // A_test_refuses_a_null_only_when_it_is_true_for_null: the NULL takes the other arm. Nothing tests it for NULL, so there
        // is no guard to say why it didn't count.
        var parameter = Parameter(body);

        Assert.False(parameter.RefusesNull);
        Assert.Empty(parameter.RefusedBy);
        Assert.Empty(parameter.AcceptedBecause);
    }

    [Fact]
    public void An_output_parameter_is_never_refused()
    {
        var parameter = Parameter("IF @x IS NULL THROW 50001, N'x', 1;", parameters: "@x int OUTPUT, @y int");

        Assert.False(parameter.RefusesNull);
        Assert.Empty(parameter.AcceptedBecause);
    }
}

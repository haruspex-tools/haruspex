using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A variable set beside a column, <c>UPDATE … SET @v = c = e</c> or <c>SET @v = c op= e</c>, takes the value the column stores
/// (observed: the differential tests' ColumnCompoundAssignmentObservationTests). Where the variable's type can't hold
/// every value of the column's, the server refuses it: a module writing a permanent table or a table variable so is not created,
/// and a call reaching such a write to a temporary table fails at that statement.
/// </summary>
public partial class CompoundAssignmentTests
{
    [Theory]
    [InlineData("@v = t = t + 10")]
    public void A_variable_set_with_a_column_takes_the_column_s_new_value(string assignment)
    {
        // The new value may overflow tinyint, and with ANSI_WARNINGS and ARITHABORT off be NULL; the old value, NOT NULL, may not.
        var body = $"CREATE TABLE #t (t tinyint NOT NULL); INSERT INTO #t VALUES (250);\nDECLARE @v tinyint = 0;\nUPDATE #t SET {assignment};\nSELECT @v AS v;";
        var off = Procedure(new(AnsiWarnings: false, ArithAbort: false), body);
        var on = Procedure(new(AnsiWarnings: true), body);

        Assert.Empty(off.Unknowns);
        Assert.Equal("tinyint", Assert.IsType<IrScalar>(Field(on).Type).Sql);
        Assert.Contains(IrNullRule.ArithmeticOverflow, IrNavigation.Rules(Field(off)));
        Assert.False(Field(on).Nullable);
    }

    [Theory]
    [InlineData("@v = s = s + 'x'")]
    public void A_variable_set_with_a_nullable_column_may_be_null_as_the_column_may(string assignment)
    {
        // With CONCAT_NULL_YIELDS_NULL off, a NULL s + 'x' is 'x'; on, NULL.
        // A table variable's column has the database's collation, as the variable has (a temporary table's has tempdb's).
        var body = $"DECLARE @t TABLE (s varchar(5) NULL); INSERT INTO @t VALUES (NULL);\nDECLARE @v varchar(5) = '';\nUPDATE @t SET {assignment};\nSELECT @v AS v;";

        Assert.True(Field(Procedure(new(AnsiWarnings: true, ConcatNullYieldsNull: true), body)).Nullable);
        Assert.False(Field(Procedure(new(AnsiWarnings: true, ConcatNullYieldsNull: false), body)).Nullable);
    }

    [Fact]
    public void A_variable_set_with_a_column_is_what_the_column_stores_not_the_value_converted_to_the_variable_alone()
    {
        // Observed: 200 stored in decimal(2,0) overflows, and with ANSI_WARNINGS and ARITHABORT off the column and @v are NULL,
        // though 200 converted to @v's decimal(3,0) alone would fit. A soundness fix: this was typed not null.
        const string body = "CREATE TABLE #t (d decimal(2,0) NULL, x tinyint NOT NULL); INSERT INTO #t VALUES (1, 200);\nDECLARE @v decimal(3,0) = CAST(0 AS decimal(1,0));\nUPDATE #t SET @v = d = x;\nSELECT @v AS v;";

        Assert.Contains(IrNullRule.ArithmeticOverflow, IrNavigation.Rules(Field(Procedure(new(AnsiWarnings: false, ArithAbort: false), body))));
        Assert.False(Field(Procedure(new(AnsiWarnings: true), body)).Nullable);
    }

    [Theory]
    [InlineData("varchar(10)", "@v = s = s + 'cake'")]
    [InlineData("varchar(max)", "@v = s = 'c'")]
    [InlineData("decimal(6,3)", "@v = d = d * 1.333")]
    [InlineData("int", "@v = n = n + 1")]
    public void A_variable_that_holds_every_value_of_the_column_s_type_is_typed_as_declared(string variable, string assignment)
    {
        var doc = Procedure(new(AnsiWarnings: true), $"DECLARE @t TABLE (n int NOT NULL, s varchar(3) NOT NULL, d decimal(5,2) NOT NULL); INSERT INTO @t VALUES (1, 'ab', 1);\nDECLARE @v {variable} = NULL;\nUPDATE @t SET {assignment};\nSELECT @v AS v;");

        Assert.Empty(doc.Unknowns);
        Assert.Equal(variable, Assert.IsType<IrScalar>(Field(doc).Type).Sql);
    }

    [Theory]
    [InlineData("CREATE TABLE #t (s varchar(3) NOT NULL);", false)]
    [InlineData("SELECT CAST('ab' AS varchar(3)) AS s INTO #t;", false)]
    [InlineData("CREATE TABLE #t (s varchar(3) COLLATE DATABASE_DEFAULT NOT NULL);", true)]
    public void A_variable_set_with_a_string_column_of_a_temporary_table_is_unknown_unless_its_collation_is_the_database_s(string table, bool typed)
    {
        // A temporary table's string column has tempdb's collation, the server's, or its query's: the server refuses a variable of
        // another (549), and the project doesn't say which it is.
        var doc = Procedure(new(AnsiWarnings: true), $"{table}\nDECLARE @v varchar(10) = '';\nUPDATE #t SET @v = s = s + 'c';\nSELECT @v AS v;");

        Assert.Equal(typed, doc.Unknowns.Count == 0);
        if (!typed)
            Assert.Contains("collation", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_variable_set_with_a_column_declared_in_another_collation_is_unknown_where_the_database_s_is_not_known()
    {
        var doc = InferProcedure.Infer("dbo.p", new SessionOptions(AnsiWarnings: true), ("tables.sql", Tables), ("held.sql", Held), ("p.sql", "CREATE PROCEDURE dbo.p AS\nDECLARE @v varchar(3) = '';\nUPDATE dbo.held SET @v = a = a + 'c';\nSELECT @v AS v;"));

        Assert.NotNull(doc.Objects[0].Results);
        Assert.Contains("the database's, which the project doesn't give", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    private const string Held = "CREATE TABLE dbo.held (n int NULL, s varchar(3) NULL, d decimal(5,2) NULL, b varbinary(3) NULL, f float NULL, mo money NULL, c char(3) NULL, m varchar(max) NULL, a varchar(3) COLLATE Latin1_General_CS_AS NULL, dd varchar(3) COLLATE DATABASE_DEFAULT NULL, t2 datetime2(7) NULL, tm time(7) NULL, r real NULL, nm numeric(5,2) NULL, u uniqueidentifier NULL);\nGO\n";

    // In a database whose collation is known, so that a column declared in another is known to be refused (549).
    private static IrDocument HeldBy(string body) =>
        InferProcedure.InferUnder("SQL_Latin1_General_CP1_CI_AS", "dbo.p", ("tables.sql", Tables), ("held.sql", Held), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT 1 AS first;\n{body}"));

    /// <summary>Each pair of a variable and an assignment the server refuses at CREATE, and its error (observed).</summary>
    public static TheoryData<string, string, int> Refused { get; } = new()
    {
        { "decimal(5,2)", "@v = n = n + 1.5", 425 },
        { "decimal(5,2)", "@v = n = n + 1.5", 425 },
        { "bigint", "@v = n = n + 1", 425 },
        { "numeric(5,2)", "@v = d = d - 0", 425 },
        { "real", "@v = f = f + 1", 425 },
        { "smallmoney", "@v = mo = mo + 1", 425 },
        { "nvarchar(3)", "@v = s = s + 'c'", 425 },
        { "varchar(3)", "@v = c = c + 'z'", 425 },
        { "varchar(2)", "@v = s = s + 'c'", 426 },
        { "varchar(2)", "@v = s = 'c'", 426 },
        { "varbinary(1)", "@v = b = b || 0x02", 426 },
        { "varchar(8000)", "@v = m = m + 'c'", 426 },
        { "decimal(3,1)", "@v = d = d - 0", 4187 },
        { "decimal(3,1)", "@v = d = d", 4187 },
        { "varchar(3)", "@v = a = a + 'c'", 549 },
        { "varchar(3)", "@v = a = 'c'", 549 },
        { "decimal(6,1)", "@v = d = d", 4187 },
        { "decimal(5,3)", "@v = d = d", 4187 },
        { "datetime2(3)", "@v = t2 = t2", 4187 },
        { "time(0)", "@v = tm = tm", 4187 },
        { "float(53)", "@v = r = r", 425 },
        { "decimal(5,2)", "@v = nm = nm", 425 },
        { "binary(3)", "@v = b = b", 425 },
        { "nchar(3)", "@v = c = c", 425 },
    };

    [Theory]
    [InlineData("int", "@v = n = n + 1")]
    [InlineData("varchar(10)", "@v = s = s + 'c'")]
    [InlineData("varchar(max)", "@v = m = m + 'c'")]
    [InlineData("decimal(7,2)", "@v = d = d")]
    [InlineData("decimal(6,3)", "@v = d = d * 1.333")]
    [InlineData("datetime2", "@v = t2 = t2")]
    [InlineData("float(24)", "@v = r = r")]
    [InlineData("char(5)", "@v = c = c")]
    [InlineData("varchar(3)", "@v = dd = dd + 'c'")]
    [InlineData("uniqueidentifier", "@v = u = u")]
    public void A_procedure_setting_a_variable_with_a_column_it_holds_is_created_and_typed(string variable, string assignment)
    {
        var doc = HeldBy($"DECLARE @v {variable};\nUPDATE dbo.held SET {assignment};\nSELECT @v AS v;");

        Assert.Equal(2, IrNavigation.Results(doc).Count);
        Assert.Empty(doc.Unknowns);
        // As the server describes the type: float(24) is real, and datetime2 datetime2(7).
        Assert.Equal(variable switch { "float(24)" => "real", "datetime2" => "datetime2(7)", _ => variable }, Assert.IsType<IrScalar>(IrNavigation.Fields(doc, 1)[0].Type).Sql);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_procedure_setting_a_variable_with_a_column_of_a_permanent_table_it_can_not_hold_is_not_created(string variable, string assignment, int error)
    {
        foreach (var body in new[]
        {
            $"DECLARE @v {variable};\nUPDATE dbo.held SET {assignment};\nSELECT @v AS v;",
            $"DECLARE @v {variable};\nRETURN;\nUPDATE dbo.held SET {assignment};",
        })
        {
            var doc = HeldBy(body);

            Assert.Null(doc.Objects[0].Results);
            var results = Assert.Single(doc.Unknowns, u => u.Path == "results");
            Assert.Contains("the procedure cannot be created", results.Detail, StringComparison.Ordinal);
            Assert.Contains($"(error {error})", results.Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("UPDATE @t SET @v = n += 1;")]
    [InlineData("UPDATE @t SET @v = n = n + 1;")]
    public void A_procedure_setting_a_variable_with_a_column_of_a_table_variable_it_can_not_hold_is_not_created(string update)
    {
        var doc = Procedure(new(AnsiWarnings: true), $"DECLARE @t TABLE (n int NOT NULL);\nDECLARE @v decimal(5,2);\nSELECT 1 AS first;\n{update}");

        Assert.Null(doc.Objects[0].Results);
        Assert.Contains("the procedure cannot be created", Assert.Single(doc.Unknowns, u => u.Path == "results").Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@v = n += src.n")]
    [InlineData("@v = n = n + src.n")]
    public void A_procedure_whose_merge_sets_a_variable_with_a_column_is_not_created(string assignment)
    {
        var doc = Procedure(new(AnsiWarnings: true), $"CREATE TABLE #m (k int NOT NULL, n int NOT NULL);\nDECLARE @v int = 0;\nSELECT 1 AS first;\nMERGE #m AS t USING (VALUES (1, 2)) AS src (k, n) ON t.k = src.k WHEN MATCHED THEN UPDATE SET {assignment};");

        Assert.Null(doc.Objects[0].Results);
        var results = Assert.Single(doc.Unknowns, u => u.Path == "results");
        Assert.Contains("the procedure cannot be created", results.Detail, StringComparison.Ordinal);
        Assert.Contains("(error 10723)", results.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@v = n += 1")]
    [InlineData("@v = n = n + 1")]
    public void A_call_reaching_a_variable_set_with_a_column_of_a_temporary_table_it_can_not_hold_fails_there(string assignment)
    {
        // The procedure is created, its temporary table's name being resolved when the statement runs (observed): every call that
        // reaches the statement fails there, and one that doesn't succeeds.
        var always = Procedure(new(AnsiWarnings: true), $"CREATE TABLE #t (n int NOT NULL);\nDECLARE @v decimal(5,2) = 0;\nSELECT 1 AS first;\nUPDATE #t SET {assignment};\nSELECT 2 AS second;");
        var maybe = Procedure(new(AnsiWarnings: true), $"CREATE TABLE #t (n int NOT NULL);\nDECLARE @v decimal(5,2) = 0;\nSELECT 1 AS first;\nIF @p = 1 UPDATE #t SET {assignment};\nSELECT 2 AS second;");

        // A call that always fails is not described (the IR describes calls that succeed), so it lists no result set.
        Assert.Empty(always.Unknowns);
        Assert.Empty(IrNavigation.Results(always));
        Assert.Empty(maybe.Unknowns);
        Assert.Equal(2, IrNavigation.Results(maybe).Count);
    }

    [Fact]
    public void A_call_reaching_one_inside_TRY_is_walked_into_CATCH_though_the_server_does_not_reach_CATCH()
    {
        // Observed: the call fails at the UPDATE, and CATCH is not reached, so no call that reaches it succeeds. The walk ends the
        // path there as it ends one at THROW, which CATCH does catch, so it lists CATCH's result set too: an extra path, which
        // claims nothing false. This pins what the walk gives today, so that a fix shows here.
        var doc = Procedure(new(AnsiWarnings: true), "CREATE TABLE #t (n int NOT NULL);\nDECLARE @v decimal(5,2) = 0;\nBEGIN TRY\n    UPDATE #t SET @v = n += 1;\nEND TRY\nBEGIN CATCH\n    SELECT 1 AS caught;\nEND CATCH;\nSELECT 2 AS after_it;");

        Assert.Empty(doc.Unknowns);
        Assert.Equal(["caught", "after_it"], IrNavigation.Results(doc).Select((_, i) => Assert.Single(IrNavigation.Fields(doc, i)).Name));
    }
}

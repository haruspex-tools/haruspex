using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A compound assignment to a column, <c>UPDATE … SET c op= e</c>, typed as the server runs it: <c>c = c op (e)</c> on the
/// target's column, stored in the column's type (observed: the differential tests' ColumnCompoundAssignmentObservationTests;
/// decision 0227). A variable set beside it, <c>SET @v = c op= e</c> or <c>SET @v = c = e</c>, takes the value the column
/// stores; where the variable's type can't hold every value of the column's, the server refuses it: a module writing a
/// permanent table or a table variable so is not created, and a call reaching such a write to a temporary table fails there.
/// </summary>
public partial class CompoundAssignmentTests
{
    /// <summary>The kinds of table a column may be of, each made holding one row of the column's type and starting value.</summary>
    private static readonly Dictionary<string, Func<string, string, string>> Kinds = new(StringComparer.Ordinal)
    {
        ["a declared temporary table"] = (type, start) => $"CREATE TABLE #t (k int NOT NULL, c {type} NULL); INSERT INTO #t VALUES (1, {start});",
        ["a temporary table SELECT … INTO made"] = (type, start) => $"SELECT 1 AS k, CAST({start} AS {type}) AS c INTO #t;",
    };

    // Computed at each read: the pairs and the sessions are initialised in the other file, in an order C# doesn't promise.
    public static TheoryData<string, string, string> EachPairOnEachKindUnderEachSession =>
        [.. Pairs.SelectMany(p => Kinds.Keys.SelectMany(k => Sessions.Keys.Select(s => (p.Name, k, s))))];

    /// <summary>What every field of every result claims, as <see cref="Claim"/> gives it for one, and the unknowns once.</summary>
    private static string Claims(IrDocument doc)
    {
        var fields = IrNavigation.Results(doc).SelectMany((_, i) => IrNavigation.Fields(doc, i))
            .Select(f => $"{f.Name}: {f.Type}; null: {string.Join(" ", f.NullableBecause.Select(r => IrWireNames.Of(r.Rule)).Distinct().Order(StringComparer.Ordinal))}");
        var unknowns = doc.Unknowns.Select(u => $"{IrWireNames.Of(u.Reason)} {(u.Detail.LastIndexOf(": ", StringComparison.Ordinal) is var colon and >= 0 ? u.Detail[(colon + 2)..] : u.Detail)}");
        return string.Join("\n", fields) + "\n" + string.Join("\n", unknowns.Order(StringComparer.Ordinal));
    }

    private static (string Type, string Start) Column(string declared) =>
        declared.IndexOf(" = ", StringComparison.Ordinal) is var eq and >= 0 ? (declared[..eq], declared[(eq + 3)..]) : (declared, "NULL");

    [Theory]
    [MemberData(nameof(EachPairOnEachKindUnderEachSession))]
    public void A_compound_assignment_to_a_column_claims_what_its_written_out_form_claims(string pair, string kind, string session)
    {
        var (_, declared, op, right) = Pairs.Single(p => p.Name == pair);
        var (type, start) = Column(declared);
        string Body(string set) => $"{Kinds[kind](type, start)}\nUPDATE #t SET {set} OUTPUT inserted.c AS v;\nSELECT c AS w FROM #t;";
        var compound = Procedure(Sessions[session], Body($"c {op}= {right}"));
        var written = Procedure(Sessions[session], Body($"c = c {op} ({right})"));

        Assert.Equal(Claims(written), Claims(compound));
    }

    [Theory]
    [InlineData("+=", "+")]
    [InlineData("*=", "*")]
    [InlineData("|=", "|")]
    public void A_merge_s_compound_assignment_to_a_column_claims_what_its_written_out_form_claims(string compound, string written)
    {
        const string body = "SELECT 1 AS k, CAST(200 AS tinyint) AS c INTO #t;\nMERGE #t AS t USING (VALUES (1, 100)) AS s (k, n) ON t.k = s.k WHEN MATCHED THEN UPDATE SET {0} OUTPUT inserted.c AS v;\nSELECT c AS w FROM #t;";
        foreach (var session in Sessions.Values)
        {
            var merged = Procedure(session, string.Format(System.Globalization.CultureInfo.InvariantCulture, body, $"c {compound} s.n"));
            var spelled = Procedure(session, string.Format(System.Globalization.CultureInfo.InvariantCulture, body, $"c = c {written} (s.n)"));

            Assert.Empty(merged.Unknowns);
            Assert.Equal(Claims(spelled), Claims(merged));
        }
    }

    [Fact]
    public void A_compound_assignment_to_a_column_is_converted_to_the_column_s_type()
    {
        // tinyint + int is int and decimal(5,2) * decimal(4,3) decimal(10,5): each stored in the column's type.
        const string body = "SELECT CAST(250 AS tinyint) AS t, CAST(1.25 AS decimal(5,2)) AS d INTO #t;\nUPDATE #t SET t += 10, d *= 1.333;\nSELECT t, d FROM #t;";
        var doc = Procedure(new(AnsiWarnings: true), body);

        Assert.Equal("tinyint", Assert.IsType<IrScalar>(IrNavigation.Field(doc, "t").Type).Sql);
        Assert.Equal("decimal(5,2)", Assert.IsType<IrScalar>(IrNavigation.Field(doc, "d").Type).Sql);
        Assert.False(IrNavigation.Field(doc, "t").Nullable);
        Assert.Empty(doc.Unknowns);
    }

    [Fact]
    public void A_compound_assignment_to_a_nullable_column_may_be_null()
    {
        var doc = Procedure(new(AnsiWarnings: true), "SELECT CAST(NULL AS int) AS n INTO #t;\nUPDATE #t SET n += 1;\nSELECT n FROM #t;");

        Assert.True(IrNavigation.Field(doc, "n").Nullable);
        Assert.Empty(doc.Unknowns);
    }

    [Fact]
    public void A_compound_assignment_reads_the_target_s_column_where_another_source_has_one_of_its_name()
    {
        // Observed: UPDATE #t SET n += 1 FROM #t JOIN #u … reads #t.n, where SET n = n + 1 is ambiguous (209). #u.n may be NULL;
        // #t.n may not, so read from #u the value would be. SELECT … INTO makes both, so what #t.n holds after is what is written.
        const string tables = "SELECT 1 AS k, 1 AS n INTO #t; SELECT 1 AS k, CAST(NULL AS int) AS n INTO #u;\n";
        var compound = Procedure(new(AnsiWarnings: true), tables + "UPDATE #t SET n += 1 OUTPUT inserted.n AS v FROM #t JOIN #u ON #t.k = #u.k;");
        var written = Procedure(new(AnsiWarnings: true), tables + "UPDATE #t SET n = #t.n + 1 OUTPUT inserted.n AS v FROM #t JOIN #u ON #t.k = #u.k;");

        Assert.Empty(compound.Unknowns);
        Assert.False(IrNavigation.Field(compound, "v").Nullable);
        Assert.Equal(Claims(written), Claims(compound));
    }

    [Theory]
    [InlineData("@v = t += 10")]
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
    [InlineData("@v = s += 'x'")]
    [InlineData("@v = s = s + 'x'")]
    public void A_variable_set_with_a_nullable_column_may_be_null_as_the_column_may(string assignment)
    {
        // With CONCAT_NULL_YIELDS_NULL off, a NULL s + 'x' is 'x'; on, NULL.
        // A table variable's column has the database's collation, as the variable has (a temporary table's has tempdb's).
        var body = $"DECLARE @t TABLE (s varchar(5) NULL); INSERT INTO @t VALUES (NULL);\nDECLARE @v varchar(5) = '';\nUPDATE @t SET {assignment};\nSELECT @v AS v;";

        Assert.True(Field(Procedure(new(AnsiWarnings: true, ConcatNullYieldsNull: true), body)).Nullable);
        Assert.False(Field(Procedure(new(AnsiWarnings: true, ConcatNullYieldsNull: false), body)).Nullable);
    }

    [Theory]
    [InlineData("@v = maybe &= 6")]
    [InlineData("@v = maybe = maybe & 6")]
    public void A_variable_set_with_a_nullable_column_is_null_where_the_column_is(string assignment)
    {
        // Observed: a NULL maybe & 6 is NULL, and @v, 0 before, takes it. Nothing else in the operation may be null, and nothing
        // is known of what the permanent table holds, so the column's nullability is the only reason the variable may be.
        var body = $"DECLARE @v int = 0;\nUPDATE dbo.t SET {assignment} WHERE id = 1;\nSELECT @v AS v;";
        var v = Field(Procedure(new(AnsiWarnings: true), body));

        Assert.True(v.Nullable);
        Assert.Contains(IrNullRule.NullableColumn, IrNavigation.Rules(v));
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
    [InlineData("varchar(10)", "@v = s += 'cake'")]
    [InlineData("varchar(max)", "@v = s = 'c'")]
    [InlineData("decimal(6,3)", "@v = d *= 1.333")]
    [InlineData("int", "@v = n += 1")]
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
        var doc = Procedure(new(AnsiWarnings: true), $"{table}\nDECLARE @v varchar(10) = '';\nUPDATE #t SET @v = s += 'c';\nSELECT @v AS v;");

        Assert.Equal(typed, doc.Unknowns.Count == 0);
        if (!typed)
            Assert.Contains("collation", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_variable_set_with_a_column_declared_in_another_collation_is_unknown_where_the_database_s_is_not_known()
    {
        var doc = InferProcedure.Infer("dbo.p", new SessionOptions(AnsiWarnings: true), ("tables.sql", Tables), ("held.sql", Held), ("p.sql", "CREATE PROCEDURE dbo.p AS\nDECLARE @v varchar(3) = '';\nUPDATE dbo.held SET @v = a += 'c';\nSELECT @v AS v;"));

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
        { "decimal(5,2)", "@v = n += 1.5", 425 },
        { "decimal(5,2)", "@v = n = n + 1.5", 425 },
        { "bigint", "@v = n += 1", 425 },
        { "numeric(5,2)", "@v = d -= 0", 425 },
        { "real", "@v = f += 1", 425 },
        { "smallmoney", "@v = mo += 1", 425 },
        { "nvarchar(3)", "@v = s += 'c'", 425 },
        { "varchar(3)", "@v = c += 'z'", 425 },
        { "varchar(2)", "@v = s += 'c'", 426 },
        { "varchar(2)", "@v = s = 'c'", 426 },
        { "varbinary(1)", "@v = b ||= 0x02", 426 },
        { "varchar(8000)", "@v = m += 'c'", 426 },
        { "decimal(3,1)", "@v = d -= 0", 4187 },
        { "decimal(3,1)", "@v = d = d", 4187 },
        { "varchar(3)", "@v = a += 'c'", 549 },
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
    [InlineData("int", "@v = n += 1")]
    [InlineData("varchar(10)", "@v = s += 'c'")]
    [InlineData("varchar(max)", "@v = m += 'c'")]
    [InlineData("decimal(7,2)", "@v = d = d")]
    [InlineData("decimal(6,3)", "@v = d *= 1.333")]
    [InlineData("datetime2", "@v = t2 = t2")]
    [InlineData("float(24)", "@v = r = r")]
    [InlineData("char(5)", "@v = c = c")]
    [InlineData("varchar(3)", "@v = dd += 'c'")]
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
    [InlineData("DECLARE @v int = 0;\nUPDATE dbo.t SET @v = n += 1, n += 2;\nSELECT @v AS v;")]
    [InlineData("SELECT 1 AS first;\nRETURN;\nUPDATE dbo.t SET n = 1, n = 2;")]
    [InlineData("SELECT 1 AS first;\nUPDATE dbo.t SET t.n = 1, n += 2;")]
    [InlineData("DECLARE @t TABLE (n int NOT NULL);\nSELECT 1 AS first;\nUPDATE @t SET n += 1, n = 2;")]
    [InlineData("SELECT 1 AS first;\nRETURN;\nMERGE dbo.t AS t USING (SELECT 1 AS id) AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET n += 1, n = 3;")]
    public void A_procedure_setting_a_column_twice_is_not_created(string body)
    {
        // Observed: 264 at CREATE, reached or not, in either form, so no result set is listed (A_procedure_setting_a_column_twice_is_not_created).
        var doc = Procedure(new(AnsiWarnings: true), body);

        Assert.Null(doc.Objects[0].Results);
        var results = Assert.Single(doc.Unknowns, u => u.Path == "results");
        Assert.Contains("both set the column n, which SQL Server refuses (error 264), so the procedure cannot be created", results.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_call_reaching_a_column_of_a_temporary_table_set_twice_fails_there()
    {
        // The procedure is created; a call that reaches the UPDATE fails there, and one that doesn't succeeds.
        var always = Procedure(new(AnsiWarnings: true), "CREATE TABLE #t (n int NOT NULL);\nSELECT 1 AS first;\nUPDATE #t SET n += 1, n += 2;\nSELECT 2 AS second;");
        var maybe = Procedure(new(AnsiWarnings: true), "CREATE TABLE #t (n int NOT NULL);\nSELECT 1 AS first;\nIF @p = 1 UPDATE #t SET n += 1, n += 2;\nSELECT 2 AS second;");

        Assert.Empty(always.Unknowns);
        Assert.Empty(IrNavigation.Results(always));
        Assert.Empty(maybe.Unknowns);
        Assert.Equal(2, IrNavigation.Results(maybe).Count);
    }

    [Fact]
    public void A_call_setting_two_columns_of_a_temporary_table_that_may_be_one_is_not_taken_to_fail()
    {
        // The collation the server resolves a temporary table's names under isn't known here: under an accent-sensitive one
        // résumé and resume are two columns and the call runs on (observed:
        // A_procedure_setting_two_columns_whose_names_differ_only_in_accents_runs), so the path isn't ended there.
        var doc = Procedure(new(AnsiWarnings: true), "CREATE TABLE #t (id int NOT NULL, r\u00e9sum\u00e9 int NULL, resume int NULL);\nSELECT 1 AS first;\nUPDATE #t SET r\u00e9sum\u00e9 = 1, resume = 2;\nSELECT 2 AS second;");

        Assert.Equal(NameMatch.Unsure, NameComparison.For(null).Compare("r\u00e9sum\u00e9", "resume"));
        Assert.Empty(doc.Unknowns);
        Assert.Equal(2, IrNavigation.Results(doc).Count);
    }

    [Fact]
    public void A_procedure_setting_two_columns_that_may_be_one_is_not_taken_to_be_created()
    {
        // A table variable's names are resolved at CREATE under the database's collation, which may take them for one: the
        // procedure may not be created, so its results are unknown.
        var doc = Procedure(new(AnsiWarnings: true), "DECLARE @t TABLE (r\u00e9sum\u00e9 int NULL, resume int NULL);\nSELECT 1 AS first;\nUPDATE @t SET r\u00e9sum\u00e9 = 1, resume = 2;");

        Assert.Null(doc.Objects[0].Results);
        var results = Assert.Single(doc.Unknowns, u => u.Path == "results");
        Assert.Contains("may set one column, as the database's collation", results.Detail, StringComparison.Ordinal);
        Assert.Contains("which SQL Server refuses (error 264), so the procedure cannot be created", results.Detail, StringComparison.Ordinal);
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
        // claims nothing false. This pins what the walk gives today, so that a fix shows here (decision 0227).
        var doc = Procedure(new(AnsiWarnings: true), "CREATE TABLE #t (n int NOT NULL);\nDECLARE @v decimal(5,2) = 0;\nBEGIN TRY\n    UPDATE #t SET @v = n += 1;\nEND TRY\nBEGIN CATCH\n    SELECT 1 AS caught;\nEND CATCH;\nSELECT 2 AS after_it;");

        Assert.Empty(doc.Unknowns);
        Assert.Equal(["caught", "after_it"], IrNavigation.Results(doc).Select((_, i) => Assert.Single(IrNavigation.Fields(doc, i)).Name));
    }
}

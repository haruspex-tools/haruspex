namespace Haruspex.Tests.Inference;

// A module that has SQL Server convert a value to a type it doesn't convert to unasked (observed: RefusedConversionObservationTests;
// docs/decisions/0234).
public partial class RefusedObjectTests
{
    private const string Variables = "DECLARE @t TABLE (k int, i int, d datetime, x xml, v varbinary(9)); DECLARE @n int, @f float, @d date, @g datetime, @v varbinary(9), @s sql_variant, @m varchar(max); ";

    [Theory]
    [InlineData("SET @n = @g; SELECT 5 AS z", "SET @n = @g converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("SET @d = @n; SELECT 5 AS z", "SET @d = @n converts int to date implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to date.")]
    [InlineData("SET @s = @m; SELECT 5 AS z", "SET @s = @m converts varchar(max) to sql_variant implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to sql_variant.")]
    [InlineData("DECLARE @o int = @g; SELECT 5 AS z", "@o int = @g converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("SELECT @n = @g; SELECT 5 AS z", "@n = @g converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("SET @n += @g; SELECT 5 AS z", "SET @n += @g converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("INSERT INTO @t (k, x) SELECT 1, @g; SELECT 5 AS z", "the INSERT's value for x converts datetime to xml implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to xml.")]
    [InlineData("INSERT INTO @t VALUES (1, @g, NULL, NULL, NULL); SELECT 5 AS z", "the INSERT's value for i converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("INSERT INTO @t (v) VALUES (NULL), ('a'); SELECT 5 AS z", "the INSERT's value for v converts varchar to varbinary(9) implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to varbinary(9) with CAST or CONVERT.")]
    [InlineData("UPDATE @t SET k = 1, i = @g; SELECT 5 AS z", "i = @g converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN NOT MATCHED THEN INSERT (i) VALUES (@g); SELECT 5 AS z", "the MERGE's value for i converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("DELETE FROM @t OUTPUT deleted.d INTO @t (i); SELECT 5 AS z", "the OUTPUT's value for i converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("RETURN @g", "RETURN @g converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("SELECT h.z FROM dbo.halves(@d) AS h", "dbo.halves's argument @d for @x converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData("SELECT ISNULL(@n, @g) AS z", "ISNULL(@n, @g) converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    [InlineData("SELECT CASE WHEN @n = 1 THEN 1 ELSE @d END AS z", "CASE WHEN @n = 1 THEN 1 ELSE @d END converts int to date implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT 1 AS y, @v AS z UNION ALL SELECT 2, @d", "column 2 of its UNION ALL converts varbinary(9) to date implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("DECLARE @h hierarchyid; SET @h = @n; SELECT 5 AS z", "SET @h = @n converts int to hierarchyid implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to hierarchyid.")]
    [InlineData("DECLARE @p geography; SELECT CHOOSE(@p, 1, 2) AS z", "the index of CHOOSE(@p, 1, 2) converts geography to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    // DEFAULT among an INSERT's values is of any type.
    [InlineData("INSERT INTO @t (i) VALUES (DEFAULT), (@g); SELECT 5 AS z", "the INSERT's value for i converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.")]
    // json ranks above every type that has a rank.
    [InlineData("SELECT @n AS z UNION ALL SELECT CAST(N'1' AS json)", "column 1 of its UNION ALL converts int to json implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    // UNION and UNION ALL are combined apart, as each EXCEPT is, though the three values together are a datetime.
    [InlineData("SELECT 1 AS z UNION SELECT @d UNION ALL SELECT @g", "column 1 of its UNION converts int to date implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT 1 AS z EXCEPT SELECT @d EXCEPT SELECT @g", "column 1 of its EXCEPT converts int to date implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("SELECT q.z FROM (VALUES (1), (@d)) AS q (z)", "column 1 of its VALUES converts int to date implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; convert its values to one type.")]
    [InlineData("DECLARE @o TABLE (y date DEFAULT 1); SELECT 5 AS z", "the default of y converts int to date implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to date.")]
    public void A_refused_conversion_is_named_with_its_types_and_what_to_write(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", Variables + body, "Latin1_General_100_CI_AS", 170, Halves);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    private const string Halves = """
        CREATE FUNCTION dbo.half(@x int) RETURNS int AS BEGIN RETURN @x / 2; END;
        GO
        CREATE FUNCTION dbo.halves(@x int) RETURNS TABLE AS RETURN SELECT @x / 2 AS z;
        """;

    // Two values of one type of no published rank, one of them not as it was declared, or of another number of dimensions.
    [Theory]
    [InlineData("DECLARE @w vector(3); INSERT INTO @t (i) SELECT @w UNION ALL SELECT ISNULL(@w, @w)", "206")]
    [InlineData("DECLARE @j json; INSERT INTO @t (i) SELECT @j UNION ALL SELECT ISNULL(@j, @j)", "206")]
    [InlineData("DECLARE @w vector(3), @j json; INSERT INTO @t (i) SELECT @w UNION ALL (SELECT @j UNION ALL SELECT @w)", "206")]
    [InlineData("DECLARE @w vector(3), @y vector(5); DECLARE @o TABLE (w vector(3)); INSERT INTO @o (w) VALUES (@w), (@y)", null)]
    [InlineData("DECLARE @w vector(3); SELECT 5 AS z WHERE COALESCE(@w, ISNULL(@w, @w)) = 1", "402")]
    public void Values_of_one_type_of_no_published_rank_are_of_that_type(string body, string? error)
    {
        var refused = Refusals(InKind("procedure", "", $"{Variables}{body}", "Latin1_General_100_CI_AS", 170).Outcome);

        Assert.Equal(error, refused.Count == 0 ? null : Assert.Single(refused).Message.Split("(error ")[1].Split(')')[0]);
    }

    [Theory]
    [InlineData("SET @n = '1'")]
    [InlineData("SET @v = 1")]
    [InlineData("SET @v = NULL")]
    [InlineData("SET @s = 'a'")]
    [InlineData("RETURN 1")]
    // Three values together are a datetime, though 1 and a date alone are refused: in one CASE, and in one chain of UNION ALL.
    [InlineData("SELECT COALESCE(1, @d, @g) AS z")]
    [InlineData("SELECT 1 AS z UNION ALL (SELECT @d UNION ALL SELECT @g)")]
    [InlineData("(SELECT 1 AS z UNION ALL SELECT @d) UNION ALL SELECT @g")]
    // The server takes INTERSECT before UNION ALL, and the parser doesn't.
    [InlineData("SELECT 1 AS z UNION ALL SELECT @d INTERSECT SELECT @g")]
    // What is stored is what the rows take together, an int.
    [InlineData("INSERT INTO @t (v) VALUES (1), ('2')")]
    // Or a string, of a vector and a string.
    [InlineData("INSERT INTO @t (i) VALUES (CAST(NULL AS vector(3))), ('2')")]
    [InlineData("INSERT INTO @t (i) SELECT '2' UNION ALL SELECT CAST(NULL AS vector(3))")]
    // A column of nothing but NULL, which the server takes as NULL.
    [InlineData("INSERT INTO @t (x) SELECT q.a FROM (SELECT NULL AS a) AS q")]
    // An argument of EXEC is converted when it runs.
    [InlineData("EXEC dbo.other @x = @g")]
    // A temporary table's INSERT waits until it runs.
    [InlineData("CREATE TABLE #q (i int); INSERT INTO #q (i) VALUES (@g)")]
    public void A_conversion_the_server_makes_or_leaves_until_it_runs_refuses_nothing(string body)
    {
        var (outcome, _) = InKind("procedure", "", $"{Variables}{body}", "Latin1_General_100_CI_AS", 170, "CREATE PROCEDURE dbo.other @x int AS SELECT 1 AS z;");

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    // An INSERT whose columns aren't all known, or aren't as many as the values, has an error of its own first; so has a column that
    // can't be written or is written again before the conversion.
    [InlineData("INSERT INTO @t (i, nowhere) VALUES (@g, 1)")]
    [InlineData("INSERT INTO @t (i, k) SELECT @g")]
    [InlineData("INSERT INTO @t (k, k) VALUES (1, @g)")]
    [InlineData("DECLARE @u TABLE (c AS (1), i int); INSERT INTO @u (c, i) VALUES (1, @g)")]
    [InlineData("DECLARE @u TABLE (id int IDENTITY, i int); UPDATE @u SET id = @g")]
    [InlineData("DECLARE @u TABLE (id int IDENTITY, i int); INSERT INTO @u (id, i) VALUES (1, @g)")]
    [InlineData("DECLARE @u TABLE (r rowversion, i int); INSERT INTO @u (r, i) VALUES (1, @g)")]
    [InlineData("SELECT dbo.half(@g, 1) AS z")]
    // The function isn't surely created (decision 0260), and then the procedure is.
    [InlineData("SELECT dbo.half(@g) AS z")]
    [InlineData("WITH c AS (SELECT 1 AS z UNION ALL SELECT @d FROM c) SELECT c.z FROM c")]
    public void A_conversion_after_another_error_isn_t_named_for_it(string body)
    {
        var (outcome, _) = InKind("procedure", "", $"{Variables}{body}", "Latin1_General_100_CI_AS", 170, Halves);

        Assert.DoesNotContain(Refusals(outcome), w => w.Message.Contains("converts", StringComparison.Ordinal));
    }

    [Fact]
    public void A_value_beside_one_whose_type_is_not_known_is_not_said_to_be_refused()
    {
        // The three may be of a type both the others convert to, as a datetime is.
        var (outcome, _) = InKind("procedure", "", $"{Variables}SELECT COALESCE(1, @d, PARSENAME(N'a', 1)) AS z", "Latin1_General_100_CI_AS", 170);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    // A value is stored once every SET clause is bound, so after a refused operator in a later one, and before the OUTPUT; the column set
    // twice is found in its turn among them.
    [InlineData("UPDATE @t SET i = @g, k = @f % 2", "402")]
    [InlineData("UPDATE @t SET @n = @g, k = @f % 2", "257")]
    [InlineData("UPDATE @t SET i = @g OUTPUT @f % 2 AS z", "257")]
    [InlineData("UPDATE @t SET i = @g, i = 1", "257")]
    [InlineData("UPDATE @t SET i = 1, i = @g", "264")]
    [InlineData("INSERT INTO @t (i, k) VALUES (@g, @f % 2)", "402")]
    [InlineData("INSERT TOP (@f % 2) INTO @t (i) VALUES (@g)", "402")]
    [InlineData("INSERT INTO @t (i) OUTPUT @f % 2 AS z VALUES (@g)", "257")]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET i = @g WHEN NOT MATCHED THEN INSERT (k) VALUES (@f % 2);", "402")]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET i = @g OUTPUT @f % 2 AS z;", "257")]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET @n = @g, k = @f % 2;", "402")]
    [InlineData("SELECT ISNULL(@n, @g) AS z, @f % 2 AS y", "257")]
    [InlineData("SELECT 1 AS z UNION ALL SELECT @d WHERE @f % 2 = 1", "402")]
    public void Of_a_refused_conversion_and_another_refusal_the_server_s_first_is_named(string body, string error)
    {
        var (outcome, _) = InKind("procedure", "", $"{Variables}{body}", "Latin1_General_100_CI_AS", 170);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("view", "SELECT ISNULL(1, GETDATE()) AS z")]
    [InlineData("inline", "SELECT ISNULL(1, GETDATE()) AS z")]
    [InlineData("multi", "SELECT GETDATE() AS z")]
    [InlineData("scalar", "SELECT GETDATE() AS z")]
    [InlineData("trigger", "DECLARE @n int = GETDATE()")]
    [InlineData("procedure", "SELECT ISNULL(1, GETDATE()) AS z")]
    public void A_refused_conversion_refuses_each_kind_of_module(string kind, string query)
    {
        var (outcome, _) = InKind(kind, "", query, "Latin1_General_100_CI_AS", 170);

        Assert.Contains("(error 257)", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE FUNCTION dbo.q(@a int, @b date = 1) RETURNS TABLE AS RETURN SELECT 1 AS z;", "the default of @b converts int to date")]
    [InlineData("CREATE PROCEDURE dbo.q @b varbinary(9) = word AS SELECT 1 AS z;", "the default of @b converts nvarchar to varbinary(9)")]
    [InlineData("CREATE FUNCTION dbo.q() RETURNS date AS BEGIN RETURN 1; END;", "RETURN 1 converts int to date")]
    [InlineData("CREATE FUNCTION dbo.q() RETURNS @r TABLE (z int DEFAULT GETDATE()) AS BEGIN RETURN; END;", "the default of z converts datetime to int")]
    [InlineData("CREATE FUNCTION dbo.q(@b date = NULL) RETURNS date AS BEGIN RETURN '2020-01-01'; END;", null)]
    public void A_default_or_a_return_its_type_cannot_take_refuses_the_module(string definition, string? refused)
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, definition);

        if (refused is null)
            Assert.Empty(Refusals(outcome));
        else
            Assert.StartsWith($"dbo.q: {refused} implicitly", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(90, false)]
    [InlineData(100, true)]
    [InlineData(170, true)]
    [InlineData(180, false)]
    [InlineData(null, true)]
    public void A_conversion_is_refused_at_the_levels_it_was_observed_at(int? level, bool refused)
    {
        var (outcome, _) = InKind("procedure", "", $"{Variables}SET @n = @g; SELECT 5 AS z", "Latin1_General_100_CI_AS", level);

        Assert.Equal(refused ? 1 : 0, Refusals(outcome).Count);
    }

    [Fact]
    public void A_table_whose_default_its_column_cannot_take_is_not_there_for_a_module_to_be_surely_refused_over()
    {
        // The INSERT waits until it runs where dbo.q isn't there, so the procedure may be created, and the table is what is warned of.
        const string insert = "INSERT INTO dbo.q (i) VALUES (GETDATE()); SELECT 5 AS z";
        foreach (var (table, warned) in new[] { ("CREATE TABLE dbo.q (i int, d date DEFAULT 1);", false), ("CREATE TABLE dbo.q (i int, d datetime DEFAULT 1);", true) })
        {
            var (outcome, _) = InKind("procedure", "", insert, "Latin1_General_100_CI_AS", 170, table);

            Assert.Equal(warned, !Assert.Single(Refusals(outcome)).Message.StartsWith("dbo.q: ", StringComparison.Ordinal));
            Assert.Null(outcome.Expected().Objects[0].Results);
        }
    }

    [Theory]
    [InlineData("INSERT INTO @t (i, k, [i ]) VALUES (1, 2, 3)", "the INSERT names the column i  twice, which SQL Server refuses (error 264)")]
    [InlineData("INSERT INTO @t (i, i) SELECT @g, 1", "the INSERT's value for i converts datetime to int implicitly, which SQL Server refuses (error 257)")]
    [InlineData("INSERT INTO @t (i, i, k) VALUES (1, 2, @g)", "the INSERT names the column i twice, which SQL Server refuses (error 264)")]
    [InlineData("DELETE FROM @t OUTPUT 1, 2 INTO @t (i, i)", "the OUTPUT INTO names the column i twice, which SQL Server refuses (error 264)")]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET k = @g WHEN NOT MATCHED THEN INSERT (i, i) VALUES (@g, 2);", "the MERGE's INSERT names the column i twice, which SQL Server refuses (error 264)")]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET k = 1, k = 2 WHEN NOT MATCHED THEN INSERT (i, i) VALUES (1, 2);", "the MERGE's INSERT names the column i twice, which SQL Server refuses (error 264)")]
    [InlineData("MERGE @t AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN MATCHED THEN UPDATE SET k = 1, k = 2 WHEN NOT MATCHED THEN INSERT (i) VALUES (@f % 2);", "k = 1 and k = 2 both set the column k, which SQL Server refuses (error 264)")]
    [InlineData("DECLARE @w TABLE (a int, b AS a + 1); INSERT INTO @w (a, a, b) VALUES (1, 2, 3)", "the INSERT names the column a twice, which SQL Server refuses (error 264)")]
    [InlineData("DECLARE @w TABLE (a int, r rowversion); INSERT INTO @w (a, a, r) VALUES (1, 2, 3)", "the INSERT names the column a twice, which SQL Server refuses (error 264)")]
    [InlineData("WITH q AS (SELECT i FROM @t) INSERT INTO q (i, i) VALUES (1, 2)", "the INSERT names the column i twice, which SQL Server refuses (error 264)")]
    [InlineData("DELETE FROM @t OUTPUT 1, @g INTO @t (i, i)", "the OUTPUT INTO names the column i twice, which SQL Server refuses (error 264)")]
    public void A_column_named_twice_in_a_list_refuses_the_module_in_its_place(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", $"{Variables}{body}", "Latin1_General_100_CI_AS", 170);

        Assert.StartsWith($"{reader}: {message}, so the procedure cannot be created; ", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("INSERT INTO @t (i, i) DEFAULT VALUES")]
    [InlineData("INSERT INTO @t (i, i) SELECT 1")]
    [InlineData("INSERT INTO @t (i, i) SELECT 1 UNION ALL SELECT 2")]
    [InlineData("INSERT INTO @t (i, i) VALUES (1, 2, 3)")]
    [InlineData("CREATE TABLE #q (i int); INSERT INTO #q (i, i) VALUES (1, 2)")]
    [InlineData("CREATE TABLE #q (i int); DELETE FROM @t OUTPUT 1, 2 INTO #q (i, i)")]
    [InlineData("INSERT INTO @t (i, k) VALUES (1, 2)")]
    [InlineData("INSERT INTO @t (i, i) SELECT * FROM @t")]
    [InlineData("INSERT INTO @t (i, i) SELECT t.* FROM @t AS t")]
    [InlineData("INSERT INTO @t (i, i) SELECT *, 1 FROM @t")]
    [InlineData("DELETE FROM @t OUTPUT deleted.*, 1 INTO @t (i, i)")]
    [InlineData("DELETE FROM @t OUTPUT 1 INTO @t (i, i)")]
    [InlineData("DELETE FROM @t OUTPUT 1, 2, 3 INTO @t (i, i)")]
    [InlineData("DELETE FROM @t OUTPUT deleted.* INTO @t (i, i)")]
    [InlineData("DECLARE @w TABLE (a int IDENTITY, b int); INSERT INTO @w (b, b, a) VALUES (1, 2, 3)")]
    [InlineData("DECLARE @w TABLE (a int IDENTITY, b int); DELETE FROM @t OUTPUT 1, 2, 3 INTO @w (b, a, b)")]
    [InlineData("DECLARE @w TABLE (a int IDENTITY, b int); MERGE @w AS t USING (SELECT 1 AS k) AS s ON t.b = s.k WHEN NOT MATCHED THEN INSERT (b, b, a) VALUES (1, 2, 3);")]
    [InlineData("DECLARE @w TABLE (a int, b AS a + 1); INSERT INTO @w (a, b, a) VALUES (1, 2, 3)")]
    [InlineData("DECLARE @w TABLE (a int, b AS a + 1); INSERT INTO @w (b, a, b) VALUES (1, 2, 3)")]
    [InlineData("DECLARE @w TABLE (a int, b AS a + 1); DELETE FROM @t OUTPUT 1, 2, 3 INTO @w (a, b, a)")]
    [InlineData("DECLARE @w TABLE (a int, r rowversion); INSERT INTO @w (a, r, a) VALUES (1, 2, 3)")]
    [InlineData("INSERT INTO @t (i, i, nope) VALUES (1, 2, 3)")]
    public void A_list_the_server_takes_or_refuses_for_another_error_first_is_not_said_to_name_a_column_twice(string body) =>
        Assert.Empty(Refusals(InKind("procedure", "", $"{Variables}{body}", "Latin1_General_100_CI_AS", 170).Outcome));

    [Fact]
    public void A_cte_named_as_a_table_is_not_taken_for_the_table_written() =>
        Assert.Contains(
            "which are both the column i of one table",
            Assert.Single(Refusals(InKind("procedure", "", "WITH q AS (SELECT i, i AS k FROM dbo.q) INSERT INTO q (i, k) VALUES (1, 2)", "Latin1_General_100_CI_AS", 170, "CREATE TABLE dbo.q (i int, k int);").Outcome)).Message,
            StringComparison.Ordinal);

    [Theory]
    [InlineData("INSERT INTO #q (i, i) VALUES (1, 2)")]
    [InlineData("DELETE FROM #q OUTPUT 1, 2 INTO #q (i, i)")]
    [InlineData("MERGE #q AS t USING (SELECT 1 AS k) AS s ON t.i = s.k WHEN NOT MATCHED THEN INSERT (i, i) VALUES (1, 2);")]
    public void A_temporary_table_s_column_named_twice_is_found_only_when_the_statement_runs_so_no_call_ends_well(string write)
    {
        var doc = InKind("procedure", "", $"CREATE TABLE #q (i int); SELECT 5 AS z; {write}", "Latin1_General_100_CI_AS", 170).Outcome.Expected();

        Assert.Empty(doc.Unknowns);
        Assert.Empty(IrNavigation.Results(doc));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    public void At_a_level_not_observed_a_column_named_twice_in_a_list_is_not_warned_of(int level) =>
        Assert.Empty(Refusals(InKind("procedure", "", $"{Variables}INSERT INTO @t (i, i) VALUES (1, 2)", "Latin1_General_100_CI_AS", level).Outcome));

    [Theory]
    [InlineData("INSERT INTO @u (r\u00e9sum\u00e9, resume) VALUES (1, 2)", "the INSERT")]
    [InlineData("DELETE FROM @u OUTPUT 1, 2 INTO @u (r\u00e9sum\u00e9, resume)", "the OUTPUT INTO")]
    [InlineData("MERGE @u AS t USING (SELECT 1 AS k) AS s ON t.k = s.k WHEN NOT MATCHED THEN INSERT (r\u00e9sum\u00e9, resume) VALUES (1, 2);", "the MERGE's INSERT")]
    [InlineData("INSERT INTO @u (r\u00e9sum\u00e9, k, R\u00e9sum\u00e9) VALUES (1, 2, 3)", "the INSERT", "R\u00e9sum\u00e9")]
    public void Two_names_the_collation_may_take_for_one_leave_the_module_unknown_without_a_warning(string write, string what, string second = "resume")
    {
        var (outcome, _) = InKind("procedure", "", $"DECLARE @u TABLE (k int, r\u00e9sum\u00e9 int{(second == "resume" ? ", resume int" : "")}); {write}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170);
        var doc = outcome.Expected();

        Assert.Empty(Refusals(outcome));
        Assert.Contains($"{what} names r\u00e9sum\u00e9 and {second}, which may be one column, as the server's collation", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }
}

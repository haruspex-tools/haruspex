using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A compound assignment to a column, <c>UPDATE … SET c op= e</c>, is <c>c = c op (e)</c> stored as an UPDATE stores a value, in
/// the column's type and collation, where <c>c</c> is the target's column even when another source of a join has one of that
/// name. A variable set beside it, <c>SET @v = c op= e</c> or <c>SET @v = c = e</c>, takes the value the column stores, and a
/// module doing either is not created unless the variable's type holds every value of the column's. Each family below has a
/// case that fails or is refused. The same at compatibility levels 160 and 170. Inference types the column's form as its
/// written-out form (CompoundAssignmentTests; decision 0227). Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class ColumnCompoundAssignmentObservationTests(SqlServerFixture server)
{
    private static readonly int[] Levels = [160, 170];
    private static readonly string[] RefusedBitwise = ["f &= 1", "d |= 1", "i &= 1.0", "f %= 2", "i ||= 1"];
    private static readonly string[] MergedWithAVariable = ["@v = n += src.n", "@v = n = n + src.n"];

    /// <summary>Bodies that set one column twice, each refused at CREATE (264), after a RETURN too.</summary>
    private static readonly string[] SetTwice =
    [
        "RETURN; UPDATE dbo.obs_twice SET i = 1, i = 2;",
        "DECLARE @v int; RETURN; UPDATE dbo.obs_twice SET @v = i += 1, i += 2;",
        "RETURN; UPDATE dbo.obs_twice SET obs_twice.i = 1, i += 2;",
        "DECLARE @t TABLE (i int); RETURN; UPDATE @t SET i += 1, i = 2;",
        "RETURN; MERGE dbo.obs_twice AS t USING (SELECT 1 AS i) AS s ON t.i = s.i WHEN MATCHED THEN UPDATE SET i += 1, i = 3;",
    ];

    /// <summary>
    /// Runs <paramref name="check"/> at each level, in a database of the test's own, handing it a function that runs one batch
    /// and gives what its result sets hold, <c>a,b: 1,2</c>, or the number of the error that fails it before any.
    /// </summary>
    private async Task AtEachLevel(Func<Func<string, Task<string>>, Task> check)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var level in server.Levels([.. Levels]))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var connection = await scratch.OpenAsync(token);
            async Task<string> Outcome(string sql)
            {
                await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Observation tests' own batches.
                command.CommandText = "SET NOCOUNT ON;\n" + sql;
#pragma warning restore CA2100
                var outcome = await ObservedCall.Read(command, errorsAsMessages: false, token);
                return outcome is { Error: { } error, Sets.Count: 0 } ? error.ToString(CultureInfo.InvariantCulture) : outcome.ToString();
            }

            try
            {
                await check(Outcome);
            }
            catch (Xunit.Sdk.XunitException e)
            {
                throw new Xunit.Sdk.XunitException($"At compatibility level {level}: {e.Message}");
            }
        }
    }

    [Fact]
    public async Task Arithmetic_on_a_column_is_its_operation_stored_in_the_column_s_type() => await AtEachLevel(async outcome =>
    {
        // numeric 2.5 truncated to int, the right side one operand, decimal(10,5) rounded to two places.
        Assert.Equal("i,j,d,e,m: 2,10,1.67,0.33,0.3333", await outcome("""
            CREATE TABLE #a (i int NULL, j int NOT NULL, d decimal(5,2) NULL, e decimal(5,2) NULL, m money NULL);
            INSERT INTO #a VALUES (1, 10, 1.25, 1, 1);
            UPDATE #a SET i += 1.5, j -= 1 - 1, d *= 1.333, e /= 3, m /= 3 OUTPUT inserted.i, inserted.j, inserted.d, inserted.e, inserted.m;
            DROP TABLE #a;
            """));

        // OUTPUT's columns are the columns' own types.
        Assert.Equal("t: int;decimal(5,2)", await outcome("""
            CREATE TABLE dbo.obs_arith (i int NULL, d decimal(5,2) NULL);
            SELECT system_type_name AS t FROM sys.dm_exec_describe_first_result_set(N'UPDATE dbo.obs_arith SET i += 1.5, d *= 1.333 OUTPUT inserted.i, inserted.d', NULL, 0) ORDER BY column_ordinal;
            DROP TABLE dbo.obs_arith;
            """));

        // The operation is int; only storing it in tinyint and smallint overflows. Then the operation itself.
        const string table = "DROP TABLE IF EXISTS #b; CREATE TABLE #b (t tinyint NULL, s smallint NULL, i int NULL, d decimal(5,2) NULL); INSERT INTO #b VALUES (250, 200, 2147483647, 999.99);\n";
        Assert.Equal("220", await outcome(table + "UPDATE #b SET t += 10 OUTPUT inserted.t;"));
        Assert.Equal("220", await outcome(table + "UPDATE #b SET s *= 200 OUTPUT inserted.s;"));
        Assert.Equal("8115", await outcome(table + "UPDATE #b SET i += 1 OUTPUT inserted.i;"));
        Assert.Equal("8115", await outcome(table + "UPDATE #b SET d += 1 OUTPUT inserted.d;"));
        Assert.Equal("8134", await outcome(table + "UPDATE #b SET i /= 0 OUTPUT inserted.i;"));
        Assert.Equal("8134", await outcome(table + "UPDATE #b SET i %= 0 OUTPUT inserted.i;"));

        // With ANSI_WARNINGS and ARITHABORT off, each is stored as NULL.
        Assert.Equal("t,s,i,d: null,null,null,null", await outcome(table + """
            SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
            UPDATE #b SET t += 10, s *= 200, i += 1, d += 1 OUTPUT inserted.t, inserted.s, inserted.i, inserted.d;
            SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            DROP TABLE #b;
            """));

        // datetime adds a day; date and datetime2 refuse an int.
        const string dates = "DROP TABLE IF EXISTS #d; CREATE TABLE #d (dt datetime, d date, d2 datetime2); INSERT INTO #d VALUES ('20260101', '20260101', '20260101');\n";
        Assert.Equal("dt: 2026-01-02", await outcome(dates + "UPDATE #d SET dt += 1 OUTPUT CONVERT(varchar(10), inserted.dt, 23) AS dt;"));
        Assert.Equal("206", await outcome(dates + "UPDATE #d SET d += 1 OUTPUT inserted.d;"));
        Assert.Equal("206", await outcome(dates + "UPDATE #d SET d2 += 1 OUTPUT inserted.d2;"));
    });

    [Fact]
    public async Task A_null_column_or_operand_stores_null_but_string_plus_with_concat_null_yields_null_off() => await AtEachLevel(async outcome =>
    {
        Assert.Equal("i,s: 2,xa;null,null", Sorted(await outcome("""
            CREATE TABLE #c (k int, i int NULL, s varchar(10) NULL);
            INSERT INTO #c VALUES (1, NULL, NULL), (2, 1, 'x');
            UPDATE #c SET i += 1, s += 'a' OUTPUT inserted.i, inserted.s;
            DROP TABLE #c;
            """)));
        Assert.Equal("i,j: null,null", await outcome("""
            CREATE TABLE #c (i int NULL, j int NULL);
            INSERT INTO #c VALUES (1, 1);
            UPDATE #c SET i += NULL, j += CAST(NULL AS int) OUTPUT inserted.i, inserted.j;
            DROP TABLE #c;
            """));

        // As + is: the other string kept. || is NULL under either setting.
        Assert.Equal("s,t: a,x", await outcome("""
            CREATE TABLE #c (s varchar(10) NULL, t varchar(10) NULL);
            INSERT INTO #c VALUES (NULL, 'x');
            SET CONCAT_NULL_YIELDS_NULL OFF;
            UPDATE #c SET s += 'a', t += CAST(NULL AS varchar(1)) OUTPUT inserted.s, inserted.t;
            SET CONCAT_NULL_YIELDS_NULL ON;
            DROP TABLE #c;
            """));
        if (server.Has(ServerFeature.DoubleBarAssignment))
        {
            Assert.Equal("u: null", await outcome("""
                CREATE TABLE #c (u varchar(10) NULL);
                INSERT INTO #c VALUES (NULL);
                SET CONCAT_NULL_YIELDS_NULL OFF;
                UPDATE #c SET u ||= 'a' OUTPUT inserted.u;
                SET CONCAT_NULL_YIELDS_NULL ON;
                DROP TABLE #c;
                """));
        }
    });

    [Fact]
    public async Task A_string_is_stored_as_an_update_stores_it_in_the_column_s_collation() => await AtEachLevel(async outcome =>
    {
        const string table = "DROP TABLE IF EXISTS #s; CREATE TABLE #s (v varchar(5) NULL, c char(5) NULL, n nvarchar(5) NULL, w varchar(10) NULL, x varchar(2) NULL); INSERT INTO #s VALUES ('abc', 'ab', N'é', 'a', '99');\n";

        // Too long for the column is an error, where a variable is cut without one; with ANSI_WARNINGS off it is cut.
        Assert.Equal("2628", await outcome(table + "UPDATE #s SET v += 'dense' OUTPUT inserted.v;"));
        Assert.Equal("2628", await outcome(table + "UPDATE #s SET c += 'c' OUTPUT inserted.c;"));
        Assert.Equal("v: abcde", await outcome(table + "SET ANSI_WARNINGS OFF; UPDATE #s SET v += 'dense' OUTPUT inserted.v; SET ANSI_WARNINGS ON;"));

        // Kept in nvarchar; converted to the code page in varchar.
        Assert.Equal("n,w: éΩ,aO", await outcome(table + "UPDATE #s SET n += N'Ω', w += N'Ω' OUTPUT inserted.n, inserted.w;"));

        // A string + a number is the number: 100 stored in varchar(2) is *, and a string that isn't one fails.
        Assert.Equal("x: *", await outcome(table + "UPDATE #s SET x += 1 OUTPUT inserted.x;"));
        Assert.Equal("245", await outcome(table + "UPDATE #s SET x = 'a'; UPDATE #s SET x += 1 OUTPUT inserted.x;"));

        // The column's collation, not the operand's.
        Assert.Equal("s,how: aB,cs", await outcome("""
            CREATE TABLE #k (s varchar(10) COLLATE Latin1_General_CS_AS NULL);
            INSERT INTO #k VALUES ('a');
            UPDATE #k SET s += 'B' COLLATE Latin1_General_CI_AS OUTPUT inserted.s, CASE WHEN inserted.s = 'AB' THEN 'ci' ELSE 'cs' END AS how;
            DROP TABLE #k;
            """));

        // max is not cut; || joins strings and binary values.
        const string joined = "DROP TABLE IF EXISTS #j; CREATE TABLE #j (m varchar(max) NULL, w varchar(10) NULL, b varbinary(4) NULL); INSERT INTO #j VALUES ('a', 'a', 0x0C);\n";
        Assert.Equal("m: 9001", await outcome(joined + "UPDATE #j SET m += REPLICATE(CAST('z' AS varchar(max)), 9000) OUTPUT DATALENGTH(inserted.m) AS m;"));
        if (server.Has(ServerFeature.DoubleBarAssignment))
        {
            Assert.Equal("m,w,b: 9002,abc,0x0C01", await outcome(joined + """
                UPDATE #j SET m += REPLICATE(CAST('z' AS varchar(max)), 9000);
                UPDATE #j SET m ||= 'q', w ||= 'bc', b ||= 0x01 OUTPUT DATALENGTH(inserted.m) AS m, inserted.w, CONVERT(varchar(10), inserted.b, 1) AS b;
                """));
        }
    });

    [Fact]
    public async Task Bitwise_operators_on_a_column_accept_and_refuse_what_their_operators_do() => await AtEachLevel(async outcome =>
    {
        const string table = "DROP TABLE IF EXISTS #t; CREATE TABLE #t (bt bit NULL, ti tinyint NULL, bi bigint NULL, i int NULL, f float NULL, d decimal(5,2) NULL, v varchar(5) NULL, b varbinary(4) NULL, bn binary(1) NULL); INSERT INTO #t VALUES (0, 15, 5, 5, 1, 1, '1', 0x0C, 0x07);\n";
        Assert.Equal("a,b,c: 1,0,1", await outcome(table + """
            DECLARE @a bit, @b bit;
            UPDATE #t SET @a = bt |= 2; UPDATE #t SET @b = bt &= 2;
            UPDATE #t SET bt += 1 OUTPUT CAST(@a AS int) AS a, CAST(@b AS int) AS b, CAST(inserted.bt AS int) AS c;
            """));
        Assert.Equal("ti,bi,v,i,b,bn: 15,-6,1,1,0x0000000F,0x03", await outcome(table +
            "UPDATE #t SET ti &= -1, bi ^= -1, v |= 1, i &= '1', b |= 3, bn &= 3 OUTPUT inserted.ti, inserted.bi, inserted.v, inserted.i, CONVERT(varchar(10), inserted.b, 1) AS b, CONVERT(varchar(4), inserted.bn, 1) AS bn;"));
        Assert.Equal("d,bt: 1.00,null", await outcome(table + "UPDATE #t SET d %= 2, bt ^= NULL OUTPUT inserted.d, CAST(inserted.bt AS int) AS bt;"));
        Assert.Equal("220", await outcome(table + "UPDATE #t SET ti |= 256 OUTPUT inserted.ti;"));
        Assert.Equal("8115", await outcome(table + "UPDATE #t SET i |= CAST(4294967296 AS bigint) OUTPUT inserted.i;"));

        // Refused when the batch is compiled: the pairs &, |, ^, % and || refuse.
        foreach (var refused in RefusedBitwise)
            Assert.Equal((refused, server.OrRefused(refused, "402", "")), (refused, await outcome(table + $"UPDATE #t SET {refused};")));
    });

    [Fact]
    public async Task The_column_read_is_the_target_s_and_every_clause_reads_the_row_before_the_update() => await AtEachLevel(async outcome =>
    {
        // Both have n: n += 1 reads and writes #t1.n, where the written-out n = n + 1 is ambiguous.
        const string join = "DROP TABLE IF EXISTS #t1, #u1; CREATE TABLE #t1 (k int, n int); CREATE TABLE #u1 (k int, n int); INSERT INTO #t1 VALUES (1, 1); INSERT INTO #u1 VALUES (1, 100);\n";
        Assert.Equal("n: 2", await outcome(join + "UPDATE #t1 SET n += 1 OUTPUT inserted.n FROM #t1 JOIN #u1 ON #t1.k = #u1.k;"));
        Assert.Equal("n: 101", await outcome(join + "UPDATE x SET n += y.n OUTPUT inserted.n FROM #t1 AS x JOIN #u1 AS y ON x.k = y.k;"));
        Assert.Equal("209", await outcome(join + "UPDATE #t1 SET n = n + 1 FROM #t1 JOIN #u1 ON #t1.k = #u1.k;"));

        // The old n, in m's clause after and before n's own.
        const string row = "DROP TABLE IF EXISTS #q; CREATE TABLE #q (n int, m int); INSERT INTO #q VALUES (1, 0);\n";
        Assert.Equal("n,m: 2,101", await outcome(row + "UPDATE #q SET n += 1, m = n + 100 OUTPUT inserted.n, inserted.m;"));
        Assert.Equal("n,m: 10,1", await outcome(row + "UPDATE #q SET m += n, n *= 10 OUTPUT inserted.n, inserted.m;"));

        // One column twice, a computed column and an identity column are refused.
        Assert.Equal("264", await outcome(row + "UPDATE #q SET n += 1, n += 2;"));
        const string computed = "DROP TABLE IF EXISTS #r; CREATE TABLE #r (id int IDENTITY, n int, c AS n + 1); INSERT INTO #r (n) VALUES (1);\n";
        Assert.Equal("271", await outcome(computed + "UPDATE #r SET c += 1;"));
        Assert.Equal("8102", await outcome(computed + "UPDATE #r SET id += 1;"));
    });

    [Fact]
    public async Task A_merge_s_update_action_applies_it_but_refuses_a_variable_set_with_a_column() => await AtEachLevel(async outcome =>
    {
        const string table = "DROP TABLE IF EXISTS #m; CREATE TABLE #m (k int, n int NULL, s varchar(3)); INSERT INTO #m VALUES (1, 1, 'a');\n";
        Assert.Equal("action,n,s,before: UPDATE,3,ab,1", await outcome(table + """
            MERGE #m AS t USING (VALUES (1, 2)) AS src (k, n) ON t.k = src.k
            WHEN MATCHED THEN UPDATE SET n += src.n, s += 'b' OUTPUT $action AS action, inserted.n, inserted.s, deleted.n AS before;
            """));

        // Both forms of a variable set with a column.
        foreach (var assignment in MergedWithAVariable)
        {
            Assert.Equal((assignment, "10723"), (assignment, await outcome(table + $"""
                DECLARE @v int = 0;
                MERGE #m AS t USING (VALUES (1, 2)) AS src (k, n) ON t.k = src.k WHEN MATCHED THEN UPDATE SET {assignment};
                """)));
        }
    });

    [Fact]
    public async Task A_variable_set_with_a_column_takes_the_value_the_column_stores() => await AtEachLevel(async outcome =>
    {
        // The last row's new value, of each form.
        Assert.Equal("v,u: 3,13", await outcome("""
            CREATE TABLE #w (n int NULL, m int NULL);
            INSERT INTO #w VALUES (1, 10), (2, 20);
            DECLARE @v int = -1, @u int = -1;
            UPDATE #w SET @v = n += 1 WHERE m = 20;
            UPDATE #w SET @u = n = n + 10 WHERE m = 20;
            SELECT @v AS v, @u AS u;
            DROP TABLE #w;
            """));

        // Over a row whose n is NULL, NULL; over none, the value before.
        Assert.Equal("v,u: null,7", await outcome("""
            CREATE TABLE #w (n int NULL);
            INSERT INTO #w VALUES (NULL);
            DECLARE @v int = -1, @u int = 7;
            UPDATE #w SET @v = n += 1;
            UPDATE #w SET @u = n += 1 WHERE 1 = 0;
            SELECT @v AS v, @u AS u;
            DROP TABLE #w;
            """));

        // Cut, rounded or made NULL as the column stores it, then widened to the variable, which holds every value of the column's
        // type: the variable does not get the value it would have been given alone.
        Assert.Equal("w,x,e,f,t,s: abc,abc,1.670,1.230,null,null", await outcome("""
            CREATE TABLE #v (s varchar(3) NULL, s2 varchar(3) NULL, d decimal(5,2) NULL, d2 decimal(5,2) NULL, t tinyint NULL, n decimal(2,0) NULL, x tinyint NOT NULL);
            INSERT INTO #v VALUES ('ab', 'ab', 1.25, 1, 250, 1, 200);
            DECLARE @w varchar(10), @x varchar(10), @e decimal(6,3), @f decimal(6,3), @t tinyint, @s decimal(3,0) = 0;
            SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
            UPDATE #v SET @w = s += 'cake', @x = s2 = 'abcdef', @e = d *= 1.333, @f = d2 = 1.2345, @t = t += 10, @s = n = x;
            SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            SELECT @w AS w, @x AS x, @e AS e, @f AS f, @t AS t, @s AS s;
            DROP TABLE #v;
            """));
    });

    [Fact]
    public async Task A_procedure_setting_a_variable_with_a_column_it_can_not_hold_is_not_created() => await AtEachLevel(async outcome =>
    {
        await outcome("""
            DROP TABLE IF EXISTS dbo.obs_hold;
            CREATE TABLE dbo.obs_hold (n int NULL, s varchar(3) NULL, d decimal(5,2) NULL, b varbinary(3) NULL, f float NULL, mo money NULL,
                c char(3) NULL, m varchar(max) NULL, a varchar(3) COLLATE Latin1_General_CS_AS NULL, ns nvarchar(3) NULL,
                dd varchar(3) COLLATE DATABASE_DEFAULT NULL, t2 datetime2(7) NULL, tm time(7) NULL, r real NULL, nm numeric(5,2) NULL,
                x xml NULL, v sql_variant NULL, u uniqueidentifier NULL);
            """);

        // Refused at CREATE, by both forms: 425 for another base type, 426 for a shorter one, 4187 for fewer integer digits, places
        // or fractional seconds, 549 for another collation.
        foreach (var (variable, assignment, error) in new[]
        {
            ("decimal(5,2)", "@v = n += 1.5", 425), ("decimal(5,2)", "@v = n = n + 1.5", 425), ("bigint", "@v = n += 1", 425),
            ("numeric(5,2)", "@v = d -= 0", 425), ("real", "@v = f += 1", 425), ("smallmoney", "@v = mo += 1", 425),
            ("nvarchar(3)", "@v = s += 'c'", 425), ("varchar(3)", "@v = c += 'z'", 425),
            ("varchar(2)", "@v = s += 'c'", 426), ("varchar(2)", "@v = s = 'c'", 426), ("varbinary(1)", "@v = b ||= 0x02", 426),
            ("varchar(8000)", "@v = m += 'c'", 426),
            ("decimal(3,1)", "@v = d -= 0", 4187), ("decimal(3,1)", "@v = d = d", 4187),
            ("varchar(3)", "@v = a += 'c'", 549), ("varchar(3)", "@v = a = 'c'", 549),
            ("decimal(6,1)", "@v = d = d", 4187), ("decimal(5,3)", "@v = d = d", 4187), ("datetime2(3)", "@v = t2 = t2", 4187),
            ("time(0)", "@v = tm = tm", 4187), ("float(53)", "@v = r = r", 425), ("decimal(5,2)", "@v = nm = nm", 425),
            ("binary(3)", "@v = b = b", 425), ("nchar(3)", "@v = c = c", 425),
        })
        {
            var created = await outcome($"DROP PROCEDURE IF EXISTS dbo.obs_hold_p;\nEXEC (N'CREATE PROCEDURE dbo.obs_hold_p AS DECLARE @v {variable}; UPDATE dbo.obs_hold SET {assignment.Replace("'", "''", StringComparison.Ordinal)};');");
            Assert.Equal((variable, assignment, server.OrRefused(assignment, error.ToString(CultureInfo.InvariantCulture), "")), (variable, assignment, created));
        }

        // A table variable is checked at CREATE too.
        Assert.Equal("425", await outcome("DROP PROCEDURE IF EXISTS dbo.obs_hold_p;\nEXEC (N'CREATE PROCEDURE dbo.obs_hold_p AS DECLARE @t TABLE (n int); DECLARE @v decimal(5,2); UPDATE @t SET @v = n += 1;');"));

        // A temporary table the procedure creates is not, as its name is resolved when the statement runs: the procedure is
        // created, and a call fails there, after the results before it and without reaching CATCH; a call that doesn't reach it
        // succeeds.
        Assert.Equal("", await outcome("""
            DROP PROCEDURE IF EXISTS dbo.obs_hold_p;
            EXEC (N'CREATE PROCEDURE dbo.obs_hold_p @go bit AS
                CREATE TABLE #z (n int); INSERT INTO #z VALUES (1); DECLARE @v decimal(5,2);
                SELECT 1 AS first;
                BEGIN TRY IF @go = 1 UPDATE #z SET @v = n += 1; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH;
                SELECT 3 AS third;');
            """));
        Assert.Equal("first: 1 ! 425", await outcome("EXEC dbo.obs_hold_p @go = 1;"));
        Assert.Equal("first: 1 | third: 3", await outcome("EXEC dbo.obs_hold_p @go = 0;"));

        // Accepted: a longer string or binary value, max for anything, a decimal of more digits each side, more fractional seconds,
        // float(53) for float and real for float(24), sysname for nvarchar(3), DATABASE_DEFAULT, and the types that take no length.
        foreach (var (variable, assignment) in new[]
        {
            ("int", "@v = n += 1"), ("varchar(10)", "@v = s += 'c'"), ("varchar(max)", "@v = s = 'c'"), ("varchar(max)", "@v = m += 'c'"),
            ("varbinary(5)", "@v = b ||= 0x02"), ("decimal(6,3)", "@v = d *= 1.333"), ("float(53)", "@v = f += 1"), ("sysname", "@v = ns += N'c'"),
            ("decimal(7,2)", "@v = d = d"), ("datetime2", "@v = t2 = t2"), ("float(24)", "@v = r = r"), ("char(5)", "@v = c = c"),
            ("varchar(3)", "@v = dd += 'c'"), ("xml", "@v = x = x"), ("sql_variant", "@v = v = v"), ("uniqueidentifier", "@v = u = u"),
        })
        {
            var created = await outcome($"DROP PROCEDURE IF EXISTS dbo.obs_hold_p;\nEXEC (N'CREATE PROCEDURE dbo.obs_hold_p AS DECLARE @v {variable}; UPDATE dbo.obs_hold SET {assignment.Replace("'", "''", StringComparison.Ordinal)};');");
            Assert.Equal((variable, assignment, server.OrRefused(assignment, "", "")), (variable, assignment, created));
        }

        await outcome("DROP PROCEDURE IF EXISTS dbo.obs_hold_p; DROP TABLE dbo.obs_hold;");
    });

    [Fact]
    public async Task A_procedure_setting_a_column_twice_is_not_created() => await AtEachLevel(async outcome =>
    {
        await outcome("DROP TABLE IF EXISTS dbo.obs_twice; CREATE TABLE dbo.obs_twice (i int NULL);");

        // 264 at CREATE, after a RETURN too, in the plain form, the compound form, with a variable beside the column, qualified,
        // in a table variable and in a MERGE.
        foreach (var body in SetTwice)
        {
            var created = await outcome($"DROP PROCEDURE IF EXISTS dbo.obs_twice_p;\nEXEC (N'CREATE PROCEDURE dbo.obs_twice_p AS {body}');");
            Assert.Equal((body, "264"), (body, created));
        }

        // A temporary table the procedure creates is resolved when the statement runs: the call fails there, after the results
        // before it and without reaching CATCH.
        Assert.Equal("", await outcome("""
            DROP PROCEDURE IF EXISTS dbo.obs_twice_p;
            EXEC (N'CREATE PROCEDURE dbo.obs_twice_p AS
                CREATE TABLE #z (i int); INSERT INTO #z VALUES (1);
                SELECT 1 AS first;
                BEGIN TRY UPDATE #z SET i += 1, i += 2; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH;
                SELECT 3 AS third;');
            """));
        Assert.Equal("first: 1 ! 264", await outcome("EXEC dbo.obs_twice_p;"));

        await outcome("DROP PROCEDURE IF EXISTS dbo.obs_twice_p; DROP TABLE dbo.obs_twice;");
    });

    [Fact]
    public async Task A_procedure_setting_two_columns_whose_names_differ_only_in_accents_runs() => await AtEachLevel(async outcome =>
    {
        // A temporary table's names are resolved under tempdb's collation when the statement runs. Under an accent-sensitive one
        // résumé and resume are two columns: no 264, and the call runs to the end.
        Assert.Equal("sensitive: 1", await outcome("SELECT CASE WHEN CONVERT(nvarchar(128), DATABASEPROPERTYEX(N'tempdb', 'Collation')) LIKE N'%[_]AS%' THEN 1 ELSE 0 END AS sensitive;"));
        Assert.Equal("", await outcome("""
            DROP PROCEDURE IF EXISTS dbo.obs_accents_p;
            EXEC (N'CREATE PROCEDURE dbo.obs_accents_p AS
                CREATE TABLE #z (résumé int NULL, resume int NULL); INSERT INTO #z VALUES (0, 0);
                SELECT 1 AS first;
                UPDATE #z SET résumé = 1, resume = 2;
                SELECT résumé AS a, resume AS b FROM #z;');
            """));
        Assert.Equal("first: 1 | a,b: 1,2", await outcome("EXEC dbo.obs_accents_p;"));

        await outcome("DROP PROCEDURE dbo.obs_accents_p;");
    });

    [Fact]
    public async Task An_alias_type_is_its_base_type_to_a_variable_set_with_a_column() => await AtEachLevel(async outcome =>
    {
        await outcome("DROP TABLE IF EXISTS dbo.obs_alias; DROP TYPE IF EXISTS dbo.obs_amount;");
        await outcome("CREATE TYPE dbo.obs_amount FROM decimal(5,2);");
        Assert.Equal("a,b: 2.00,3.00", await outcome("""
            CREATE TABLE dbo.obs_alias (d dbo.obs_amount NULL);
            INSERT INTO dbo.obs_alias VALUES (1);
            DECLARE @a decimal(5,2), @b dbo.obs_amount;
            UPDATE dbo.obs_alias SET @a = d += 1;
            UPDATE dbo.obs_alias SET @b = d += 1;
            SELECT @a AS a, @b AS b;
            DROP TABLE dbo.obs_alias;
            """));
        await outcome("DROP TYPE dbo.obs_amount;");
    });

    /// <summary>A result's rows in order, for a statement whose rows come in no promised order.</summary>
    private static string Sorted(string outcome) => outcome.IndexOf(": ", StringComparison.Ordinal) is var colon and >= 0
        ? outcome[..(colon + 2)] + string.Join(";", outcome[(colon + 2)..].Split(';').Order(StringComparer.Ordinal))
        : outcome;
}

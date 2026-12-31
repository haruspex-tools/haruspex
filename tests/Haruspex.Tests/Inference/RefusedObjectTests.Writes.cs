using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// A value written through a view, an inline function, a CTE or a derived table that the table's column can't take: WrittenColumns (observed:
// RefusedWriteObservationTests).
public partial class RefusedObjectTests
{
    private const string Written = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, a int NULL, b varbinary(8) NULL);
        GO
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, z int NULL);
        GO
        CREATE TABLE dbo.summed (id int NOT NULL PRIMARY KEY, a int NULL, c AS a + 1);
        GO
        CREATE VIEW dbo.summed_v AS SELECT id, a, c FROM dbo.summed;
        GO
        CREATE VIEW dbo.kv (key_id, amount, half, bytes) AS SELECT k.id, k.a, k.a / 2, k.b FROM dbo.k AS k;
        GO
        CREATE VIEW dbo.kj AS SELECT k.a, k.b, o.z FROM dbo.k AS k JOIN dbo.o AS o ON o.id = k.id;
        GO
        CREATE VIEW dbo.k2n_instead AS SELECT a AS p, a AS q FROM dbo.k;
        GO
        CREATE TRIGGER dbo.k2n_t ON dbo.k2n_instead INSTEAD OF INSERT AS RETURN;
        GO
        CREATE VIEW dbo.kd AS SELECT DISTINCT k.a FROM dbo.k AS k;
        GO
        CREATE VIEW dbo.kd_first AS SELECT o.id, o.z FROM dbo.kd AS d JOIN dbo.o AS o ON o.id = d.a;
        GO
        CREATE VIEW dbo.kd_second AS SELECT o.id, o.z FROM dbo.o AS o JOIN dbo.kd AS d ON o.id = d.a;
        GO
        CREATE VIEW dbo.k5 AS SELECT TOP (5) k.a FROM dbo.k AS k ORDER BY k.a;
        GO
        CREATE FUNCTION dbo.k5f() RETURNS TABLE AS RETURN SELECT k.a FROM dbo.k AS k ORDER BY k.a OFFSET 0 ROWS;
        GO
        CREATE VIEW dbo.kc AS SELECT k.a FROM dbo.k AS k WHERE k.a > 0 WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.kc_top AS SELECT TOP (5) k.a FROM dbo.k AS k WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.kc_page AS SELECT k.a FROM dbo.k AS k ORDER BY k.a OFFSET 0 ROWS WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.kc_over AS SELECT v.a FROM dbo.k5 AS v WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.kc_beside AS SELECT k.a FROM dbo.k AS k WHERE k.a IN (SELECT f.a FROM dbo.k5f() AS f) WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.over_kc_top AS SELECT v.a FROM dbo.kc_top AS v;
        GO
        CREATE VIEW dbo.top_over_kc AS SELECT TOP (5) v.a FROM dbo.kc AS v;
        GO
        CREATE VIEW dbo.k2n AS SELECT k.a AS p, k.a AS q FROM dbo.k AS k;
        GO
        CREATE SYNONYM dbo.ks FOR dbo.k;
        GO
        CREATE TABLE dbo.kt (id int NOT NULL PRIMARY KEY, a int NULL, s varchar(9) NULL, f datetime2 GENERATED ALWAYS AS ROW START NOT NULL, u datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (f, u)) WITH (SYSTEM_VERSIONING = ON);
        GO
        CREATE FUNCTION dbo.kf (@id int) RETURNS TABLE AS RETURN (SELECT k.a FROM dbo.k AS k WHERE k.id = @id);
        """;

    private const string Date = "CAST('2020-01-01' AS date)";

    /// <summary><see cref="Date"/> as a message shows it.</summary>
    private const string ShownDate = "CAST('…' AS date)";

    [Theory]
    [InlineData($"UPDATE dbo.kv SET amount = {Date}", $"amount = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData("UPDATE dbo.kv SET bytes = 'x'", "bytes = '…' converts varchar to varbinary(8) implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to varbinary(8) with CAST or CONVERT.")]
    [InlineData($"INSERT dbo.kv (key_id, amount) VALUES (1, {Date})", "the INSERT's value for amount converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"UPDATE dbo.kf(1) SET a = {Date}", $"a = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"WITH q (n) AS (SELECT a FROM dbo.k) UPDATE q SET n = {Date}", $"n = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"UPDATE q SET n = {Date} FROM (SELECT a AS n FROM dbo.k) AS q", $"n = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"UPDATE dbo.k5 SET a = {Date}", $"a = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"UPDATE dbo.kc SET a = {Date}", $"a = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"UPDATE dbo.top_over_kc SET a = {Date}", $"a = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"UPDATE dbo.kj SET z = {Date}", $"z = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData("MERGE dbo.o AS w USING dbo.k AS s ON s.id = w.id WHEN NOT MATCHED THEN INSERT (z, z) DEFAULT VALUES;", "the MERGE's INSERT names the column z twice, which SQL Server refuses (error 264), so the procedure cannot be created; name each column once.")]
    // One column, by its name twice or by two that a view gives it.
    [InlineData("INSERT dbo.kv (key_id, amount, amount) VALUES (1, 2, 3)", "the INSERT names the column amount twice, which SQL Server refuses (error 264), so the procedure cannot be created; name each column once.")]
    [InlineData("INSERT dbo.k2n (p, q) VALUES (1, 2)", "the INSERT stores values in p and q, which are both the column a of one table, which SQL Server refuses (error 264), so the procedure cannot be created; store one value in it.")]
    [InlineData("INSERT dbo.k2n VALUES (1, 2)", "the INSERT stores values in p and q, which are both the column a of one table, which SQL Server refuses (error 264), so the procedure cannot be created; store one value in it.")]
    [InlineData("UPDATE dbo.k2n SET p = 1, q = 2", "p = 1 and q = 2 both set the column a of one table, which SQL Server refuses (error 264), so the procedure cannot be created; set the column once.")]
    [InlineData("MERGE dbo.k2n AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET q = 1 WHEN NOT MATCHED THEN INSERT (p) VALUES (2);", "the MERGE stores values in q and p, which are both the column a of one table, which SQL Server refuses (error 264, unless it finds another error first), so the procedure cannot be created; store one value in it.")]
    [InlineData($"MERGE dbo.kv AS w USING dbo.o AS s ON s.id = w.key_id WHEN MATCHED THEN UPDATE SET amount = {Date} WHEN NOT MATCHED THEN INSERT (amount, amount) VALUES (1, 2);", "the MERGE's INSERT names the column amount twice, which SQL Server refuses (error 264), so the procedure cannot be created; name each column once.")]
    [InlineData("UPDATE dbo.kf(1) SET a = 1, a = 2", "a = 1 and a = 2 both set the column a of one table, which SQL Server refuses (error 264), so the procedure cannot be created; set the column once.")]
    [InlineData("WITH q AS (SELECT 1 AS x) INSERT dbo.o (z, z) VALUES (1, 2)", "the INSERT names the column z twice, which SQL Server refuses (error 264), so the procedure cannot be created; name each column once.")]
    // An identity column takes no value of a write that names no columns.
    [InlineData($"DECLARE @i TABLE (id int IDENTITY, a int); WITH q AS (SELECT * FROM @i) INSERT q VALUES ({Date})", $"the INSERT's value for a converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    [InlineData($"UPDATE q SET a = {Date} FROM (SELECT v.a FROM dbo.kt AS v) AS q", $"a = {ShownDate} converts date to int implicitly, which SQL Server refuses (error 206), so the procedure cannot be created; give it a value of a type that converts to int.")]
    public void A_value_the_column_underneath_can_not_take_refuses_the_module(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", $"{body}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
    }

    [Theory]
    [InlineData("UPDATE dbo.kv SET amount = 1, bytes = 0x01")]
    // It fails when it runs (4406, 4403).
    [InlineData($"UPDATE dbo.kv SET half = {Date}")]
    [InlineData($"UPDATE dbo.kv SET amount = {Date}, half = 1")]
    [InlineData($"UPDATE dbo.kd SET a = {Date}")]
    // A view WITH CHECK OPTION that has a TOP or an OFFSET in or under it takes no write (4427).
    [InlineData($"UPDATE dbo.kc_top SET a = {Date}")]
    [InlineData($"INSERT dbo.kc_page (a) VALUES ({Date})")]
    [InlineData($"UPDATE q SET a = {Date} FROM dbo.kc_over AS q")]
    [InlineData($"UPDATE dbo.kc_beside SET a = {Date}")]
    [InlineData($"UPDATE dbo.over_kc_top SET a = {Date}")]
    [InlineData("DECLARE @i int; UPDATE dbo.kc_top SET @i = CAST(1 AS date)")]
    // Where no column is named, the server goes by the first source in the FROM.
    [InlineData("DECLARE @i int; UPDATE dbo.kd_first SET @i = CAST(1 AS date)")]
    [InlineData("MERGE dbo.kd_first AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN DELETE OUTPUT CAST(1 AS date);")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.z FROM dbo.kc_top AS d RIGHT JOIN dbo.o AS o ON o.id = d.a) UPDATE q SET @i = CAST(1 AS date)")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.z FROM (SELECT MAX(k.a) AS a FROM dbo.k AS k) AS d JOIN dbo.o AS o ON o.id = d.a) UPDATE q SET @i = CAST(1 AS date)")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT v.z FROM dbo.kd_first AS v JOIN dbo.k AS k ON k.id = v.id) UPDATE q SET @i = CAST(1 AS date)")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.z FROM (SELECT TOP (1) 1 AS a FROM dbo.k AS k ORDER BY MAX(k.a)) AS d JOIN dbo.o AS o ON o.id = d.a) UPDATE q SET @i = CAST(1 AS date)")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.z FROM (SELECT 1 AS a FROM dbo.k AS k ORDER BY COUNT(*) OFFSET 0 ROWS) AS d JOIN dbo.o AS o ON o.id = d.a) UPDATE q SET @i = CAST(1 AS date)")]
    [InlineData("MERGE dbo.kc_top AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN DELETE OUTPUT CAST(1 AS date);")]
    [InlineData($"WITH q AS (SELECT k.a FROM dbo.k AS k GROUP BY k.a) UPDATE q SET a = {Date}")]
    // Refused for writing through a grouped derived table (4418), a history, a recursion or a collation (4421).
    [InlineData($"UPDATE q SET a = {Date} FROM (SELECT k.a FROM dbo.k AS k GROUP BY k.a) AS q")]
    [InlineData($"UPDATE q SET a = {Date} FROM (SELECT v.a FROM dbo.kt FOR SYSTEM_TIME ALL AS v) AS q")]
    [InlineData($"WITH q (a) AS (SELECT a FROM dbo.k UNION ALL SELECT q.a FROM q WHERE q.a < 0) UPDATE q SET a = {Date}")]
    [InlineData("UPDATE q SET s = CAST(NULL AS xml) FROM (SELECT v.s COLLATE Latin1_General_BIN2 AS s FROM dbo.kt AS v) AS q")]
    // Refused for writing two tables (4405), a view an OUTPUT writes (330), or a column that isn't there (207).
    [InlineData($"UPDATE dbo.kj SET a = {Date}, z = 1")]
    [InlineData($"DELETE dbo.o OUTPUT {Date} INTO dbo.kv (amount)")]
    [InlineData($"UPDATE dbo.kv SET a = {Date}")]
    // Two names of one column are taken where a trigger runs instead, and one MERGE may store it in two actions by one name.
    [InlineData("INSERT dbo.k2n_instead (p, q) VALUES (1, 2)")]
    [InlineData("MERGE dbo.k2n AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET p = 1 WHEN NOT MATCHED THEN INSERT (p) VALUES (2);")]
    // Refused for a MERGE that writes two tables (4405).
    [InlineData($"MERGE dbo.kj AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET z = 1 WHEN NOT MATCHED THEN INSERT (a) VALUES ({Date});")]
    // What a synonym stands for can change on its own, so it counts as an object that may not be there.
    [InlineData($"INSERT dbo.ks (id, a) SELECT 1, {Date}")]
    [InlineData($"DELETE dbo.o OUTPUT 1, {Date} INTO dbo.ks (id, a)")]
    // The table isn't there until the statement runs.
    [InlineData($"CREATE TABLE #t (a int); WITH q AS (SELECT a FROM #t) UPDATE q SET a = {Date}")]
    [InlineData($"WITH q AS (SELECT a FROM dbo.nowhere) UPDATE q SET a = {Date}")]
    [InlineData("INSERT dbo.o (z, z) DEFAULT VALUES")]
    // It is created, and what the UPDATE sets and any write's OUTPUT aren't read (they fail with 4403, 4406 and 4405 when they run).
    [InlineData("UPDATE dbo.kd SET a = CAST(1 AS date)")]
    [InlineData("DECLARE @i int; UPDATE dbo.kd SET @i = CAST(1 AS date)")]
    [InlineData("DECLARE @x xml; UPDATE dbo.kd SET @x = (SELECT o.id, o.id FROM dbo.o AS o FOR XML RAW)")]
    [InlineData("UPDATE dbo.kd SET a = 1, a = 2")]
    [InlineData("UPDATE dbo.kv SET half = CAST(1 AS date)")]
    [InlineData("UPDATE dbo.kv SET half = 1 OUTPUT CAST(1 AS date)")]
    [InlineData("INSERT dbo.kd (a) OUTPUT CAST(1 AS date) VALUES (1)")]
    [InlineData("DECLARE @t TABLE (a int); INSERT dbo.kd (a) OUTPUT 1, 2 INTO @t (a, a) VALUES (1)")]
    [InlineData("DELETE dbo.kd OUTPUT CAST(1 AS date)")]
    [InlineData("DELETE dbo.kj OUTPUT CAST(1 AS date)")]
    [InlineData("WITH q AS (SELECT MAX(k.a) AS a FROM dbo.k AS k) DELETE q OUTPUT CAST(1 AS date)")]
    [InlineData("MERGE dbo.kd AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN DELETE OUTPUT CAST(1 AS date);")]
    [InlineData("MERGE dbo.kd AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET a = 1 OUTPUT CAST(1 AS date);")]
    public void A_write_through_another_source_the_server_creates_or_refuses_for_something_else_refuses_nothing(string body) =>
        Assert.Empty(Refusals(InKind("procedure", "", $"{body}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written).Outcome));

    [Theory]
    [InlineData("CREATE TABLE #q (a int, a int)", 0)]
    [InlineData("SELECT id AS a, z AS a INTO #q FROM dbo.o", 0)]
    [InlineData("CREATE TABLE #q (a int, b int); INSERT #q (a, a) VALUES (1, 2)", 0)]
    [InlineData("CREATE TABLE #q (a int, b int); DELETE dbo.o OUTPUT 1, 2 INTO #q (a, a)", 0)]
    [InlineData("CREATE TABLE #q (a int, b int); MERGE #q AS t USING dbo.o AS s ON s.id = t.a WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", 0)]
    [InlineData("CREATE TABLE #q (a int, b int); MERGE #q AS t USING dbo.o AS s ON s.id = t.a WHEN NOT MATCHED THEN INSERT (a, a) DEFAULT VALUES;", 0)]
    [InlineData("CREATE TABLE #q (a int, b int); MERGE #q AS t USING dbo.o AS s ON s.id = t.a WHEN NOT MATCHED THEN INSERT (a, b) DEFAULT VALUES;", 1)]
    [InlineData("CREATE TABLE #q (a int, b int); INSERT #q (a, a) DEFAULT VALUES", 1)]
    [InlineData("CREATE TABLE #q (a int, b int); INSERT #q (a, b) VALUES (1, 2)", 1)]
    [InlineData("SELECT id AS a, z AS b INTO #q FROM dbo.o", 1)]
    public void Nothing_comes_after_a_temporary_table_s_column_is_named_twice(string body, int sets)
    {
        var (outcome, _) = InKind("procedure", "", $"{body}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written);

        Assert.Empty(Refusals(outcome));
        Assert.Equal(sets, outcome.Expected().Objects[0].Results?.Count);
    }

    [Theory]
    [InlineData("UPDATE dbo.kv SET amount = CAST(1 AS date)", 529)]
    [InlineData("DECLARE @i int; UPDATE dbo.kj SET @i = CAST(1 AS date)", 529)]
    [InlineData("UPDATE dbo.kv SET amount = 1, amount = 2", 264)]
    [InlineData("UPDATE dbo.kj SET a = 1 OUTPUT CAST(1 AS date)", 529)]
    [InlineData("INSERT dbo.kv (key_id) OUTPUT CAST(1 AS date) VALUES (1)", 529)]
    [InlineData("DECLARE @t TABLE (a int); DELETE dbo.kv OUTPUT 1, 2 INTO @t (a, a)", 264)]
    [InlineData("DELETE dbo.kf(1) OUTPUT CAST(1 AS date)", 529)]
    [InlineData("WITH q AS (SELECT i.a FROM (SELECT k.a FROM dbo.k AS k) AS i) DELETE q OUTPUT CAST(1 AS date)", 529)]
    [InlineData("MERGE dbo.kj AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN DELETE OUTPUT CAST(1 AS date);", 529)]
    [InlineData("DECLARE @i int; UPDATE dbo.kd_second SET @i = CAST(1 AS date)", 529)]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.z FROM (SELECT TOP (1) 1 AS a FROM dbo.k AS k ORDER BY k.a) AS d JOIN dbo.o AS o ON o.id = d.a) UPDATE q SET @i = CAST(1 AS date)", 529)]
    [InlineData("MERGE dbo.kd_first AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET z = 1 OUTPUT CAST(1 AS date);", 529)]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.z FROM (VALUES (1)) AS d (a) JOIN dbo.o AS o ON o.id = d.a) UPDATE q SET @i = CAST(1 AS date)", 529)]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.z FROM (SELECT k.a + 0 AS a FROM dbo.k AS k) AS d JOIN dbo.o AS o ON o.id = d.a) UPDATE q SET @i = CAST(1 AS date)", 529)]
    // Rows can be deleted where a view WITH CHECK OPTION over a TOP lets none be written.
    [InlineData("DELETE dbo.kc_top OUTPUT CAST(1 AS date)", 529)]
    [InlineData("DELETE dbo.over_kc_top OUTPUT CAST(1 AS date)", 529)]
    // The rest of the statement is read whatever the write is through.
    [InlineData("UPDATE dbo.kd SET a = 1 WHERE a = CAST(1 AS date)", 529)]
    [InlineData("INSERT dbo.kd (a) VALUES (CAST(1 AS date))", 529)]
    [InlineData("MERGE dbo.kd AS w USING dbo.o AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET a = CAST(1 AS date);", 529)]
    public void What_the_server_reads_of_a_write_through_another_source_refuses_the_module(string body, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind("procedure", "", $"{body}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written).Outcome)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("UPDATE dbo.kv SET @v = amount = 1", "@v = amount = 1 sets @v (bigint) with the column amount (int)")]
    [InlineData("UPDATE dbo.kf(1) SET @v = a += 1", "@v = a += 1 sets @v (bigint) with the column a (int)")]
    [InlineData("WITH q (x) AS (SELECT a FROM dbo.k) UPDATE q SET @v = x = 1", "@v = x = 1 sets @v (bigint) with the column x (int)")]
    [InlineData("UPDATE q SET @v = a = 1 FROM (SELECT * FROM dbo.k) AS q", "@v = a = 1 sets @v (bigint) with the column a (int)")]
    // By the target's own name.
    [InlineData("UPDATE dbo.kv SET @v = kv.amount = 1", "@v = kv.amount = 1 sets @v (bigint) with the column amount (int)")]
    [InlineData("UPDATE dbo.k SET @v = dbo.k.a = 1", "@v = dbo.k.a = 1 sets @v (bigint) with the column a (int)")]
    [InlineData("UPDATE q SET @v = q.a = 1 FROM dbo.k AS q", "@v = q.a = 1 sets @v (bigint) with the column a (int)")]
    [InlineData("DECLARE @t TABLE (a int); UPDATE @t SET @v = [@t].a = 1", "@v = [@t].a = 1 sets @v (bigint) with the column a (int)")]
    // Before what else is wrong in the SET, on the table too, and where two tables are written.
    [InlineData($"UPDATE dbo.k SET a = {Date}, @v = a = 1", "@v = a = 1 sets @v (bigint) with the column a (int)")]
    [InlineData($"UPDATE dbo.kv SET amount += {Date}, @v = amount = 1", "@v = amount = 1 sets @v (bigint) with the column amount (int)")]
    [InlineData("UPDATE dbo.kj SET z = 1, @v = a = 1", "@v = a = 1 sets @v (bigint) with the column a (int)")]
    public void A_variable_that_can_not_hold_the_column_underneath_refuses_the_module_first_of_the_set(string update, string why)
    {
        var refusal = Assert.Single(Refusals(InKind("procedure", "", $"DECLARE @v bigint; {update}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written).Outcome)).Message;

        Assert.Contains(why, refusal, StringComparison.Ordinal);
        Assert.Contains("SQL Server refuses (error 425)", refusal, StringComparison.Ordinal);
    }

    [Theory]
    // Held, an expression's column, behind a DISTINCT and through a synonym.
    [InlineData("UPDATE dbo.kv SET @i = amount = 1")]
    [InlineData("UPDATE dbo.kv SET @v = half = 1")]
    [InlineData("UPDATE dbo.kd SET @v = a = 1")]
    [InlineData("UPDATE dbo.ks SET @v = a = 1")]
    // By a name that isn't the target's, which the server refuses for that (107), on the table too.
    [InlineData("UPDATE dbo.kv SET @v = k.amount = 1")]
    [InlineData("UPDATE dbo.k SET @v = kv.a = 1")]
    [InlineData("UPDATE dbo.k SET @v = other.k.a = 1")]
    [InlineData("UPDATE q SET @v = k.a = 1 FROM dbo.k AS q")]
    [InlineData("UPDATE q SET @v = dbo.q.a = 1 FROM dbo.k AS q")]
    [InlineData("UPDATE q SET @v = o.a = 1 FROM (SELECT * FROM dbo.k) AS q JOIN dbo.o AS o ON o.id = q.id")]
    // Of the history of a table that has none (13544).
    [InlineData("UPDATE q SET @v = a = 1 FROM dbo.k FOR SYSTEM_TIME ALL AS q")]
    public void A_variable_beside_a_column_through_another_source_refuses_nothing_where_the_server_takes_it_or_it_is_not_known(string update) =>
        Assert.Empty(Refusals(InKind("procedure", "", $"DECLARE @i int, @v bigint; {update}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written).Outcome));

    [Theory]
    // After a variable beside an expression's column or another name's, and after one of another source.
    [InlineData("UPDATE dbo.kv SET @v = half = 1, @v = amount = 1", 425)]
    [InlineData($"UPDATE dbo.k SET @i = x.a = 1, a += {Date}", 206)]
    [InlineData("UPDATE q SET o.z = 1, @v = q.a = 1 FROM dbo.k AS q JOIN dbo.o AS o ON o.id = q.id", 425)]
    // After one beside a computed column, on the table and through a view and a CTE.
    [InlineData("UPDATE dbo.summed SET @i = c = 1, @v = a = 1", 425)]
    [InlineData("UPDATE dbo.summed_v SET @i = c = 1, @v = a = 1", 425)]
    [InlineData("WITH q AS (SELECT * FROM dbo.summed) UPDATE q SET @i = c = 1, @v = a = 1", 425)]
    [InlineData($"UPDATE dbo.summed SET @i = c = 1, a += {Date}", 206)]
    public void What_comes_after_a_clause_of_a_set_the_server_may_refuse_is_said_with_a_doubt(string update, int error) =>
        Assert.Contains($"(error {error}, unless it finds another error first)", Assert.Single(Refusals(InKind("procedure", "", $"DECLARE @i int, @v bigint; {update}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written).Outcome)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_variable_beside_a_column_before_one_that_may_be_refused_is_said_firmly() =>
        Assert.Contains("SQL Server refuses (error 425)", Assert.Single(Refusals(InKind("procedure", "", "DECLARE @v bigint; UPDATE dbo.kv SET @v = amount = 1, @v = half = 1", "Latin1_General_100_CI_AS", 170, Written).Outcome)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("MERGE dbo.kd AS w USING dbo.o AS s ON s.id = 1 WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", true)]
    [InlineData("MERGE dbo.kv AS w USING dbo.o AS s ON s.id = 1 WHEN NOT MATCHED THEN INSERT (half, half) VALUES (1, 2);", true)]
    [InlineData("WITH q AS (SELECT 1 AS id, 2 AS a) MERGE q USING dbo.o AS s ON s.id = q.id WHEN NOT MATCHED THEN INSERT (a, [a]) VALUES (1, 2);", true)]
    // A write of something else, a wrong number of values and a name that isn't there.
    [InlineData("INSERT dbo.kd (a, a) VALUES (1, 2)", false)]
    [InlineData("MERGE dbo.kd AS w USING dbo.o AS s ON s.id = 1 WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1);", false)]
    [InlineData("MERGE dbo.kd AS w USING dbo.o AS s ON s.id = 1 WHEN NOT MATCHED THEN INSERT (a, a, nope) VALUES (1, 2, 3);", false)]
    // An identity column, which a table variable refuses first (1077), and a recursion, which can't be written (4417).
    [InlineData("DECLARE @t TABLE (id int IDENTITY, v int); WITH q AS (SELECT id, v + 0 AS v FROM @t) MERGE q USING dbo.o AS s ON s.id = q.id WHEN NOT MATCHED THEN INSERT (v, v, id) VALUES (1, 1, 1);", false)]
    [InlineData("WITH q AS (SELECT a FROM dbo.k UNION ALL SELECT q.a FROM q WHERE q.a < 3) MERGE q USING dbo.o AS s ON s.id = q.a WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", false)]
    // Its table may not be there, so that the server creates the module.
    [InlineData("CREATE TABLE #t (a int); WITH q AS (SELECT DISTINCT a FROM #t) MERGE q USING dbo.o AS s ON s.id = q.a WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", false)]
    [InlineData("WITH q AS (SELECT DISTINCT n.a FROM dbo.nowhere AS n) MERGE q USING dbo.o AS s ON s.id = q.a WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", false)]
    [InlineData("WITH q AS (SELECT DISTINCT n.a FROM other.dbo.k AS n) MERGE q USING dbo.o AS s ON s.id = q.a WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", false)]
    [InlineData("WITH q AS (SELECT DISTINCT a FROM dbo.ks) MERGE q USING dbo.o AS s ON s.id = q.a WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", false)]
    public void A_merge_s_insert_that_names_one_column_twice_refuses_the_module_whatever_the_column_is(string body, bool refused)
    {
        var refusals = Refusals(InKind("procedure", "", $"{body} SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written).Outcome);

        if (refused)
            Assert.Contains("the MERGE's INSERT names the column", Assert.Single(refusals).Message, StringComparison.Ordinal);
        else
            Assert.Empty(refusals);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(170, true)]
    public void A_merge_over_a_function_the_level_lacks_is_not_said_to_be_refused(int level, bool refused)
    {
        const string Body = "WITH q AS (SELECT DISTINCT value FROM STRING_SPLIT('a', ',')) MERGE q USING dbo.o AS s ON s.id = 1 WHEN NOT MATCHED THEN INSERT (value, value) VALUES (1, 2);";

        Assert.Equal(refused ? 1 : 0, Refusals(InKind("procedure", "", Body, "Latin1_General_100_CI_AS", level, Written).Outcome).Count);
    }

    /// <summary>What refuses a derived table, a <c>VALUES</c> list or a document wherever the server reads it, and the error.</summary>
    public static TheoryData<string, int> Faults { get; } = new()
    {
        { "(SELECT 1 FROM (SELECT 1 + 1) AS x)", 8155 },
        { "(SELECT 1 FROM (SELECT 1 AS c, 2 AS c) AS x)", 8156 },
        { "(SELECT x.n FROM (SELECT 1, 2) AS x (n))", 8158 },
        { "(SELECT MAX(v.n) FROM (VALUES (1), (2, 3)) AS v (n))", 10709 },
        { "(SELECT o.id AS [n.m], o.z AS n FROM dbo.o AS o FOR JSON PATH)", 13601 },
        { "(SELECT o.id + 1 FROM dbo.o AS o FOR JSON PATH)", 13605 },
        { "(SELECT 1 AS n FOR JSON AUTO)", 13600 },
        { "(SELECT 1 AS n FOR XML AUTO)", 6800 },
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public void A_query_an_update_sets_a_column_or_variable_to_refuses_the_module_only_where_the_server_reads_it(string query, int error)
    {
        // A variable is set beside a plain column where the view's other column is an expression.
        string[] read = [$"UPDATE dbo.kv SET bytes = {query}", $"UPDATE dbo.kv SET amount = 1, @v = {query}", $"UPDATE dbo.kj SET @v = {query}", $"UPDATE dbo.kd SET a = 1 WHERE a = {query}", $"UPDATE dbo.k SET a = {query}"];
        string[] unread = [$"UPDATE dbo.kv SET half = {query}", $"UPDATE dbo.kd SET a = {query}", $"UPDATE dbo.kd SET @v = {query}", $"WITH q AS (SELECT DISTINCT a FROM dbo.k) UPDATE q SET a = {query}", $"UPDATE t SET a = {query} FROM dbo.kt FOR SYSTEM_TIME ALL AS t"];

        Assert.All(read, s => Assert.Contains($"(error {error})", Assert.Single(Refused(s)), StringComparison.Ordinal));
        Assert.All(unread, s => Assert.Empty(Refused(s)));

        static List<string> Refused(string statement) =>
            [.. Refusals(InKind("procedure", "", $"DECLARE @v nvarchar(max); {statement}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written).Outcome).Select(r => r.Message)];
    }

    /// <summary>Through a synonym the server refuses the module or creates it, by what the name stands for, so its results aren't claimed.</summary>
    [Theory]
    [InlineData("UPDATE dbo.ks SET a = {0}", false)]
    [InlineData("CREATE TABLE #q (a int); UPDATE #q SET a = {0}", false)]
    [InlineData("UPDATE dbo.kd SET a = {0}", true)]
    public void A_refused_query_an_update_sets_leaves_the_results_unknown_where_its_target_is_not_sure(string update, bool claimed)
    {
        const string Refused = "(SELECT 1 FROM (SELECT 1 + 1) AS x)";
        var (outcome, _) = InKind("procedure", "", $"{update.Replace("{0}", Refused, StringComparison.Ordinal)}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written);

        Assert.Empty(Refusals(outcome));
        Assert.Equal(claimed, outcome.Expected().Objects[0].Results is { Count: 1 });
    }

    /// <summary>A query file is refused as a procedure of the same text is, with the reason, and without a warning, since it writes through a view (docs/decisions/0266).</summary>
    [Theory]
    [InlineData("UPDATE dbo.kv SET amount = 1, amount = 2", true)]
    [InlineData("UPDATE dbo.kd SET a = 1, a = 2", false)]
    [InlineData("DECLARE @t TABLE (a int); DELETE dbo.kv OUTPUT 1, 2 INTO @t (a, a)", true)]
    [InlineData("DECLARE @t TABLE (a int); DELETE dbo.kd OUTPUT 1, 2 INTO @t (a, a)", false)]
    public void A_query_file_is_refused_for_a_column_named_twice_only_where_the_server_reads_the_list(string body, bool refused)
    {
        var (outcome, _) = InKind("file", "", $"{body}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Written);

        Assert.Equal(refused, outcome.Expected().Unknowns.Any(u => u.Detail.Contains("(error 264)", StringComparison.Ordinal)));
        Assert.Empty(Refusals(outcome));
    }

    public static TheoryData<string> TwiceNamed { get; } =
    [
        "INSERT #q (a, a) VALUES (1, 2)", "DELETE #q OUTPUT 1, 2 INTO #q (a, a)", "MERGE #q AS t USING (SELECT 1 AS k) AS s ON t.a = s.k WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2)", "UPDATE #q SET a = 1, a = 2",
    ];

    // Observed: RefusedWriteObservationTests.An_update_that_stores_no_plain_value_runs_through_a_source_with_two_names_for_a_column.
    [Theory]
    [InlineData("m.WRITE('a', 0, 1)")]
    [InlineData("@i = 1")]
    [InlineData("@i = q")]
    [InlineData("m.WRITE('a', 0, 1), @i = 1")]
    [InlineData("m.WRITE('a', 0, 1), p = 1")]
    [InlineData("@i = 1, q = 1")]
    [InlineData("m.WRITE('a', 0, 1), @i = 1, p = 1")]
    public void An_update_that_stores_no_plain_value_is_typed_through_a_source_with_two_names_for_a_column(string set)
    {
        const string Noted = """
            CREATE TABLE dbo.kn (id int NOT NULL PRIMARY KEY, a int NULL, m varchar(max) NULL);
            GO
            CREATE VIEW dbo.kn2 AS SELECT id, a AS p, a AS q, m FROM dbo.kn;
            GO
            CREATE FUNCTION dbo.kn2f() RETURNS TABLE AS RETURN SELECT id, a AS p, a AS q, m FROM dbo.kn;
            """;
        const string Query = "SELECT id, a AS p, a AS q, m FROM dbo.kn";
        string[] writes =
        [
            $"UPDATE dbo.kn2 SET {set}", $"WITH w AS ({Query}) UPDATE w SET {set}", $"UPDATE w SET {set} FROM ({Query}) AS w",
            $"MERGE dbo.kn2 AS w USING (SELECT 1 AS id) AS s ON s.id = w.id WHEN MATCHED THEN UPDATE SET {set};",
        ];
        foreach (var write in writes)
        {
            var outcome = InKind("procedure", "", $"DECLARE @i int; {write}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Noted).Outcome;

            Assert.Empty(Refusals(outcome));
            Assert.Equal((write, "z"), (write, Assert.Single(IrNavigation.Fields(outcome.Expected(), 0)).Name));
        }

        // A write through a function isn't modelled, so what follows it is unknown, but the module isn't refused.
        Assert.Empty(Refusals(InKind("procedure", "", $"DECLARE @i int; UPDATE dbo.kn2f() SET {set}; SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, Noted).Outcome));
    }

    [Theory]
    [MemberData(nameof(TwiceNamed))]
    public void A_call_that_misses_a_write_that_fails_keeps_its_results(string write)
    {
        // Each body, and the names of its results' columns: every call that ends well sends these.
        (string Body, string[] Sent)[] bodies =
        [
            ($"SELECT 5 AS z; {write}; SELECT 6 AS y", []),
            ($"SELECT 5 AS z; IF @p = 1 BEGIN {write}; END; SELECT 6 AS y", ["z", "y"]),
            ($"SELECT 5 AS z; WHILE @p = 1 BEGIN {write}; SET @p = 0; END; SELECT 6 AS y", ["z", "y"]),
            ($"SELECT 5 AS z; IF @p = 0 RETURN; {write}; SELECT 6 AS y", ["z"]),
            ($"BEGIN TRY SELECT 5 AS z; IF @p = 1 THROW 50000, 'x', 1; END TRY BEGIN CATCH {write}; END CATCH; SELECT 6 AS y", ["z", "y"]),
        ];
        foreach (var (body, sent) in bodies)
        {
            var doc = InKind("procedure", "", $"DECLARE @p int = (SELECT MAX(o.id) FROM dbo.o AS o); CREATE TABLE #q (a int, b int); {body}", "Latin1_General_100_CI_AS", 170, Written).Outcome.Expected();

            Assert.Empty(doc.Unknowns);
            Assert.Equal((body, string.Join(' ', sent)), (body, string.Join(' ', IrNavigation.Results(doc).SelectMany((_, i) => IrNavigation.Fields(doc, i)).Select(f => f.Name))));
        }
    }

    [Theory]
    [MemberData(nameof(TwiceNamed))]
    public void A_caller_that_catches_the_error_of_a_write_that_fails_has_the_results_sent_before_it(string write)
    {
        const string Caller = "BEGIN TRY EXEC dbo.inner_write; END TRY BEGIN CATCH SELECT 7 AS x; END CATCH";
        var more = $"{Written}\nGO\nCREATE PROCEDURE dbo.inner_write AS CREATE TABLE #q (a int, b int); SELECT 5 AS z; {write};\nGO\n";
        var doc = InKind("procedure", "", Caller, "Latin1_General_100_CI_AS", 170, more).Outcome.Expected();

        // The call sends z and then x. The walk also allows x alone, for an error before the SELECT.
        Assert.Empty(doc.Unknowns);
        var results = IrNavigation.Results(doc);
        Assert.Equal(2, results.Count);
        Assert.Equal(["z", "x"], Assert.IsType<IrUnion>(results[0].Type).Variants.SelectMany(v => IrNavigation.Names(doc, v)));
        Assert.Equal(["x"], IrNavigation.Names(doc, results[1].Type));
        Assert.True(results[1].MayBeMissing);
    }
}

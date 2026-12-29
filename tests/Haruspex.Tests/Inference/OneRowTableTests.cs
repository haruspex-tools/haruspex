using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A read of a body's own temporary table or table variable that one statement filled with one row at most is claimed as one row at most. What
/// SQL Server keeps in such a table is observed in <c>OneRowTableObservationTests</c>.
/// </summary>
public class OneRowTableTests
{
    private const string Tables = """
        CREATE TABLE shop.item (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL);
        GO
        CREATE TABLE shop.line (item_id int NOT NULL, n int NOT NULL, PRIMARY KEY (item_id, n));
        GO
        CREATE TABLE shop.stored (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL, INDEX cs NONCLUSTERED COLUMNSTORE (id, code, qty));
        GO
        CREATE TABLE shop.priced (id int NOT NULL PRIMARY KEY, qty int NOT NULL, since datetime2 GENERATED ALWAYS AS ROW START NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (since, until)) WITH (SYSTEM_VERSIONING = ON);
        GO
        CREATE TABLE shop.fires (id int NOT NULL PRIMARY KEY);
        GO
        CREATE TRIGGER shop.tr_fires ON shop.fires AFTER INSERT AS BEGIN SET NOCOUNT ON; INSERT #t (n) VALUES (9); END;
        GO
        CREATE TYPE shop.numbers AS TABLE (n int NULL);
        GO
        CREATE SYNONYM shop.s_temp FOR tempdb..#t;
        GO
        CREATE PROCEDURE shop.adds AS SET NOCOUNT ON; INSERT #t (n) VALUES (9);
        GO
        CREATE PROCEDURE shop.outer_adds AS SET NOCOUNT ON; EXEC shop.adds;
        GO
        CREATE PROCEDURE shop.copies AS SET NOCOUNT ON; INSERT #t (n) SELECT t.n FROM #t AS t;
        GO
        CREATE PROCEDURE shop.reads AS SET NOCOUNT ON; SELECT t.n FROM #t AS t;
        GO
        CREATE PROCEDURE shop.takes @p shop.numbers READONLY AS SET NOCOUNT ON; SELECT p.n FROM @p AS p;
        GO
        CREATE PROCEDURE shop.gives AS SET NOCOUNT ON; SELECT 1 AS n;
        GO
        CREATE PROCEDURE shop.leaves AS SET NOCOUNT ON; DECLARE @x int = 1;
        GO
        """;

    private const string Temporary = "CREATE TABLE #t (n int NULL);";
    private const string Variable = "DECLARE @t TABLE (n int NULL);";
    private const string One = $"{Temporary} INSERT #t (n) VALUES (1);";
    private const string OneVariable = $"{Variable} INSERT @t (n) VALUES (1);";
    private const string OfTemporary = "SELECT t.n FROM #t AS t;";
    private const string OfVariable = "SELECT t.n FROM @t AS t;";

    private static IrResult Result(string body, string parameters = "@id int") =>
        Assert.Single(Assert.Single(InferProcedure.Infer("shop.p", [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p {parameters} AS SET NOCOUNT ON; {body}")]).Objects).Results!);

    private static IrCardinality Rows(string body, string parameters = "@id int") => Result(body, parameters).Cardinality;

    /// <summary>What fills the table with one row at most, whatever a scan does.</summary>
    public static TheoryData<string> OneRowAtMost =>
    [
        "VALUES (1)",
        "SELECT @id",
        "SELECT SUM(l.n) FROM shop.line AS l",
        "SELECT SUM(l.n) FROM shop.line AS l WITH (NOLOCK)",
        "SELECT MAX(i.qty) FROM shop.item AS i WITH (FORCESCAN) WHERE i.id = @id",
        "SELECT TOP (1) l.n FROM shop.line AS l ORDER BY l.n",
        "SELECT TOP (1) i.qty FROM shop.item AS i WITH (FORCESCAN) WHERE i.id = @id",
        "SELECT l.n FROM shop.line AS l ORDER BY l.n OFFSET 0 ROWS FETCH NEXT 1 ROW ONLY",
        "SELECT i.qty FROM shop.item AS i WHERE i.id = @id",
        "SELECT i.qty FROM shop.item AS i WHERE i.code = 4",
        "SELECT i.qty FROM shop.item AS i WITH (FORCESCAN, HOLDLOCK) WHERE i.id = @id",
        "SELECT s.qty FROM shop.stored AS s WHERE s.id = @id",
    ];

    [Theory]
    [MemberData(nameof(OneRowAtMost))]
    public void One_filled_by_a_query_of_one_row_at_most_has_one_at_most(string source)
    {
        Assert.Equal(IrCardinality.AtMostOne, Rows($"{Temporary} INSERT #t (n) {source}; {OfTemporary}"));
        Assert.Equal(IrCardinality.AtMostOne, Rows($"{Variable} INSERT @t (n) {source}; {OfVariable}"));
        if (!source.StartsWith("VALUES", StringComparison.Ordinal))
            Assert.Equal(IrCardinality.AtMostOne, Rows($"SELECT x.n INTO #t FROM ({source}) AS x (n); {OfTemporary}"));
    }

    /// <summary>
    /// One that a scan may meet twice leaves two rows in the table (observed: A_lookup_that_meets_its_row_twice_leaves_two_rows_in_the_table), so it is any number, as
    /// the query is where a statement returns its rows. A plain lookup, by a key that isn't the clustered one, of a table with a columnstore index is one row only where a statement returns it.
    /// </summary>
    [Theory]
    [InlineData("SELECT i.qty FROM shop.item AS i WITH (FORCESCAN) WHERE i.id = @id")]
    [InlineData("SELECT i.qty FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id")]
    [InlineData("SELECT i.qty FROM (SELECT 1 AS k) AS x LEFT JOIN shop.item AS i ON i.id = x.k")]
    [InlineData("SELECT s.qty FROM shop.stored AS s WHERE s.code = @id")]
    [InlineData("SELECT p.qty FROM shop.priced FOR SYSTEM_TIME AS OF '2026-01-01' AS p WHERE p.id = @id")]
    [InlineData("SELECT TOP (1) WITH TIES l.n FROM shop.line AS l ORDER BY l.n")]
    [InlineData("SELECT l.n FROM shop.line AS l WHERE l.item_id = @id")]
    [InlineData("VALUES (1), (2)")]
    [InlineData("SELECT 1 UNION ALL SELECT 2")]
    public void One_filled_by_a_query_that_may_give_several_rows_has_any_number(string source)
    {
        Assert.Equal(IrCardinality.Many, Rows($"{Temporary} INSERT #t (n) {source}; {OfTemporary}"));
        Assert.Equal(IrCardinality.Many, Rows($"{Variable} INSERT @t (n) {source}; {OfVariable}"));
    }

    [Theory]
    [InlineData($"{Temporary} {OfTemporary}")]
    [InlineData($"{One} UPDATE #t SET n = 2; {OfTemporary}")]
    [InlineData($"{One} DELETE #t WHERE n = 2; {OfTemporary}")]
    [InlineData($"{One} ALTER TABLE #t ADD m int NULL; {OfTemporary}")]
    [InlineData($"{Temporary} IF @id = 1 INSERT #t (n) VALUES (1); ELSE INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} BEGIN TRY EXEC shop.leaves; END TRY BEGIN CATCH INSERT #t (n) VALUES (2); END CATCH; {OfTemporary}")]
    [InlineData($"{Temporary} EXEC shop.adds; {OfTemporary}")]
    [InlineData($"{One} EXEC shop.leaves; {OfTemporary}")]
    [InlineData($"{One} EXEC shop.reads;")]
    [InlineData($"CREATE TABLE #t (n int NOT NULL DEFAULT 3); INSERT #t DEFAULT VALUES; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT TOP (1) #t (n) SELECT l.n FROM shop.line AS l; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT TOP (1) tempdb..#t (n) VALUES (1), (2); {OfTemporary}")]
    [InlineData($"{One} IF EXISTS (SELECT 1 FROM #t) {OfTemporary}")]
    [InlineData($"{Variable} INSERT TOP (1) @t (n) SELECT l.n FROM shop.line AS l; {OfVariable}")]
    [InlineData($"{OneVariable} BEGIN TRANSACTION; ROLLBACK; {OfVariable}")]
    [InlineData($"{OneVariable} INSERT shop.fires (id) VALUES (1); INSERT shop.elsewhere (id) VALUES (1); {OfVariable}")]
    [InlineData($"DECLARE @t shop.numbers; INSERT @t (n) VALUES (1); {OfVariable}")]
    [InlineData($"{One} SELECT i.qty, t.n FROM shop.item AS i CROSS JOIN #t AS t WHERE i.id = @id;")]
    public void One_filled_once_has_one_row_at_most(string body) => Assert.Equal(IrCardinality.AtMostOne, Rows(body));

    [Theory]
    [InlineData($"{One} INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{One} INSERT tempdb..#t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{One} INSERT shop.s_temp (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{One} DELETE #t; INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{One} TRUNCATE TABLE #t; INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} WHILE @id > 0 BEGIN INSERT #t (n) VALUES (1); SET @id = @id - 1; END; {OfTemporary}")]
    [InlineData($"{Temporary} DECLARE c CURSOR LOCAL FOR SELECT i.id FROM shop.item AS i; DECLARE @i int; OPEN c; FETCH NEXT FROM c INTO @i; WHILE @@FETCH_STATUS = 0 BEGIN INSERT #t (n) VALUES (@i); FETCH NEXT FROM c INTO @i; END; {OfTemporary}")]
    [InlineData($"{Temporary} BEGIN TRY INSERT #t (n) VALUES (1); END TRY BEGIN CATCH INSERT #t (n) VALUES (2); END CATCH; {OfTemporary}")]
    [InlineData($"{Temporary} IF @id = 1 INSERT #t (n) VALUES (1); INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{One} EXEC shop.adds; {OfTemporary}")]
    [InlineData($"{One} EXEC shop.outer_adds; {OfTemporary}")]
    [InlineData($"{One} EXEC shop.copies; {OfTemporary}")]
    [InlineData($"{One} INSERT #t (n) VALUES (2); EXEC shop.reads;")]
    [InlineData($"{One} INSERT shop.elsewhere (id) VALUES (1); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) EXEC shop.gives; {OfTemporary}")]
    [InlineData($"{Temporary} UPDATE shop.item SET qty = 1 OUTPUT inserted.id INTO #t (n); {OfTemporary}")]
    [InlineData($"{Temporary} MERGE #t AS t USING (SELECT 1 AS n) AS s ON s.n = t.n WHEN NOT MATCHED THEN INSERT (n) VALUES (s.n); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT TOP (2) #t (n) SELECT l.n FROM shop.line AS l; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT TOP (1) PERCENT #t (n) SELECT l.n FROM shop.line AS l; {OfTemporary}")]
    [InlineData($"{Temporary} IF @id = 1 INSERT #t (n) VALUES (1); ELSE INSERT #t (n) SELECT i.qty FROM shop.item AS i WITH (FORCESCAN) WHERE i.id = 1; {OfTemporary}")]
    [InlineData($"{OneVariable} INSERT @t (n) VALUES (2); {OfVariable}")]
    [InlineData($"{OneVariable} DELETE @t; INSERT @t (n) VALUES (2); {OfVariable}")]
    [InlineData($"{OneVariable} WITH c AS (SELECT t.n FROM @t AS t) INSERT c (n) VALUES (2); {OfVariable}")]
    [InlineData($"WHILE @id > 0 BEGIN {OneVariable} SET @id = @id - 1; END; {OfVariable}")]
    [InlineData($"{One} SELECT t.n FROM #t AS t UNION ALL SELECT t.n FROM #t AS t;")]
    [InlineData($"{One} SELECT a.n FROM #t AS a FULL JOIN #t AS b ON a.n = b.n;")]
    [InlineData($"{One} SELECT t.n FROM #t AS t GROUP BY GROUPING SETS ((t.n), ());")]
    [InlineData($"{One} SELECT u.v FROM (SELECT t.n, t.n AS m FROM #t AS t) AS s UNPIVOT (v FOR c IN (n, m)) AS u;")]
    [InlineData($"{One} SELECT i.qty FROM #t AS t JOIN shop.item AS i ON i.id = t.n;")]
    public void One_that_may_hold_more_or_be_read_as_more_has_any_number(string body) => Assert.Equal(IrCardinality.Many, Rows(body));

    /// <summary>What may write it out of haruspex's sight leaves its columns unknown, and its rows any number.</summary>
    [Theory]
    [InlineData("INSERT shop.fires (id) VALUES (1);")]
    [InlineData("CREATE TABLE #a (n int NULL); INSERT #a (n) VALUES (1), (2); ALTER TABLE #a SWITCH TO #t;")]
    [InlineData("BEGIN TRANSACTION; ROLLBACK;")]
    public void One_that_something_else_may_write_has_any_number(string writes) => Assert.Equal(IrCardinality.Many, Rows($"{One} {writes} {OfTemporary}"));

    /// <summary>
    /// No other session writes a body's own table, so a read of it uncommitted, by a hint or the body's level, gives what any read does: one row at most, by its count or by a key of its own. A
    /// table of the project beside it is read as it was, and so is one that filled it.
    /// </summary>
    [Theory]
    [InlineData($"{One} SELECT t.n FROM #t AS t WITH (NOLOCK);", IrCardinality.AtMostOne)]
    [InlineData($"SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; {One} {OfTemporary}", IrCardinality.AtMostOne)]
    [InlineData($"SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; {OneVariable} {OfVariable}", IrCardinality.AtMostOne)]
    [InlineData($"{One} WITH c AS (SELECT t.n FROM #t AS t) SELECT c.n FROM c WITH (NOLOCK);", IrCardinality.Many)] // A name read uncommitted gives one row only where it always has exactly one, whatever it reads.
    [InlineData("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; CREATE TABLE #t (n int NOT NULL PRIMARY KEY); INSERT #t (n) VALUES (1), (2); SELECT t.n FROM #t AS t WHERE t.n = @id;", IrCardinality.AtMostOne)]
    [InlineData("DECLARE @t TABLE (n int NOT NULL PRIMARY KEY); INSERT @t (n) VALUES (1), (2); SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT t.n FROM @t AS t WHERE t.n = 2;", IrCardinality.AtMostOne)]
    [InlineData($"{One} SELECT i.qty, t.n FROM shop.item AS i WITH (NOLOCK) CROSS JOIN #t AS t WHERE i.id = @id;", IrCardinality.Many)]
    [InlineData($"SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; {One} SELECT i.qty, t.n FROM shop.item AS i CROSS JOIN #t AS t WHERE i.id = @id;", IrCardinality.Many)]
    [InlineData($"SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; {Temporary} INSERT #t (n) SELECT i.qty FROM shop.item AS i WHERE i.id = @id; {OfTemporary}", IrCardinality.Many)]
    [InlineData("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; CREATE TABLE ##t (n int NOT NULL PRIMARY KEY); SELECT t.n FROM ##t AS t WHERE t.n = @id;", IrCardinality.Many)]
    public void A_read_uncommitted_of_the_body_s_own_table_is_as_any_other(string body, IrCardinality rows) => Assert.Equal(rows, Rows(body));

    /// <summary>A lookup inside a query, in the body's own table, repeats the row outside it no more under a hint that reads it uncommitted than with none.</summary>
    [Theory]
    [InlineData("SELECT i.qty FROM shop.item AS i CROSS APPLY (SELECT MAX(t.n) AS n FROM #t AS t{0} WHERE t.n = @id) AS d WHERE i.id = @id;")]
    [InlineData("SELECT i.qty, (SELECT MAX(t.n) FROM #t AS t{0} WHERE t.n = @id) AS n FROM shop.item AS i WHERE i.id = @id;")]
    [InlineData("SELECT i.qty FROM shop.item AS i WHERE i.id = @id AND EXISTS (SELECT 1 FROM #t AS t{0} WHERE t.n = @id);")]
    [InlineData("SELECT d.n FROM (SELECT MAX(t.n) AS n FROM #t AS t{0} WHERE t.n = @id) AS d CROSS APPLY (SELECT i.qty FROM shop.item AS i WHERE i.id = @id) AS e;")]
    public void A_lookup_in_the_body_s_own_table_counts_as_with_no_hint(string query)
    {
        const string Filled = "CREATE TABLE #t (n int NOT NULL PRIMARY KEY); INSERT #t (n) VALUES (1), (2);";
        IrCardinality With(string hint) => Rows($"{Filled} {query.Replace("{0}", hint, StringComparison.Ordinal)}");

        Assert.Equal(IrCardinality.AtMostOne, With(""));
        Assert.Equal(IrCardinality.AtMostOne, With(" WITH (NOLOCK)"));
    }

    /// <summary>A parameter holds what its caller put in it, and one procedure has many callers.</summary>
    [Fact]
    public void A_table_valued_parameter_has_any_number_even_to_a_callee_given_one_row()
    {
        Assert.Equal(IrCardinality.Many, Rows(OfVariable, "@t shop.numbers READONLY"));
        Assert.Equal(IrCardinality.Many, Rows("DECLARE @t shop.numbers; INSERT @t (n) VALUES (1); EXEC shop.takes @p = @t;"));
    }

    /// <summary>An insert that fails, or a delete, leaves the table empty, so exactly one row is never claimed of the table itself; an aggregate over it is one row, as over any.</summary>
    [Fact]
    public void Exactly_one_row_is_claimed_only_of_an_aggregate_over_it()
    {
        Assert.Equal(IrCardinality.AtMostOne, Rows($"{Temporary} BEGIN TRY INSERT #t (n) VALUES (1); END TRY BEGIN CATCH EXEC shop.leaves; END CATCH; {OfTemporary}"));
        Assert.Equal(IrCardinality.One, Rows($"{One} SELECT COUNT(*) AS c FROM #t AS t;"));
    }
}

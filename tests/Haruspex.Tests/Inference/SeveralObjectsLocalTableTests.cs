using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A body's own table that one statement fills with one row at most is read as one object, so HAR2111 isn't given for it. That
/// holds of a lookup that a scan may meet twice too, whose rows aren't claimed as one (<see cref="OneRowTableTests"/>). What SQL Server keeps in such a
/// table is observed in <c>SeveralObjectsObservationTests</c>.
/// </summary>
public class SeveralObjectsLocalTableTests
{
    private const string Tables = """
        CREATE TABLE shop.item (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL);
        GO
        CREATE TABLE shop.line (item_id int NOT NULL, n int NOT NULL, PRIMARY KEY (item_id, n));
        GO
        CREATE TABLE shop.quiet (id int NOT NULL PRIMARY KEY);
        GO
        CREATE TABLE shop.parent (id int NOT NULL PRIMARY KEY);
        GO
        CREATE TABLE shop.child (id int NOT NULL PRIMARY KEY, parent_id int NOT NULL REFERENCES shop.parent (id) ON DELETE CASCADE);
        GO
        CREATE TRIGGER shop.tr_child ON shop.child AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; INSERT #t (n) VALUES (9); END;
        GO
        CREATE VIEW shop.v_child AS SELECT c.id, c.parent_id FROM shop.child AS c;
        GO
        CREATE SYNONYM shop.s_child FOR shop.child;
        GO
        CREATE TYPE shop.numbers AS TABLE (n int NULL);
        GO
        CREATE PROCEDURE shop.adds AS SET NOCOUNT ON; INSERT #t (n) VALUES (9);
        GO
        CREATE PROCEDURE shop.leaves AS SET NOCOUNT ON; DECLARE @x int = 1;
        GO
        CREATE PROCEDURE shop.gives AS SET NOCOUNT ON; SELECT 1 AS n;
        GO
        """;

    private const string Sum = "SELECT SUM(l.n) AS n FROM shop.line AS l WHERE l.item_id = @id";
    private const string Temporary = "CREATE TABLE #t (n int NULL);";
    private const string Variable = "DECLARE @t TABLE (n int NULL);";
    private const string OfTemporary = "SELECT t.n FROM #t AS t FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;";
    private const string OfVariable = "SELECT t.n FROM @t AS t FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;";

    private static Outcome<IrDocument> Read(string body, string parameters = "@id int") =>
        InferProcedure.Inferred("shop.p", [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p {parameters} AS SET NOCOUNT ON; {body}")]);

    private static List<Diagnostic> Warnings(string body, string parameters = "@id int")
    {
        var run = Read(body, parameters);
        _ = run.Expected();
        return [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2111")];
    }

    [Theory]
    [InlineData($"{Temporary} INSERT #t (n) {Sum}; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (@id); {OfTemporary}")]
    [InlineData($"CREATE TABLE #t (n int NOT NULL DEFAULT 3); INSERT #t DEFAULT VALUES; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) SELECT i.qty FROM shop.item AS i WHERE i.id = @id; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) SELECT i.qty FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id; {OfTemporary}")]
    [InlineData($"{Temporary} WITH c AS (SELECT TOP (1) i.qty FROM shop.item AS i ORDER BY i.id) INSERT #t (n) SELECT c.qty FROM c; {OfTemporary}")]
    [InlineData($"SELECT SUM(l.n) AS n INTO #t FROM shop.line AS l; {OfTemporary}")]
    [InlineData($"SELECT i.qty AS n INTO #t FROM shop.item AS i WHERE i.code = @id; {OfTemporary}")]
    [InlineData($"DROP TABLE IF EXISTS #t; SELECT SUM(l.n) AS n INTO #t FROM shop.line AS l; {OfTemporary}")]
    [InlineData($"{Temporary} {OfTemporary}")]
    [InlineData($"{Variable} INSERT @t (n) {Sum}; {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (@id); {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) SELECT i.qty FROM shop.item AS i WHERE i.id = @id; {OfVariable}")]
    [InlineData($"{Variable} {OfVariable}")]
    public void One_filled_once_with_one_row_at_most_is_not_warned_of(string body) => Assert.Empty(Warnings(body));

    [Theory]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); UPDATE #t SET n = 2; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); DELETE #t WHERE n = 2; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); ALTER TABLE #t ADD m int NULL; {OfTemporary}")]
    [InlineData($"{Temporary} IF @id = 1 INSERT #t (n) VALUES (1); ELSE INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} IF @id = 1 INSERT #t (n) VALUES (1); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); EXEC shop.leaves; {OfTemporary}")]
    [InlineData($"{Temporary} EXEC shop.adds; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); INSERT shop.quiet (id) VALUES (1); {OfTemporary}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (1); UPDATE @t SET n = 2; {OfVariable}")]
    [InlineData($"{Variable} IF @id = 1 INSERT @t (n) VALUES (1); ELSE INSERT @t (n) VALUES (2); {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (1); INSERT shop.child (id, parent_id) VALUES (1, 1); {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (1); EXEC (N'SELECT 1 AS n'); {OfVariable}")]
    public void What_adds_no_row_leaves_it_at_one(string body) => Assert.Empty(Warnings(body));

    [Theory]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1), (2); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) SELECT l.n FROM shop.line AS l WHERE l.item_id = @id; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) SELECT 1 UNION ALL SELECT 2; {OfTemporary}")]
    [InlineData($"SELECT l.n INTO #t FROM shop.line AS l; {OfTemporary}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (1), (2); {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) SELECT l.n FROM shop.line AS l; {OfVariable}")]
    public void One_filled_with_rows_that_may_be_several_is_warned_of(string body) => Assert.Single(Warnings(body));

    [Theory]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"SELECT SUM(l.n) AS n INTO #t FROM shop.line AS l; INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); DELETE #t; INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); TRUNCATE TABLE #t; INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} WHILE @id > 0 BEGIN INSERT #t (n) VALUES (1); SET @id = @id - 1; END; {OfTemporary}")]
    [InlineData($"{Temporary} BEGIN TRY INSERT #t (n) VALUES (1); END TRY BEGIN CATCH INSERT #t (n) VALUES (2); END CATCH; {OfTemporary}")]
    [InlineData($"{Temporary} IF @id = 1 INSERT #t (n) VALUES (1); INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); EXEC shop.adds; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) EXEC shop.gives; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT shop.quiet (id) OUTPUT inserted.id INTO #t (n) VALUES (1); {OfTemporary}")]
    [InlineData($"{Temporary} MERGE #t AS t USING (SELECT 1 AS n) AS s ON s.n = t.n WHEN NOT MATCHED THEN INSERT (n) VALUES (s.n); {OfTemporary}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (1); INSERT @t (n) VALUES (2); {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (1); DELETE @t; INSERT @t (n) VALUES (2); {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) EXEC shop.gives; {OfVariable}")]
    [InlineData($"{Variable} INSERT shop.quiet (id) OUTPUT inserted.id INTO @t (n) VALUES (1); {OfVariable}")]
    [InlineData($"{Variable} MERGE @t AS t USING (SELECT 1 AS n) AS s ON s.n = t.n WHEN NOT MATCHED THEN INSERT (n) VALUES (s.n); {OfVariable}")]
    [InlineData($"{Variable} INSERT @t (n) VALUES (1); WITH c AS (SELECT t.n FROM @t AS t) INSERT c (n) VALUES (2); {OfVariable}")]
    public void One_that_may_be_added_to_again_is_warned_of(string body) => Assert.Single(Warnings(body));

    /// <summary>A <c>DECLARE</c> empties nothing when it runs again.</summary>
    [Fact]
    public void A_table_variable_declared_and_filled_again_is_warned_of() =>
        Assert.Single(Warnings($"WHILE @id > 0 BEGIN {Variable} INSERT @t (n) VALUES (1); SET @id = @id - 1; END; {OfVariable}"));

    /// <summary>A trigger on a table that the source doesn't have may insert into the <c>#t</c> of the body whose write fires it, and can't see its table variables.</summary>
    [Fact]
    public void One_that_a_trigger_the_source_lacks_may_add_to_is_warned_of()
    {
        const string Write = "INSERT shop.elsewhere (id) VALUES (1);";

        Assert.Single(Warnings($"{Temporary} INSERT #t (n) VALUES (1); {Write} {OfTemporary}"));
        Assert.Empty(Warnings($"{Variable} INSERT @t (n) VALUES (1); {Write} {OfVariable}"));
    }

    /// <summary>A parameter holds the caller's rows; a variable of the same type is the body's own.</summary>
    [Fact]
    public void A_table_valued_parameter_is_warned_of_and_a_variable_of_its_type_is_not()
    {
        Assert.Single(Warnings(OfVariable, "@t shop.numbers READONLY"));
        Assert.Empty(Warnings($"DECLARE @t shop.numbers; INSERT @t (n) VALUES (1); {OfVariable}"));
    }

    /// <summary>
    /// Where a statement may have changed the table in a way that isn't followed, nothing is claimed of what is read from it, its rows
    /// included, so they may be several.
    /// </summary>
    [Theory]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); INSERT shop.child (id, parent_id) VALUES (1, 1); {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); UPDATE shop.child SET parent_id = 2; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); DELETE shop.parent WHERE id = 1; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); DELETE shop.v_child WHERE id = 1; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); DELETE shop.s_child WHERE id = 1; {OfTemporary}")]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); WITH c AS (SELECT t.n FROM #t AS t) INSERT c (n) VALUES (2); {OfTemporary}")]
    [InlineData($"{Temporary} BEGIN TRAN; INSERT #t (n) VALUES (1); ROLLBACK; INSERT #t (n) VALUES (2); {OfTemporary}")]
    [InlineData("CREATE TABLE ##t (n int NULL); INSERT ##t (n) VALUES (1); SELECT t.n FROM ##t AS t FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData(OfTemporary)]
    public void One_changed_in_a_way_that_is_not_followed_is_claimed_as_nothing_and_warned_of(string body)
    {
        Assert.Single(Warnings(body));
        Assert.Null(Assert.Single(Read(body).Expected().Objects).Results);
    }

    /// <summary>Statements after text run by <c>EXEC</c>, or after a <c>GOTO</c> that jumps back, aren't read, so nothing is said of them.</summary>
    [Theory]
    [InlineData($"{Temporary} INSERT #t (n) VALUES (1); EXEC (N'INSERT #t (n) VALUES (9);'); {OfTemporary}")]
    [InlineData($"again: {Variable} INSERT @t (n) VALUES (1); SET @id = @id - 1; IF @id > 0 GOTO again; {OfVariable}")]
    public void One_in_a_statement_that_is_not_read_is_claimed_as_nothing_and_not_warned_of(string body)
    {
        Assert.Empty(Warnings(body));
        Assert.Null(Assert.Single(Read(body).Expected().Objects).Results);
    }
}

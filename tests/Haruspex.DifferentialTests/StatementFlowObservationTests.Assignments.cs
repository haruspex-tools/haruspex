namespace Haruspex.DifferentialTests;

/// <summary>
/// A statement that assigns a variable it also reads: <c>SELECT @a = …, @b = @a</c>, an UPDATE's or a MERGE's SET list, and a
/// column set from such a variable. The order within a row differs from one statement to another, and Microsoft guarantees
/// none; only the carry from row to row is the same in each. So the walk reads such a statement to a fixed point that assumes
/// no order (<c>Walker.Assignments.cs</c>), and these pin why.
/// </summary>
public partial class StatementFlowObservationTests
{
    private const string Assigned = """
        CREATE TABLE dbo.obs_assign (id int NOT NULL PRIMARY KEY, qty int NOT NULL, n int NULL);
        INSERT INTO dbo.obs_assign VALUES (1, 10, 0), (2, 20, 5), (3, 30, 7);
        """;

    [Fact]
    public async Task A_select_assigns_its_variables_left_to_right_within_a_row()
    {
        Assert.Equal("b: null", (await Run([], """
            DECLARE @a int = 1, @b int = 0;
            SELECT @a = NULL, @b = @a;
            SELECT @b AS b;
            """)).ToString());
        Assert.Equal("b: 1", (await Run([], """
            DECLARE @a int = 1, @b int = 0;
            SELECT @b = @a, @a = NULL;
            SELECT @b AS b;
            """)).ToString());

        // The same variable twice: the second reads the first.
        Assert.Equal("a: 11", (await Run([], """
            DECLARE @a int = 0;
            SELECT @a = 1, @a = @a + 10;
            SELECT @a AS a;
            """)).ToString());

        // With FROM, a filter and three links in a chain; an aggregate's one row the same, over rows and over none.
        Assert.Equal("a,b,c: 10,1,2", (await Run([Assigned], """
            DECLARE @a int = 1, @b int = 2, @c int = 3;
            SELECT @c = @b, @b = @a, @a = qty FROM dbo.obs_assign WHERE id = 1;
            SELECT @a AS a, @b AS b, @c AS c;
            """)).ToString());
        Assert.Equal("b,e: 30,null", (await Run([Assigned], """
            DECLARE @a int = NULL, @b int = 0, @d int = 1, @e int = 0;
            SELECT @a = MAX(qty), @b = @a FROM dbo.obs_assign;
            SELECT @d = MAX(qty), @e = @d FROM dbo.obs_assign WHERE id < 0;
            SELECT @b AS b, @e AS e;
            """)).ToString());
    }

    [Fact]
    public async Task A_select_carries_each_rows_assignments_to_the_next_row()
    {
        // The second row's @d reads the NULL the first row gave @c, although @d comes first in the list.
        Assert.Equal("d: null", (await Run([Assigned], """
            DECLARE @c int = 0, @d int = 0;
            SELECT @d = @c, @c = CASE WHEN id = 1 THEN NULL ELSE 9 END FROM dbo.obs_assign WHERE id <= 2 ORDER BY id;
            SELECT @d AS d;
            """)).ToString());
        Assert.Equal("s: 1,2,3,", (await Run([Assigned], """
            DECLARE @s varchar(20) = '';
            SELECT @s = @s + CAST(id AS varchar(2)) + ',' FROM dbo.obs_assign ORDER BY id;
            SELECT @s AS s;
            """)).ToString());

        // JSON one level further in each row: with three rows nothing is left.
        Assert.Equal("j: null", (await Run([Assigned], """
            DECLARE @j nvarchar(max) = N'{"a":{"a":5}}';
            SELECT @j = JSON_QUERY(@j, '$.a') FROM dbo.obs_assign;
            SELECT @j AS j;
            """)).ToString());
    }

    [Theory]
    [InlineData("WHILE @i < 3 BEGIN SET @x = JSON_VALUE(@j, '$.b'); SET @j = @b; SET @i += 1; END;")]
    [InlineData("WHILE @i < 3 BEGIN SET @x = (SELECT r.v FROM dbo.obs_reads_b(@j) AS r); SET @j = @b; SET @i += 1; END;")]
    [InlineData("SELECT @x = JSON_VALUE(@j, '$.b'), @j = @b FROM (VALUES (1), (2)) AS q(n);")]
    [InlineData("""
        WITH c AS (SELECT 1 AS n, @j AS j, CAST(NULL AS nvarchar(4000)) AS x
            UNION ALL SELECT c.n + 1, @b, CAST(JSON_VALUE(c.j, '$.b') AS nvarchar(4000)) FROM c WHERE c.n < 3)
        SELECT @x = MAX(c.x) FROM c;
        """)]
    [InlineData("again: SET @x = JSON_VALUE(@j, '$.b'); SET @j = @b; SET @i += 1; IF @i < 3 GOTO again;")]
    public async Task A_path_that_only_a_later_pass_finds_has_a_value(string body) => Assert.Equal("x: found", (await Run(
        ["CREATE FUNCTION dbo.obs_reads_b (@j nvarchar(max)) RETURNS TABLE AS RETURN SELECT JSON_VALUE(@j, '$.b') AS v;"],
        $"""
        DECLARE @j nvarchar(max) = (SELECT 1 AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), @b nvarchar(max) = (SELECT 'found' AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), @i int = 0, @x nvarchar(4000);
        {body}
        SELECT @x AS x;
        """)).ToString());

    [Fact]
    public async Task An_update_assigns_its_variables_left_to_right_and_carries_them_from_row_to_row()
    {
        Assert.Equal("b: null", (await Run([Assigned], """
            DECLARE @a int = 1, @b int = 0;
            UPDATE dbo.obs_assign SET @a = NULL, @b = @a WHERE id = 1;
            SELECT @b AS b;
            """)).ToString());
        Assert.Equal("a,b,c: 10,1,2", (await Run([Assigned], """
            DECLARE @a int = 1, @b int = 2, @c int = 3;
            UPDATE dbo.obs_assign SET @c = @b, @b = @a, @a = qty WHERE id = 1;
            SELECT @a AS a, @b AS b, @c AS c;
            """)).ToString());
        Assert.Equal("t: 60", (await Run([Assigned], """
            DECLARE @t int = 0;
            UPDATE dbo.obs_assign SET @t = @t + qty;
            SELECT @t AS t;
            """)).ToString());
    }

    [Fact]
    public async Task An_update_writes_its_columns_after_all_its_variables()
    {
        // The column comes first in the list and still reads the variable as the same row's assignment left it, in every row.
        Assert.Equal("id,n: 1,null;2,null;3,null", (await Run([Assigned], """
            DECLARE @v int = 4;
            UPDATE dbo.obs_assign SET n = @v, @v = NULL;
            SELECT id, n FROM dbo.obs_assign ORDER BY id;
            """)).ToString());
        Assert.Equal("id,n: 1,10;2,30;3,60", (await Run([Assigned], """
            DECLARE @t int = 0;
            UPDATE dbo.obs_assign SET n = @t, @t = @t + qty;
            SELECT id, n FROM dbo.obs_assign ORDER BY id;
            """)).ToString());

        // A variable that reads a column reads the row's value from before, wherever the column's own SET stands.
        Assert.Equal("v: 6", (await Run([Assigned], """
            DECLARE @v int = -1;
            UPDATE dbo.obs_assign SET n = NULL, @v = n + 1 WHERE id = 2;
            SELECT @v AS v;
            """)).ToString());
    }

    [Fact]
    public async Task A_merge_assigns_its_variables_in_no_order_of_the_text()
    {
        // Read left to right, @b would take 1, the value @a held before the statement.
        Assert.Equal("a,b: 99,99", (await Run([Assigned], """
            DECLARE @a int = 1, @b int = 0;
            MERGE dbo.obs_assign AS d USING (SELECT 1 AS id, 99 AS qty) AS s ON d.id = s.id
            WHEN MATCHED THEN UPDATE SET @b = @a, @a = s.qty;
            SELECT @a AS a, @b AS b;
            """)).ToString());

        // Nor right to left, which would give 100,100,100: here @b reads the @a that @c gave it, and @a the @c from before.
        Assert.Equal("a,b,c: 3,3,100", (await Run([Assigned], """
            DECLARE @a int = 1, @b int = 2, @c int = 3;
            MERGE dbo.obs_assign AS d USING (SELECT 1 AS id, 100 AS qty) AS s ON d.id = s.id
            WHEN MATCHED THEN UPDATE SET @b = @a, @a = @c, @c = s.qty;
            SELECT @a AS a, @b AS b, @c AS c;
            """)).ToString());

        // A column it sets from a variable reads the variable after its assignment, as an UPDATE's does.
        Assert.Equal("n: null", (await Run([Assigned], """
            DECLARE @v int = 4;
            MERGE dbo.obs_assign AS d USING (SELECT 1 AS id) AS s ON d.id = s.id
            WHEN MATCHED THEN UPDATE SET d.n = @v, @v = NULL;
            SELECT n FROM dbo.obs_assign WHERE id = 1;
            """)).ToString());
        Assert.Equal("t: 60", (await Run([Assigned], """
            DECLARE @t int = 0;
            MERGE dbo.obs_assign AS d USING dbo.obs_assign AS s ON d.id = s.id
            WHEN MATCHED THEN UPDATE SET @t = @t + s.qty;
            SELECT @t AS t;
            """)).ToString());

        // Its insert reads the variable as it was before the statement, though the update action set it NULL on earlier rows.
        Assert.Equal("id,n: 1,0;2,9;3,0;4,9", (await Run([], """
            CREATE TABLE #t (id int NOT NULL PRIMARY KEY, n int NULL);
            INSERT INTO #t VALUES (1, 1), (3, 3);
            DECLARE @v int = 9;
            MERGE #t AS d USING (VALUES (1), (2), (3), (4)) AS s (id) ON d.id = s.id
            WHEN MATCHED THEN UPDATE SET @v = NULL, n = 0
            WHEN NOT MATCHED THEN INSERT (id, n) VALUES (s.id, @v);
            SELECT id, n FROM #t ORDER BY id;
            """)).ToString());
    }

    [Fact]
    public async Task A_statements_filter_and_output_read_its_variables_as_they_were_before_it()
    {
        // Seen so in this build; the walk doesn't rely on it, and reads both with every value the statement may assign.
        Assert.Equal("x: 3", (await Run([Assigned], """
            DECLARE @x int = 0;
            SELECT @x = @x + 1 FROM dbo.obs_assign WHERE @x < 1;
            SELECT @x AS x;
            """)).ToString());
        Assert.Equal("v: 4", (await Run([Assigned], """
            DECLARE @v int = 4;
            UPDATE dbo.obs_assign SET @v = NULL OUTPUT @v AS v WHERE id = 1;
            """)).ToString());
    }
}

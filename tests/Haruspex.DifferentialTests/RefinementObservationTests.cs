using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server does with predicates, aggregates and single-row queries, observed and kept as tests: the rules
/// refinement in Haruspex.SqlServer.Inference (<c>Typer.Refinement.cs</c>, <c>Cardinality.cs</c>) rests on. Which rows a filter
/// keeps when a column is NULL, under three-valued logic; what aggregates give over no rows, grouped and not; how many rows
/// TOP, OFFSET … FETCH and a unique key allow. Each test creates what it needs in a write session, rolled back, alone in
/// the test database while it lasts. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class RefinementObservationTests(SqlServerFixture server)
{
    private Task<CallOutcome> Run(string[] setup, string call) => ObservedCall.Run(server, setup, call);

    /// <summary>One row with every column null, beside rows with values; no row is ever filtered in by accident.</summary>
    private const string Rows = """
        CREATE TABLE dbo.obs_val (id int NOT NULL PRIMARY KEY, c int NULL, s nvarchar(10) NULL);
        INSERT INTO dbo.obs_val VALUES (1, 1, N'abc'), (2, 2, N'xyz'), (3, NULL, NULL);
        """;

    private const string Empty = "CREATE TABLE dbo.obs_none (id int NOT NULL PRIMARY KEY, c int NULL, s nvarchar(10) NULL);";

    /// <summary>The ids of the rows of obs_val that <paramref name="where"/> keeps, with @x set to <paramref name="x"/>.</summary>
    private async Task<string> Kept(string where, string x = "NULL") =>
        (await Run([Rows], $"DECLARE @x int = {x}; SELECT id FROM dbo.obs_val WHERE {where} ORDER BY id;")).ToString();

    // ---- three-valued logic: what a filter keeps when a column is null ---------------------------------------------

    [Fact]
    public async Task A_comparison_with_a_null_column_is_unknown_and_keeps_no_row()
    {
        // Every comparison, in either order, is UNKNOWN when the column is NULL, and WHERE keeps only TRUE: row 3 never comes.
        Assert.Equal("id: 1", await Kept("c = 1"));
        Assert.Equal("id: 2", await Kept("1 <> c"));
        Assert.Equal("id: 1;2", await Kept("c < 5"));
        Assert.Equal("id: 1;2", await Kept("5 > c"));
        Assert.Equal("id: 1;2", await Kept("c >= 0 AND c <= 9"));
        Assert.Equal("id: 1;2", await Kept("c BETWEEN 0 AND 9"));
        Assert.Equal("id: 1;2", await Kept("c IN (1, 2, 3)"));
        Assert.Equal("id: 1;2", await Kept("c IS NOT NULL"));
        Assert.Equal("id: 3", await Kept("c IS NULL"));
    }

    [Fact]
    public async Task Like_is_unknown_when_the_value_or_the_pattern_is_null()
    {
        Assert.Equal("id: 1", await Kept("s LIKE N'a%'"));
        Assert.Equal("id: 1;2", await Kept("s LIKE N'%'"));
        Assert.Equal("id: 1;2", await Kept("N'abc' LIKE s OR N'xyz' LIKE s"));
    }

    [Fact]
    public async Task Not_of_an_unknown_comparison_is_unknown_and_keeps_no_null()
    {
        // NOT UNKNOWN is UNKNOWN, so NOT (c = 1) drops a null c as c = 1 does; NOT (c IS NULL) is c IS NOT NULL. NOT IN a list
        // and NOT BETWEEN drop it too. But NOT IN a subquery that returns no rows is TRUE for a null c (below).
        Assert.Equal("id: 2", await Kept("NOT (c = 1)"));
        Assert.Equal("id: 1;2", await Kept("NOT (c IS NULL)"));
        Assert.Equal("id: 2", await Kept("c NOT IN (1)"));
        Assert.Equal("id: 2", await Kept("c NOT BETWEEN 0 AND 1"));
        Assert.Equal("id: 2", await Kept("s NOT LIKE N'a%'"));
    }

    [Fact]
    public async Task Or_keeps_a_null_when_any_disjunct_can_be_true()
    {
        // c = 1 OR c = 2 is UNKNOWN for a null c; but a disjunct that does not read c may be TRUE whatever c is.
        Assert.Equal("id: 1;2", await Kept("c = 1 OR c = 2"));
        Assert.Equal("id: 1;3", await Kept("c = 1 OR id = 3"));
        Assert.Equal("id: 1;2;3", await Kept("c = 1 OR c IS NULL OR c = 2"));
    }

    [Fact]
    public async Task The_catch_all_filter_keeps_every_row_when_its_parameter_is_null()
    {
        // @x IS NULL OR c = @x: the optional-filter idiom. With @x null the first disjunct is TRUE for every row, so a null c
        // comes back, and the filter must not make c non-null.
        Assert.Equal("id: 1;2;3", await Kept("@x IS NULL OR c = @x"));
        Assert.Equal("id: 2", await Kept("@x IS NULL OR c = @x", x: "2"));
        Assert.Equal("id: 1;2;3", await Kept("c = ISNULL(@x, c) OR @x IS NULL"));

        // c = ISNULL(@x, c) alone drops a null c even with @x null: c = c is UNKNOWN for null.
        Assert.Equal("id: 1;2", await Kept("c = ISNULL(@x, c)"));
        Assert.Equal("id: 1;2", await Kept("c = COALESCE(@x, c)"));
    }

    [Fact]
    public async Task A_null_inside_isnull_coalesce_or_case_can_make_the_predicate_true()
    {
        Assert.Equal("id: 1;3", await Kept("ISNULL(c, 1) = 1"));
        Assert.Equal("id: 1;3", await Kept("COALESCE(c, 1) = 1"));
        Assert.Equal("id: 3", await Kept("CASE WHEN c IS NULL THEN 1 ELSE 0 END = 1"));
    }

    [Fact]
    public async Task In_a_subquery_with_no_rows_is_false_and_not_in_it_is_true_even_for_a_null()
    {
        // So IN (subquery) never keeps a null c, but NOT IN (subquery) keeps it when the subquery is empty.
        Assert.Equal("id: ", await Kept("c IN (SELECT n.c FROM dbo.obs_val AS n WHERE 1 = 0)"));
        Assert.Equal("id: 1;2;3", await Kept("c NOT IN (SELECT n.c FROM dbo.obs_val AS n WHERE 1 = 0)"));
        Assert.Equal("id: 1;2", await Kept("c IN (SELECT n.c FROM dbo.obs_val AS n)"));
    }

    [Fact]
    public async Task Is_distinct_from_is_never_unknown()
    {
        // IS [NOT] DISTINCT FROM compares nulls as values: a null c can pass either.
        Assert.Equal("id: 3", await Kept("c IS NOT DISTINCT FROM @x"));
        Assert.Equal("id: 1;3", await Kept("c IS DISTINCT FROM 2"));
    }

    // ---- joins ----------------------------------------------------------------------------------------------------------

    private const string Joined = """
        CREATE TABLE dbo.obs_head (id int NOT NULL PRIMARY KEY, label nvarchar(10) NOT NULL);
        CREATE TABLE dbo.obs_line (id int NOT NULL PRIMARY KEY, head_id int NOT NULL, note nvarchar(10) NULL);
        INSERT INTO dbo.obs_head VALUES (1, N'one'), (2, N'two');
        INSERT INTO dbo.obs_line VALUES (10, 1, N'x'), (11, 1, NULL);
        """;

    [Fact]
    public async Task A_where_condition_on_the_optional_side_of_an_outer_join_drops_the_rows_that_did_not_match()
    {
        // Head 2 has no line: its line columns are null, and any condition that is unknown for null drops it.
        Assert.Equal("id,line: 1,10;1,11;2,null", (await Run([Joined], "SELECT h.id, l.id AS line FROM dbo.obs_head AS h LEFT JOIN dbo.obs_line AS l ON l.head_id = h.id ORDER BY h.id, l.id;")).ToString());
        Assert.Equal("id,line: 1,10;1,11", (await Run([Joined], "SELECT h.id, l.id AS line FROM dbo.obs_head AS h LEFT JOIN dbo.obs_line AS l ON l.head_id = h.id WHERE l.id > 0 ORDER BY h.id, l.id;")).ToString());

        // A condition on a nullable column of the optional side proves the row matched, but not that its other nullable
        // columns hold values: line 11 matched with a null note.
        Assert.Equal("line,note: 11,null", (await Run([Joined], "SELECT l.id AS line, l.note FROM dbo.obs_head AS h LEFT JOIN dbo.obs_line AS l ON l.head_id = h.id WHERE l.id = 11;")).ToString());
    }

    [Fact]
    public async Task A_condition_in_the_on_of_an_outer_join_never_drops_a_row_of_the_kept_side() =>
        // The ON decides only which rows match: head 2 still comes, null-extended, and so does head 1 whose lines do not pass.
        Assert.Equal("id,line: 1,null;2,null", (await Run([Joined], "SELECT h.id, l.id AS line FROM dbo.obs_head AS h LEFT JOIN dbo.obs_line AS l ON l.head_id = h.id AND l.note = N'none' ORDER BY h.id;")).ToString());

    [Fact]
    public async Task An_inner_join_after_an_outer_join_drops_its_unmatched_rows() =>
        // The inner join's ON reads the optional side's column, which is null for head 2, so head 2 goes.
        Assert.Equal("id,line: 1,10;1,11", (await Run([Joined], """
            SELECT h.id, l.id AS line
            FROM dbo.obs_head AS h
            LEFT JOIN dbo.obs_line AS l ON l.head_id = h.id
            INNER JOIN dbo.obs_head AS again ON again.id = l.head_id
            ORDER BY h.id, l.id;
            """)).ToString());

    /// <summary>Heads 1 and 2, of which only 2 has a value, beside the joined tables.</summary>
    private const string Valued = "CREATE TABLE dbo.obs_valued (id int NOT NULL PRIMARY KEY, n int NULL); INSERT INTO dbo.obs_valued VALUES (1, NULL), (2, 11);";

    [Theory]
    [InlineData("dbo.obs_head AS h LEFT JOIN (dbo.obs_head AS o JOIN dbo.obs_line AS l ON l.id = v.n) ON o.id = h.id")]
    [InlineData("(dbo.obs_head AS o JOIN dbo.obs_line AS l ON l.id = v.n) RIGHT JOIN dbo.obs_head AS h ON o.id = h.id")]
    [InlineData("dbo.obs_head AS h FULL JOIN (dbo.obs_head AS o JOIN dbo.obs_line AS l ON l.id = v.n) ON o.id = h.id")]
    [InlineData("(dbo.obs_head AS o JOIN dbo.obs_line AS l ON l.id = v.n) FULL JOIN dbo.obs_head AS h ON o.id = h.id")]
    public async Task An_inner_joins_on_inside_an_optional_side_keeps_a_row_whose_outer_column_fails_it(string from) =>
        // The inner ON is TRUE for no row where v.n is NULL, and head h still comes, unmatched, with v's NULL beside it.
        Assert.Equal(
            "id,n: 1,null;1,null;2,11;2,11",
            (await Run([Joined, Valued], $"SELECT v.id, x.n FROM dbo.obs_valued AS v CROSS APPLY (SELECT h.id, v.n FROM {from}) AS x ORDER BY v.id;")).ToString());

    [Fact]
    public async Task An_inner_joins_on_inside_an_optional_side_holds_of_every_row_of_that_side() =>
        // v is of the optional side, not of the inner join: v's row 1, whose n is NULL, passes no ON, so v comes with a value or not
        // at all.
        Assert.Equal(
            "id,v,n: 1,null,null;2,2,11",
            (await Run([Joined, Valued], """
                SELECT h.id, v.id AS v, v.n FROM dbo.obs_head AS h
                LEFT JOIN (dbo.obs_valued AS v CROSS APPLY (dbo.obs_head AS o JOIN dbo.obs_line AS l ON l.id = v.n AND l.head_id = o.id)) ON v.id = h.id
                ORDER BY h.id;
                """)).ToString());

    // ---- aggregates over no rows ---------------------------------------------------------------------------------------

    [Fact]
    public async Task An_aggregate_without_group_by_returns_exactly_one_row_even_over_no_rows()
    {
        // COUNT and COUNT_BIG are 0; SUM, AVG, MIN and MAX are NULL.
        Assert.Equal("n,nc,nb,total,mean,low,high: 0,0,0,null,null,null,null", (await Run([Empty], """
            SELECT COUNT(*) AS n, COUNT(c) AS nc, COUNT_BIG(*) AS nb, SUM(c) AS total, AVG(c) AS mean, MIN(c) AS low, MAX(s) AS high
            FROM dbo.obs_none WHERE c > 0;
            """)).ToString());

        // Over rows whose values are all null, COUNT(c) is 0 and the others NULL; COUNT(*) counts the row.
        Assert.Equal("n,nc,total,high: 1,0,null,null", (await Run([Rows], "SELECT COUNT(*) AS n, COUNT(c) AS nc, SUM(c) AS total, MAX(s) AS high FROM dbo.obs_val WHERE id = 3;")).ToString());
    }

    [Fact]
    public async Task Count_over_more_rows_than_int_holds_is_null_under_the_callers_ansi_warnings_and_arithabort_off()
    {
        // COUNT returns int. Past 2,147,483,647 rows it overflows: an error (8115) by default, but NULL when the caller's
        // session has ANSI_WARNINGS and ARITHABORT off, which a procedure cannot prevent. COUNT_BIG does not overflow.
        // So COUNT can be null, if only there, and COUNT_BIG cannot. The cross join is counted without being built.
        string[] setup = ["""
            CREATE PROCEDURE dbo.obs_count AS
            WITH d AS (SELECT TOP (216) 1 AS x FROM sys.all_columns)
            SELECT COUNT(*) AS n, COUNT_BIG(*) AS nb FROM d AS a CROSS JOIN d AS b CROSS JOIN d AS c CROSS JOIN d AS e;
            """];

        Assert.Equal("n,nb: null,2176782336", (await Run(setup, "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; EXEC dbo.obs_count; SET ANSI_WARNINGS ON;")).ToString());
        Assert.Equal(" ! 8115", (await Run(setup, "EXEC dbo.obs_count;")).ToString());
    }

    [Fact]
    public async Task An_aggregate_with_group_by_returns_no_row_over_no_rows()
    {
        // No rows means no groups, even for GROUP BY () (the grand total alone).
        Assert.Equal("n: ", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none GROUP BY c;")).ToString());
        Assert.Equal("n: ", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none GROUP BY ();")).ToString());

        // A group's MAX is null only when every value in it is null.
        Assert.Equal("c,high: null,null;1,abc;2,xyz", (await Run([Rows], "SELECT c, MAX(s) AS high FROM dbo.obs_val GROUP BY c ORDER BY c;")).ToString());
    }

    [Fact]
    public async Task Having_over_no_groups_returns_no_row_and_without_group_by_at_most_one()
    {
        Assert.Equal("n: ", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none GROUP BY c HAVING COUNT(*) > 0;")).ToString());

        // Without GROUP BY, HAVING filters the one row: it may keep it or not.
        Assert.Equal("n: ", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none HAVING COUNT(*) > 0;")).ToString());
        Assert.Equal("n: 0", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none HAVING COUNT(*) = 0;")).ToString());

        // HAVING on an aggregate is unknown for its null, as WHERE is for a column's, so the group goes.
        Assert.Equal("c,high: 1,abc;2,xyz", (await Run([Rows], "SELECT c, MAX(s) AS high FROM dbo.obs_val GROUP BY c HAVING MAX(s) > N'' ORDER BY c;")).ToString());
        Assert.Equal("c,n: 1,1;2,1", (await Run([Rows], "SELECT c, COUNT(*) AS n FROM dbo.obs_val GROUP BY c HAVING c > 0 ORDER BY c;")).ToString());
    }

    [Fact]
    public async Task A_scalar_subquery_of_an_aggregate_without_group_by_always_has_a_value_for_count()
    {
        Assert.Equal("n,total: 0,null", (await Run([Empty], "SELECT (SELECT COUNT(*) FROM dbo.obs_none) AS n, (SELECT SUM(c) FROM dbo.obs_none) AS total;")).ToString());

        // With GROUP BY the subquery may return no row, which is NULL.
        Assert.Equal("n: null", (await Run([Empty], "SELECT (SELECT COUNT(*) FROM dbo.obs_none GROUP BY c) AS n;")).ToString());

        // A query without FROM returns one row; with a WHERE that fails, none.
        Assert.Equal("a,b: 1,null", (await Run([], "SELECT (SELECT 1) AS a, (SELECT 1 WHERE 1 = 0) AS b;")).ToString());
    }

    [Fact]
    public async Task For_json_over_an_aggregate_without_group_by_always_returns_its_one_object()
    {
        // Never the no-rows case of FOR JSON: the one row is always there, in the array or alone.
        Assert.Equal("JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{\"n\":0}]", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none FOR JSON PATH;")).ToString());
        Assert.Equal("JSON_F52E2B61-18A1-11d1-B105-00805F49916B: {\"n\":0}", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")).ToString());
        Assert.Equal("j: [{\"n\":0}]", (await Run([Empty], "SELECT (SELECT COUNT(*) AS n FROM dbo.obs_none FOR JSON PATH) AS j;")).ToString());
    }

    [Fact]
    public async Task Checksum_agg_grouping_id_and_approx_count_distinct_are_aggregates_that_make_one_row()
    {
        // Without GROUP BY each makes a query of no rows return one row, as every aggregate does; GROUPING_ID needs GROUP BY.
        string[] empty = ["CREATE TABLE dbo.obs_none (id int NOT NULL PRIMARY KEY, n int NOT NULL);"];
        var outcome = await Run(empty, "SELECT CHECKSUM_AGG(n) AS a, APPROX_COUNT_DISTINCT(n) AS b FROM dbo.obs_none;");
        Assert.Null(outcome.Error);
        Assert.Equal(["a,b: null,0"], outcome.Sets);
        outcome = await Run(empty, "INSERT INTO dbo.obs_none VALUES (1, 5), (2, 5); SELECT n, GROUPING_ID(n) AS g FROM dbo.obs_none GROUP BY ROLLUP (n);");
        Assert.Null(outcome.Error);
        Assert.Equal(["n,g: 5,0;null,1"], outcome.Sets);
    }

    [Fact]
    public async Task Rollup_cube_and_grouping_sets_add_rows_whose_grouped_columns_are_null()
    {
        // The super-aggregate rows hold NULL in the columns they roll up, whatever WHERE proved of them, and they are rows
        // of their own: a filter fixing a key no longer gives at most one row.
        Assert.Equal("c,n: 1,1;2,1;null,2", (await Run([Rows], "SELECT c, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE c IS NOT NULL GROUP BY ROLLUP (c) ORDER BY GROUPING(c), c;")).ToString());
        Assert.Equal("id,n: 1,1;null,1", (await Run([Rows], "SELECT id, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE id = 1 GROUP BY ROLLUP (id) ORDER BY GROUPING(id);")).ToString());
        Assert.Equal("id,n: 1,1;null,1", (await Run([Rows], "SELECT id, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE id = 1 GROUP BY CUBE (id) ORDER BY GROUPING(id);")).ToString());
        Assert.Equal("id,n: 1,1;null,1", (await Run([Rows], "SELECT id, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE id = 1 GROUP BY GROUPING SETS ((id), ()) ORDER BY GROUPING(id);")).ToString());
        Assert.Equal("id,n: 1,1;null,1", (await Run([Rows], "SELECT id, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE id = 1 GROUP BY id WITH ROLLUP ORDER BY GROUPING(id);")).ToString());
    }

    [Fact]
    public async Task Group_by_all_returns_a_group_for_every_value_where_rejects_with_null_aggregates()
    {
        // GROUP BY ALL (deprecated, still run) returns a group for each value of the grouped columns in every row read, WHERE
        // or not; WHERE only chooses the rows the aggregates read. So a group WHERE rejected has MAX NULL and COUNT_BIG 0, WHERE
        // proves nothing of a grouped column, and a filter fixing a key, or one never TRUE, still gives a row per group.
        Assert.Equal("c,high,n: null,null,0;1,abc,1;2,null,0", (await Run([Rows], "SELECT c, MAX(s) AS high, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE id = 1 GROUP BY ALL c ORDER BY c;")).ToString());
        Assert.Equal("c,n: null,0;1,1;2,1", (await Run([Rows], "SELECT c, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE c IS NOT NULL GROUP BY ALL c ORDER BY c;")).ToString());
        Assert.Equal("id,n: 1,1;2,0;3,0", (await Run([Rows], "SELECT id, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE id = 1 GROUP BY ALL id ORDER BY id;")).ToString());
        Assert.Equal("id,n: 1,0;2,0;3,0", (await Run([Rows], "SELECT id, COUNT_BIG(*) AS n FROM dbo.obs_val WHERE 1 = 0 GROUP BY ALL id ORDER BY id;")).ToString());
    }

    [Fact]
    public async Task An_aggregate_subquery_returns_its_row_even_when_its_where_rejects_the_outer_column()
    {
        // The outer row's c is null, so t.c = o.c keeps no row; but an aggregate without GROUP BY still returns one, in which
        // o.c is null. A filter on an enclosing query's column proves nothing in such a query's select list.
        Assert.Equal("j: {\"n\":0}", (await Run([Rows], """
            SELECT (SELECT o.c AS c, COUNT_BIG(*) AS n FROM dbo.obs_val AS t WHERE t.c = o.c FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j
            FROM dbo.obs_val AS o WHERE o.id = 3;
            """)).ToString());
        Assert.Equal("c,n: null,0", (await Run([Rows], "SELECT (SELECT o.c FROM dbo.obs_val AS t WHERE t.c = o.c HAVING COUNT(*) >= 0) AS c, (SELECT COUNT_BIG(*) FROM dbo.obs_val AS t WHERE t.c = o.c) AS n FROM dbo.obs_val AS o WHERE o.id = 3;")).ToString());
    }

    // ---- how many rows ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Offset_keeps_the_one_row_of_an_aggregate_query_only_when_it_skips_none()
    {
        Assert.Equal("n: 0", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none ORDER BY 1 OFFSET 0 ROWS;")).ToString());
        Assert.Equal("n: 0", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none ORDER BY 1 OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY;")).ToString());
        Assert.Equal("n: ", (await Run([Empty], "SELECT COUNT(*) AS n FROM dbo.obs_none ORDER BY 1 OFFSET 1 ROWS;")).ToString());
    }

    [Fact]
    public async Task A_filtered_unique_index_allows_duplicates_outside_its_filter()
    {
        // Unique only among the rows its filter keeps: several NULLs, or several equal values the filter leaves out.
        string[] setup = ["CREATE TABLE dbo.obs_filtered (id int NOT NULL PRIMARY KEY, code int NULL, INDEX ux_code UNIQUE (code) WHERE code > 0);"];
        Assert.Equal("", (await Run(setup, "INSERT INTO dbo.obs_filtered VALUES (1, NULL), (2, NULL), (3, -1), (4, -1);")).ToString());
        Assert.Equal(" ! 2601", (await Run(setup, "INSERT INTO dbo.obs_filtered VALUES (1, 5), (2, 5);")).ToString());
    }

    [Fact]
    public async Task A_disabled_unique_index_allows_duplicates()
    {
        // Disabled, it enforces nothing, so a key it declares no longer fixes one row; rebuilding it then fails on them.
        string[] setup = [
            "CREATE TABLE dbo.obs_disabled (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_obs_disabled UNIQUE);",
            "ALTER INDEX uq_obs_disabled ON dbo.obs_disabled DISABLE;",
        ];
        Assert.Equal("n: 2", (await Run(setup, "INSERT INTO dbo.obs_disabled VALUES (1, 5), (2, 5); SELECT COUNT(*) AS n FROM dbo.obs_disabled WHERE code = 5;")).ToString());
    }

    [Fact]
    public async Task A_key_added_by_alter_table_is_enforced_as_one_the_table_declares()
    {
        // A primary key can't be added over a nullable column (8111), so its columns are NOT NULL however it was added.
        Assert.Equal(8111, (await Run(["CREATE TABLE dbo.obs_late (id int NULL);"], "ALTER TABLE dbo.obs_late ADD CONSTRAINT pk_obs_late PRIMARY KEY (id);")).Error);

        // WITH NOCHECK doesn't apply to a unique key: rows already there that share a key, NULL included, refuse it (1505).
        Assert.Equal(1505, (await Run(
            ["CREATE TABLE dbo.obs_late (id int NOT NULL, code int NULL); INSERT INTO dbo.obs_late VALUES (1, NULL), (2, NULL);"],
            "ALTER TABLE dbo.obs_late WITH NOCHECK ADD CONSTRAINT uq_obs_late UNIQUE (code);")).Error);

        // Once added, NOCHECK CONSTRAINT can't disable it (11415, and ALL passes it over), so a second NULL is refused (2627);
        // only ALTER INDEX … DISABLE stops it, as for a key the table declares (A_disabled_unique_index_allows_duplicates).
        string[] added = ["CREATE TABLE dbo.obs_late (id int NOT NULL, code int NULL); ALTER TABLE dbo.obs_late WITH NOCHECK ADD CONSTRAINT uq_obs_late UNIQUE (code);"];
        Assert.Equal(11415, (await Run(added, "ALTER TABLE dbo.obs_late NOCHECK CONSTRAINT uq_obs_late;")).Error);
        Assert.Equal(2627, (await Run(added, "ALTER TABLE dbo.obs_late NOCHECK CONSTRAINT ALL; INSERT INTO dbo.obs_late VALUES (1, NULL), (2, NULL);")).Error);
        Assert.Equal("n: 2", (await Run([.. added, "ALTER INDEX uq_obs_late ON dbo.obs_late DISABLE;"], "INSERT INTO dbo.obs_late VALUES (1, NULL), (2, NULL); SELECT COUNT(*) AS n FROM dbo.obs_late;")).ToString());
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.obs_ne (id int NOT NULL, CONSTRAINT pk_obs_ne PRIMARY KEY NONCLUSTERED (id) NOT ENFORCED);")]
    [InlineData("CREATE TABLE dbo.obs_ne (id int NOT NULL, code int NOT NULL, CONSTRAINT uq_obs_ne UNIQUE (code) NOT ENFORCED);")]
    [InlineData("CREATE TABLE dbo.obs_ne (id int NOT NULL PRIMARY KEY NONCLUSTERED NOT ENFORCED);")]
    [InlineData("CREATE TABLE dbo.obs_ne (id int NOT NULL); ALTER TABLE dbo.obs_ne ADD CONSTRAINT pk_obs_ne PRIMARY KEY NONCLUSTERED (id) NOT ENFORCED;")]
    // NOT ENFORCED is Azure Synapse's and Fabric Warehouse's, where the key is never checked. SQL Server refuses it ("'NOT
    // ENFORCED' is not supported in this version of SQL Server"), so a key that says it describes no SQL Server table, and is
    // read as one that need not hold. 2022 doesn't read the words, and refuses them as a fault of syntax (156, 102).
    public async Task A_key_declared_not_enforced_is_refused(string declaration)
    {
        await server.RequireAsync();
        var error = (await Run([], declaration)).Error;
        Assert.True(server.Version == ServerVersion.V2022 ? error is 156 or 102 : error == 40514, $"error {error}");
    }

    [Theory]
    [InlineData("WITH a AS (SELECT 1 AS x), a AS (SELECT 2 AS y) SELECT * FROM a;")]
    [InlineData("WITH a AS (SELECT 1 AS x), A AS (SELECT 2 AS y) SELECT * FROM a;")]
    [InlineData("WITH a AS (SELECT 1 AS x), [a ] AS (SELECT 2 AS y) SELECT * FROM a;")]
    [InlineData("CREATE TABLE #w (id int); WITH a AS (SELECT id FROM #w), a AS (SELECT id FROM #w) UPDATE a SET id = id;")]
    // SQL Server refuses a WITH that names a CTE twice ("Duplicate common table expression name"), trailing spaces ignored, under
    // the test database's collation, which compares names without case. Observed by hand: under Latin1_General_CS_AS it takes a
    // and A for two CTEs, and still refuses a and [a ]; under a collation that ignores accents it refuses a and á. CommonTables
    // refuses a pair the collation surely takes for one, and leaves the reader unknown where it may not.
    public async Task A_with_that_names_a_cte_twice_is_refused(string batch) =>
        Assert.Equal(239, (await Run([], batch)).Error);

    [Fact]
    public async Task A_unique_index_created_after_its_table_is_enforced_as_one_the_table_declares()
    {
        // Rows already there that share a key, NULL included, refuse it (1505): CREATE INDEX has no NOCHECK.
        Assert.Equal(1505, (await Run(
            ["CREATE TABLE dbo.obs_indexed (id int NOT NULL, code int NULL); INSERT INTO dbo.obs_indexed VALUES (1, NULL), (2, NULL);"],
            "CREATE UNIQUE INDEX ux_obs_indexed ON dbo.obs_indexed (code);")).Error);

        // Once created, a second NULL is refused as a second 5 is (2601), as in a key the table declares: NULLs count as equal, so
        // at most one row has NULL in a nullable column of it. A filter (WHERE) leaves the rows outside it free, as declared in the
        // table (A_filtered_unique_index_allows_duplicates_outside_its_filter).
        string[] created = ["CREATE TABLE dbo.obs_indexed (id int NOT NULL, code int NULL); CREATE UNIQUE INDEX ux_obs_indexed ON dbo.obs_indexed (code);"];
        Assert.Equal(" ! 2601", (await Run(created, "INSERT INTO dbo.obs_indexed VALUES (1, NULL), (2, NULL);")).ToString());
        Assert.Equal(" ! 2601", (await Run(created, "INSERT INTO dbo.obs_indexed VALUES (1, 5), (2, 5);")).ToString());
        Assert.Equal("", (await Run(
            ["CREATE TABLE dbo.obs_indexed (id int NOT NULL, code int NULL); CREATE UNIQUE INDEX ux_obs_indexed ON dbo.obs_indexed (code) WHERE code > 0;"],
            "INSERT INTO dbo.obs_indexed VALUES (1, NULL), (2, NULL), (3, -1), (4, -1);")).ToString());

        // Disabled, or replaced by an index that isn't unique (DROP_EXISTING), it enforces nothing.
        Assert.Equal("n: 2", (await Run([.. created, "ALTER INDEX ux_obs_indexed ON dbo.obs_indexed DISABLE;"], "INSERT INTO dbo.obs_indexed VALUES (1, 5), (2, 5); SELECT COUNT(*) AS n FROM dbo.obs_indexed;")).ToString());
        Assert.Equal("n: 2", (await Run(
            [.. created, "CREATE INDEX ux_obs_indexed ON dbo.obs_indexed (code) WITH (DROP_EXISTING = ON);"],
            "INSERT INTO dbo.obs_indexed VALUES (1, 5), (2, 5); SELECT COUNT(*) AS n FROM dbo.obs_indexed;")).ToString());
    }

    [Fact]
    public async Task A_dropped_key_holds_no_longer_and_its_primary_keys_columns_stay_not_null()
    {
        // Dropped in a procedure, as anywhere a statement may run, by ALTER TABLE … DROP CONSTRAINT (the keyword is optional:
        // DROP name drops it too) or DROP INDEX … ON, a key takes duplicates. The column a primary key made NOT NULL (it declares
        // neither) stays NOT NULL.
        string[] setup = [
            "CREATE TABLE dbo.obs_dropped (id int CONSTRAINT pk_obs_dropped PRIMARY KEY, code int NULL, INDEX ux_obs_dropped UNIQUE (code));",
            "CREATE PROCEDURE dbo.obs_drop_keys AS BEGIN ALTER TABLE dbo.obs_dropped DROP CONSTRAINT pk_obs_dropped; DROP INDEX ux_obs_dropped ON dbo.obs_dropped; END",
        ];
        string[] without = [
            "CREATE TABLE dbo.obs_dropped (id int NOT NULL CONSTRAINT uq_obs_dropped UNIQUE);",
            "CREATE PROCEDURE dbo.obs_drop_keys AS ALTER TABLE dbo.obs_dropped DROP uq_obs_dropped;",
        ];
        Assert.Equal("n: 2", (await Run(without, "EXEC dbo.obs_drop_keys; INSERT INTO dbo.obs_dropped VALUES (1), (1); SELECT COUNT(*) AS n FROM dbo.obs_dropped;")).ToString());
        Assert.Equal(
            "n,id_nullable: 4,0",
            (await Run(setup, """
                EXEC dbo.obs_drop_keys;
                INSERT INTO dbo.obs_dropped VALUES (1, 5), (1, 5), (2, NULL), (2, NULL);
                SELECT COUNT(*) AS n, (SELECT CAST(c.is_nullable AS int) FROM sys.columns AS c WHERE c.object_id = OBJECT_ID('dbo.obs_dropped') AND c.name = 'id') AS id_nullable
                FROM dbo.obs_dropped;
                """)).ToString());
    }

    [Fact]
    public async Task Top_1_and_fetch_1_give_at_most_one_row_but_with_ties_gives_more()
    {
        Assert.Equal("id: 1", (await Run([Rows], "SELECT TOP (1) id FROM dbo.obs_val ORDER BY id;")).ToString());
        Assert.Equal("id: ", (await Run([Empty], "SELECT TOP (1) id FROM dbo.obs_none ORDER BY id;")).ToString());
        Assert.Equal("id: 2", (await Run([Rows], "SELECT id FROM dbo.obs_val ORDER BY id OFFSET 1 ROWS FETCH NEXT 1 ROWS ONLY;")).ToString());
        Assert.Equal("id: 1;2", (await Run([Rows, "UPDATE dbo.obs_val SET c = 1 WHERE id = 2;"], "SELECT TOP (1) WITH TIES id FROM dbo.obs_val ORDER BY c DESC;")).ToString());
    }

    private const string Keys = """
        CREATE TABLE dbo.obs_key (
            id int NOT NULL CONSTRAINT pk_obs_key PRIMARY KEY,
            code varchar(10) NULL CONSTRAINT uq_obs_key_code UNIQUE,
            a int NULL, b int NULL,
            CONSTRAINT uq_obs_key_ab UNIQUE (a, b));
        """;

    [Fact]
    public async Task A_unique_constraint_allows_one_null_only()
    {
        // SQL Server treats NULLs as equal in a unique constraint: a second NULL is a duplicate key (2627), so a filter
        // `code IS NULL` fixes at most one row too.
        Assert.Equal(" ! 2627", (await Run([Keys], "INSERT INTO dbo.obs_key (id, code, a) VALUES (1, NULL, 1), (2, NULL, 2);")).ToString());
        Assert.Equal(" ! 2627", (await Run([Keys], "INSERT INTO dbo.obs_key (id, code, a, b) VALUES (1, 'x', NULL, 5), (2, 'y', NULL, 5);")).ToString());
        Assert.Equal("", (await Run([Keys], "INSERT INTO dbo.obs_key (id, code, a, b) VALUES (1, 'x', NULL, 5), (2, 'y', NULL, 6);")).ToString());
    }

    [Fact]
    public async Task A_comparison_that_converts_the_key_can_match_several_rows()
    {
        // varchar has lower precedence than int, so code = 5 converts code to int, and '5' and '05' both equal 5: a key
        // compared with a value of another type does not fix one row.
        Assert.Equal("id: 1;2", (await Run([Keys, "INSERT INTO dbo.obs_key (id, code, a) VALUES (1, '5', 1), (2, '05', 2);"], "SELECT id FROM dbo.obs_key WHERE code = 5 ORDER BY id;")).ToString());
        Assert.Equal("id: 1", (await Run([Keys, "INSERT INTO dbo.obs_key (id, code, a) VALUES (1, '5', 1), (2, '05', 2);"], "SELECT id FROM dbo.obs_key WHERE code = '5' ORDER BY id;")).ToString());
    }

    [Fact]
    public async Task A_binary_key_compared_with_text_can_match_several_rows()
    {
        // The key is converted to text and compared under the text's collation, where 0x61 and 0x41 are 'a' and 'A'.
        const string Setup = """
            CREATE TABLE dbo.obs_fixed (k binary(1) NOT NULL PRIMARY KEY, x int NOT NULL); INSERT INTO dbo.obs_fixed VALUES (0x61, 1), (0x41, 2);
            CREATE TABLE dbo.obs_varying (k varbinary(10) NOT NULL PRIMARY KEY, x int NOT NULL); INSERT INTO dbo.obs_varying VALUES (0x61, 1), (0x41, 2);
            """;

        Assert.Equal("x: 1;2", (await Run([Setup], "SELECT x FROM dbo.obs_fixed WHERE k = 'a' ORDER BY x;")).ToString());
        Assert.Equal("x: 1;2", (await Run([Setup], "SELECT x FROM dbo.obs_varying WHERE k = 'a' ORDER BY x;")).ToString());
        Assert.Equal("x: 1;2", (await Run([Setup], "DECLARE @k varchar(5) = 'a'; SELECT x FROM dbo.obs_varying WHERE k = @k ORDER BY x;")).ToString());
    }

    [Fact]
    public async Task A_varchar_key_under_a_sql_collation_compared_with_nvarchar_can_match_several_rows()
    {
        // Under a SQL_ collation varchar compares by the collation's own rules but nvarchar by Unicode's, where more strings
        // are equal: a unique varchar key compared with an nvarchar value can match more than one row.
        string[] setup = [
            "CREATE TABLE dbo.obs_sqlkey (id int NOT NULL PRIMARY KEY, code varchar(10) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL UNIQUE);",
            "INSERT INTO dbo.obs_sqlkey VALUES (1, 'ss'), (2, 'ß');",
        ];
        Assert.Equal("id: 1", (await Run(setup, "SELECT id FROM dbo.obs_sqlkey WHERE code = 'ss' ORDER BY id;")).ToString());
        Assert.Equal("id: 1;2", (await Run(setup, "SELECT id FROM dbo.obs_sqlkey WHERE code = N'ss' ORDER BY id;")).ToString());
    }

    // ---- ANSI_NULLS ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_procedure_created_with_ansi_nulls_off_keeps_a_null_that_equals_a_null_variable()
    {
        // The setting is the one in force when the procedure is created, not the caller's. Off, c = @x is TRUE when both are
        // null, so the comparison no longer proves c non-null; a comparison of two columns is not affected.
        string[] setup = [Rows, "SET ANSI_NULLS OFF;", "CREATE PROCEDURE dbo.obs_off @x int AS SELECT id FROM dbo.obs_val WHERE c = @x ORDER BY id;",
            "CREATE PROCEDURE dbo.obs_off_columns AS SELECT a.id FROM dbo.obs_val AS a JOIN dbo.obs_val AS b ON b.c = a.c ORDER BY a.id;", "SET ANSI_NULLS ON;"];
        Assert.Equal("id: 3", (await Run(setup, "EXEC dbo.obs_off NULL;")).ToString());
        Assert.Equal("id: 1;2", (await Run(setup, "EXEC dbo.obs_off_columns;")).ToString());
    }

    /// <summary>Every pairing of NULL and a value in two columns: 1 both NULL, 2 and 3 one, 4 equal, 5 not.</summary>
    private const string Pairs = """
        CREATE TABLE dbo.obs_pair (id int NOT NULL PRIMARY KEY, a int NULL, b int NULL);
        INSERT INTO dbo.obs_pair VALUES (1, NULL, NULL), (2, NULL, 5), (3, 5, NULL), (4, 5, 5), (5, 5, 6);
        """;

    /// <summary>The ids of the pairs that <paramref name="where"/> keeps, @n NULL, in a procedure created with ANSI_NULLS off, and with it on.</summary>
    private async Task<(string Off, string On)> KeptPairs(string where)
    {
        var body = $"@n int = NULL AS SELECT p.id FROM dbo.obs_pair AS p WHERE {where} ORDER BY p.id;";
        string[] setup = [Pairs, "SET ANSI_NULLS OFF;", $"CREATE PROCEDURE dbo.obs_off {body}", "SET ANSI_NULLS ON;", $"CREATE PROCEDURE dbo.obs_on {body}"];
        return ((await Run(setup, "EXEC dbo.obs_off;")).ToString(), (await Run(setup, "EXEC dbo.obs_on;")).ToString());
    }

    [Theory]
    [InlineData("p.a IN (p.b)", "id: 1;4", "id: 4")]
    [InlineData("p.a IN (p.b, 99)", "id: 1;4", "id: 4")]
    [InlineData("p.a IN (SELECT p.b)", "id: 1;4", "id: 4")]
    [InlineData("p.a IN (SELECT q.b FROM dbo.obs_pair AS q)", "id: 1;2;3;4;5", "id: 3;4;5")]
    [InlineData("NOT (p.a NOT IN (p.b))", "id: 1;4", "id: 4")]
    [InlineData("NOT (p.a NOT IN (SELECT p.b))", "id: 1;4", "id: 4")]
    [InlineData("p.a NOT IN (p.b)", "id: 2;3;5", "id: 5")]
    [InlineData("p.a = ANY (SELECT p.b)", "id: 1;4", "id: 4")]
    [InlineData("p.a = ALL (SELECT p.b)", "id: 1;4", "id: 4")]
    [InlineData("CASE p.a WHEN p.b THEN 1 ELSE 0 END = 1", "id: 1;4", "id: 4")]
    [InlineData("CASE p.a WHEN p.b + 0 THEN 1 ELSE 0 END = 1", "id: 1;4", "id: 4")]
    public async Task In_and_a_simple_case_match_null_with_null_under_ansi_nulls_off_whatever_they_compare(string where, string off, string on) =>
        Assert.Equal((off, on), await KeptPairs(where));

    [Theory]
    [InlineData("p.a = p.b", "id: 4")]
    [InlineData("NOT (p.a <> p.b)", "id: 4")]
    [InlineData("p.a = p.b + 0", "id: 4")]
    [InlineData("p.a = (SELECT p.b)", "id: 4")]
    [InlineData("CASE WHEN p.a = p.b THEN 1 ELSE 0 END = 1", "id: 4")]
    [InlineData("p.a >= p.b", "id: 4")]
    [InlineData("p.a BETWEEN p.b AND p.b", "id: 4")]
    [InlineData("p.a = CAST(@n AS int)", "id: ")]
    [InlineData("p.a = (SELECT @n)", "id: ")]
    [InlineData("p.a >= @n", "id: ")]
    [InlineData("p.a BETWEEN @n AND @n", "id: ")]
    [InlineData("p.a LIKE @n", "id: ")]
    [InlineData("EXISTS (SELECT 1 FROM (SELECT NULL AS q) AS d WHERE p.a = d.q)", "id: ")]
    [InlineData("EXISTS (SELECT 1 FROM (VALUES (@n)) AS d (q) WHERE p.a = d.q)", "id: ")]
    public async Task Two_columns_an_order_and_like_match_no_null_under_ansi_nulls_off(string where, string kept) =>
        Assert.Equal((kept, kept), await KeptPairs(where));

    [Theory]
    [InlineData("@n = p.b", "id: 1;3")]
    [InlineData("p.b = @n", "id: 1;3")]
    [InlineData("p.b = (@n)", "id: 1;3")]
    [InlineData("p.b = +@n", "id: 1;3")]
    [InlineData("p.b = NULL", "id: 1;3")]
    [InlineData("@n <> p.b", "id: 2;4;5")]
    public async Task A_variable_equal_to_a_column_may_be_null_under_ansi_nulls_off(string where, string off) =>
        // Every row is kept with @n NULL, so the comparison proves nothing of the variable; with the setting on none is.
        Assert.Equal((off, "id: "), await KeptPairs(where));

    [Theory]
    [InlineData("SELECT p.id FROM dbo.obs_pair AS p WHERE p.a = p.b OPTION (RECOMPILE);", "id: 4")]
    [InlineData("SELECT p.id FROM dbo.obs_pair AS p CROSS JOIN (SELECT @n AS q) AS d WHERE p.a = d.q AND p.id < 3 OPTION (RECOMPILE);", "id: ")]
    [InlineData("SELECT p.id FROM dbo.obs_pair AS p CROSS JOIN (SELECT NULL AS q) AS d WHERE p.a = d.q AND p.id < 3;", "id: ")]
    [InlineData("SELECT p.id FROM dbo.obs_pair AS p JOIN dbo.obs_pair AS r ON r.b = p.a WHERE r.b = @n OPTION (RECOMPILE);", "id: ")]
    public async Task Two_columns_match_no_null_under_ansi_nulls_off_though_one_holds_a_variable_or_only_null(string query, string kept)
    {
        // RECOMPILE puts the variable's value in the plan as a constant, and the last query makes p.a = @n follow from its two conditions.
        string[] setup = [Pairs, "SET ANSI_NULLS OFF;", $"CREATE PROCEDURE dbo.obs_off @n int = NULL AS {query}", "SET ANSI_NULLS ON;"];
        Assert.Equal(kept, (await Run(setup, "EXEC dbo.obs_off;")).ToString());
    }

    [Theory]
    [InlineData("DECLARE @v int;")]
    [InlineData("DECLARE @v int = 5; SET @v = NULL;")]
    [InlineData("DECLARE @v int; SELECT @v = r.a FROM dbo.obs_pair AS r WHERE r.id = 1;")]
    public async Task A_variable_is_null_beside_a_column_under_ansi_nulls_off_wherever_its_value_came_from(string assigned)
    {
        // The key is never null, and <> of it is TRUE for a NULL variable.
        string[] setup = [Pairs, "SET ANSI_NULLS OFF;", $"CREATE PROCEDURE dbo.obs_equal AS {assigned} SELECT @v AS v FROM dbo.obs_pair AS p WHERE @v = p.b AND p.id = 1;",
            $"CREATE PROCEDURE dbo.obs_unequal AS {assigned} SELECT @v AS v FROM dbo.obs_pair AS p WHERE @v <> p.id AND p.id = 1;", "SET ANSI_NULLS ON;"];
        Assert.Equal("v: null", (await Run(setup, "EXEC dbo.obs_equal;")).ToString());
        Assert.Equal("v: null", (await Run(setup, "EXEC dbo.obs_unequal;")).ToString());
    }

    [Fact]
    public async Task A_computed_columns_simple_case_and_in_match_null_by_its_tables_ansi_nulls()
    {
        const string Columns = "(a int NULL, b int NULL, c AS (CASE a WHEN b THEN a ELSE 7 END), i AS (CASE WHEN a IN (b) THEN a ELSE 7 END), e AS (CASE WHEN a = b THEN a ELSE 7 END));";
        string[] setup = ["SET ANSI_NULLS OFF;", "CREATE TABLE dbo.obs_off " + Columns, "SET ANSI_NULLS ON;", "CREATE TABLE dbo.obs_on " + Columns,
            "INSERT dbo.obs_off (a, b) VALUES (NULL, NULL); INSERT dbo.obs_on (a, b) VALUES (NULL, NULL);"];
        Assert.Equal("c,i,e: null,null,7", (await Run(setup, "SELECT o.c, o.i, o.e FROM dbo.obs_off AS o;")).ToString());
        Assert.Equal("c,i,e: 7,7,7", (await Run(setup, "SELECT o.c, o.i, o.e FROM dbo.obs_on AS o;")).ToString());
    }

    [Fact]
    public async Task An_aggregate_equal_to_a_column_is_never_null_under_ansi_nulls_off()
    {
        // = is not affected here either, and IN is: only the pair of two NULLs tells them apart.
        string[] setup = [Pairs, "SET ANSI_NULLS OFF;", "CREATE PROCEDURE dbo.obs_eq AS SELECT p.id FROM dbo.obs_pair AS p GROUP BY p.id, p.b HAVING MAX(p.a) = p.b ORDER BY p.id;",
            "CREATE PROCEDURE dbo.obs_in AS SELECT p.id FROM dbo.obs_pair AS p GROUP BY p.id, p.b HAVING MAX(p.a) IN (p.b) ORDER BY p.id;", "SET ANSI_NULLS ON;"];
        Assert.Equal("id: 4", (await Run(setup, "EXEC dbo.obs_eq;")).ToString());
        Assert.Equal("id: 1;4", (await Run(setup, "EXEC dbo.obs_in;")).ToString());
    }

    [Fact]
    public async Task A_view_and_an_inline_function_match_null_by_the_setting_they_were_created_with()
    {
        string[] setup = [Pairs, "SET ANSI_NULLS OFF;", "CREATE VIEW dbo.obs_view AS SELECT p.id FROM dbo.obs_pair AS p WHERE p.a IN (p.b);",
            "CREATE FUNCTION dbo.obs_inline() RETURNS TABLE AS RETURN SELECT p.id FROM dbo.obs_pair AS p WHERE p.a IN (SELECT p.b);", "SET ANSI_NULLS ON;"];
        Assert.Equal("id: 1;4", (await Run(setup, "SELECT v.id FROM dbo.obs_view AS v ORDER BY v.id;")).ToString());
        Assert.Equal("id: 1;4", (await Run(setup, "SELECT f.id FROM dbo.obs_inline() AS f ORDER BY f.id;")).ToString());
    }
}

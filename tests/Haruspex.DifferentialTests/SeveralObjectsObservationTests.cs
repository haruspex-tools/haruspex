using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server writes for <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> over more than one row, and what each reader of that text makes of it:
/// what the warning HAR2111 says (decision 0240). Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class SeveralObjectsObservationTests(SqlServerFixture server)
{
    private const string Rows = """
        CREATE TABLE #item (id int NOT NULL PRIMARY KEY, qty int NOT NULL); INSERT #item VALUES (1, 5), (2, 5);
        CREATE TABLE #line (item_id int NOT NULL, n int NOT NULL, PRIMARY KEY (item_id, n)); INSERT #line VALUES (1, 1), (1, 2), (1, 3), (2, 4);
        """;

    /// <summary>Two rows' text: <c>{"id":1},{"id":2}</c>.</summary>
    private const string Two = "(SELECT i.id FROM #item AS i ORDER BY i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";

    private Task<CallOutcome> Run(string call) => ObservedCall.Run(server, [], $"{Rows} {call}", errorsAsMessages: false);

    [Theory]
    [InlineData("json_query({0})", """{"id":1}""")]
    [InlineData("json_query({0}, '$')", """{"id":1}""")]
    [InlineData("json_query(ISNULL({0}, '[]'))", """{"id":1}""")]
    [InlineData("(SELECT STRING_AGG(o.value, ';') FROM OPENJSON({0}) AS o)", "1")]
    [InlineData("(SELECT STRING_AGG(o.id, ';') FROM OPENJSON({0}) WITH (id int) AS o)", "1")]
    [InlineData("json_value({0}, '$.id')", "1")]
    [InlineData("TRY_CAST({0} AS json)", "null")]
    [InlineData("TRY_CONVERT(json, {0})", "null")]
    [InlineData("ISJSON({0})", "0")]
    [InlineData("'[' + {0} + ']'", """[{"id":1},{"id":2}]""")]
    public async Task A_reader_of_two_objects_takes_the_first_or_none_without_an_error(string read, string value)
    {
        await server.NeedsAnyInAsync(read);
        Assert.Equal($"d: {value}", (await Run($"SELECT {string.Format(null, read, Two)} AS d;")).ToString());
    }

    [Theory]
    [InlineData("REPLACE({0}, '/', '-')", """{"id":1},{"id":2}""")]
    [InlineData("LTRIM({0})", """{"id":1},{"id":2}""")]
    [InlineData("CAST(DECOMPRESS(COMPRESS({0})) AS nvarchar(max))", """{"id":1},{"id":2}""")]
    [InlineData("{0} + N''", """{"id":1},{"id":2}""")]
    [InlineData("""N'{{"item":' + {0} + N'}}'""", """{"item":{"id":1},{"id":2}}""")]
    [InlineData("'[' + ISNULL({0}, '') + ']'", """[{"id":1},{"id":2}]""")]
    [InlineData("""N'[{{"id":0}},' + {0} + N']'""", """[{"id":0},{"id":1},{"id":2}]""")]
    public async Task Text_changed_or_joined_holds_every_object_still(string value, string text) =>
        Assert.Equal($"d: {text}", (await Run($"SELECT {string.Format(null, value, Two)} AS d;")).ToString());

    [Theory]
    [InlineData("INSERT @box VALUES (1, {0});")]
    [InlineData("INSERT @box SELECT 1, {0};")]
    [InlineData("MERGE @box AS b USING (SELECT 1 AS id) AS s ON b.id = s.id WHEN NOT MATCHED THEN INSERT VALUES (s.id, {0});")]
    public async Task A_table_stores_two_objects_without_an_error(string write) =>
        Assert.Equal("""d: {"id":1},{"id":2}""", (await Run($"DECLARE @box TABLE (id int, doc nvarchar(max)); {string.Format(null, write, Two)} SELECT b.doc AS d FROM @box AS b;")).ToString());

    [Theory]
    [InlineData("t.k = ISNULL(@n, 0)", "3")]
    [InlineData("t.k = CAST(@n AS int)", "3")]
    [InlineData("t.k = ISNULL(@v, '')", "1")]
    [InlineData("t.big = CAST(9007199254740992 AS float)", "2")]
    [InlineData("t.big = ISNULL(CAST(9007199254740992 AS numeric(38, 0)), 0)", "1")]
    public async Task A_key_converted_to_the_type_it_is_compared_with_can_match_several_rows(string condition, string rows) =>
        Assert.Equal($"n: {rows}", (await Run($"""
            CREATE TABLE #tag (k varchar(9) NOT NULL PRIMARY KEY, big bigint NOT NULL UNIQUE);
            INSERT #tag VALUES ('1', 9007199254740992), ('01', 9007199254740993), (' 1', 1);
            DECLARE @n int = 1, @v varchar(9) = '1'; SELECT COUNT(*) AS n FROM #tag AS t WHERE {condition};
            """)).ToString());

    [Theory]
    [InlineData("i.id", """{"id":1},{"id":1},{"id":1}""")]
    [InlineData("i.id, 1 AS one", """{"id":1,"one":1},{"id":1,"one":1},{"id":1,"one":1}""")]
    [InlineData("i.id, l.n * 2 AS d", """{"id":1,"d":2},{"id":1,"d":4},{"id":1,"d":6}""")]
    [InlineData("i.id, l.n * 2 AS d, l.n", """{"id":1,"d":2,"l":[{"n":1},{"n":2},{"n":3}]}""")]
    public async Task Auto_writes_one_object_for_each_row_unless_another_table_s_column_nests_them(string columns, string text) =>
        Assert.EndsWith($": {text}", (await Run($"SELECT {columns} FROM #item AS i JOIN #line AS l ON l.item_id = i.id WHERE i.id = 1 ORDER BY l.n FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")).ToString(), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT json_query(@j, '$') AS d;", """{"id":1}""")]
    [InlineData("SELECT o.value AS d FROM OPENJSON(@j) AS o;", "1")]
    public async Task A_variable_that_holds_two_objects_is_read_as_they_are(string read, string value) =>
        Assert.Equal($"d: {value}", (await Run($"DECLARE @j nvarchar(max) = {Two}; {read}")).ToString());

    [Theory]
    [InlineData("SELECT CAST({0} AS json) AS d;")]
    [InlineData("SELECT CONVERT(json, {0}) AS d;")]
    [InlineData("DECLARE @d json = {0}; SELECT @d AS d;")]
    [InlineData("SELECT json_modify({0}, '$.id', 9) AS d;")]
    [InlineData("SELECT json_value((SELECT v.a, v.b FROM (VALUES (1, NULL), (NULL, 2)) AS v (a, b) ORDER BY v.b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), '$.b') AS d;")]
    public async Task A_conversion_to_json_and_a_reader_that_goes_past_the_first_object_fail(string batch)
    {
        await server.NeedsAnyInAsync(batch);
        Assert.Equal(13609, (await Run(string.Format(null, batch, Two))).Error);
    }

    [Theory]
    [InlineData("SELECT TOP (1) WITH TIES i.id FROM #item AS i ORDER BY i.qty", """{"id":1},{"id":2}""")]
    [InlineData("SELECT i.id, l.n FROM #item AS i JOIN #line AS l ON l.item_id = i.id WHERE i.id = 1 ORDER BY l.n", """{"id":1,"l":[{"n":1},{"n":2},{"n":3}]}""")]
    [InlineData("SELECT 1 AS one, i.id, l.n FROM #item AS i JOIN #line AS l ON l.item_id = i.id WHERE i.id = 1 ORDER BY l.n", """{"one":1,"id":1,"l":[{"n":1},{"n":2},{"n":3}]}""")]
    [InlineData("SELECT x.id, l.n FROM (SELECT TOP (1) i.id FROM #item AS i ORDER BY i.id) AS x JOIN #line AS l ON l.item_id = x.id ORDER BY l.n", """{"id":1,"l":[{"n":1},{"n":2},{"n":3}]}""")]
    [InlineData("WITH x AS (SELECT i.id FROM #item AS i WHERE i.id = 1) SELECT x.id, l.n FROM x JOIN #line AS l ON l.item_id = x.id ORDER BY l.n", """{"id":1,"l":[{"n":1},{"n":2},{"n":3}]}""")]
    [InlineData("WITH m AS (SELECT MAX(i.qty) AS most FROM #item AS i) SELECT m.most FROM m", """{"most":5}""")]
    [InlineData("SELECT l.n, i.id FROM #item AS i JOIN #line AS l ON l.item_id = i.id WHERE i.id = 1 ORDER BY l.n", """{"n":1,"i":[{"id":1}]},{"n":2,"i":[{"id":1}]},{"n":3,"i":[{"id":1}]}""")]
    [InlineData("SELECT i.id, l.n FROM #line AS l LEFT JOIN #item AS i ON i.id = 1 AND l.n IN (1, 3) ORDER BY l.n", """{"id":1,"l":[{"n":1}]},{"l":[{"n":2}]},{"id":1,"l":[{"n":3}]},{"l":[{"n":4}]}""")]
    [InlineData("SELECT x.id, l.n FROM #line AS l CROSS APPLY (SELECT TOP (1) i.id FROM #item AS i WHERE i.id = l.item_id) AS x ORDER BY l.n", """{"id":1,"l":[{"n":1},{"n":2},{"n":3}]},{"id":2,"l":[{"n":4}]}""")]
    public async Task Auto_writes_one_object_for_each_row_of_its_outermost_table_that_stays_the_same(string query, string text) =>
        Assert.EndsWith($": {text}", (await Run($"{query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")).ToString(), StringComparison.Ordinal);

    // ---- a body's own table filled once -------------------------------------------------------------------------------

    /// <summary>What a body's own table holds, on SQL Server 2025 RTM-CU10: <paramref name="rows"/> of them, once its statements have run.</summary>
    private async Task Holds(string statements, string table, int rows, params string[] objects) =>
        Assert.Equal($"n: {rows}", (await ObservedCall.Run(server, objects, $"SET NOCOUNT ON; {statements} SELECT COUNT(*) AS n FROM {table};", errorsAsMessages: false)).ToString());

    [Theory]
    [InlineData("CREATE TABLE #t (n int NULL); INSERT #t (n) SELECT SUM(o.object_id) FROM sys.objects AS o WHERE 1 = 0;", "#t")]
    [InlineData("SELECT SUM(o.object_id) AS n INTO #t FROM sys.objects AS o WHERE 1 = 0;", "#t")]
    [InlineData("CREATE TABLE #t (n int NOT NULL DEFAULT 3); INSERT #t DEFAULT VALUES;", "#t")]
    [InlineData("DECLARE @t TABLE (n int NULL); INSERT @t (n) SELECT COUNT(*) FROM sys.objects AS o;", "@t")]
    public Task A_table_filled_once_by_a_query_of_one_row_holds_one(string statements, string table) => Holds(statements, table, 1);

    /// <summary>Rolled back to a savepoint, since the call runs in a transaction of the test's own.</summary>
    [Theory]
    [InlineData("SAVE TRAN before; DELETE #t; ROLLBACK TRAN before;")]
    [InlineData("SAVE TRAN before; TRUNCATE TABLE #t; ROLLBACK TRAN before;")]
    [InlineData("SAVE TRAN before; EXEC (N'DROP TABLE #t;'); ROLLBACK TRAN before;")]
    public Task Rows_a_rollback_brings_back_are_beside_the_ones_inserted_after_it(string undone) =>
        Holds($"CREATE TABLE #t (n int NULL); INSERT #t (n) VALUES (1); {undone} INSERT #t (n) VALUES (2);", "#t", 2);

    [Theory]
    [InlineData("WHILE @i < 3 BEGIN DECLARE @t TABLE (n int NULL); INSERT @t (n) VALUES (@i); SET @i += 1; END;", 3)]
    [InlineData("again: DECLARE @t TABLE (n int NULL); INSERT @t (n) VALUES (@i); SET @i += 1; IF @i < 2 GOTO again;", 2)]
    public Task A_table_variable_s_declare_that_runs_again_empties_nothing(string filled, int rows) => Holds($"DECLARE @i int = 0; {filled}", "@t", rows);

    [Theory]
    [InlineData("INSERT dbo.child (id, parent_id) VALUES (2, 1);")]
    [InlineData("UPDATE dbo.child SET parent_id = 1;")]
    [InlineData("DELETE dbo.parent WHERE id = 1;")]
    public Task A_trigger_adds_to_the_temporary_table_of_the_body_whose_write_fires_it(string write) => Holds(
        $"CREATE TABLE #t (n int NULL); INSERT #t (n) VALUES (1); {write}",
        "#t",
        2,
        "CREATE TABLE dbo.parent (id int NOT NULL PRIMARY KEY); INSERT dbo.parent VALUES (1);",
        "CREATE TABLE dbo.child (id int NOT NULL PRIMARY KEY, parent_id int NOT NULL REFERENCES dbo.parent (id) ON DELETE CASCADE); INSERT dbo.child VALUES (1, 1);",
        "CREATE TRIGGER dbo.tr_child ON dbo.child AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; INSERT #t (n) VALUES (9); END;");

    // ---- a key fixed outside a name -----------------------------------------------------------------------------------

    private static readonly string[] Named =
    [
        "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, qty int NOT NULL); INSERT dbo.item VALUES (1, 5), (2, 5);",
        "CREATE TABLE dbo.line (id int NOT NULL PRIMARY KEY, item_id int NULL, n int NOT NULL); INSERT dbo.line VALUES (1, 1, 1), (2, 1, 2), (3, 2, 3), (4, NULL, 4), (5, NULL, 5);",
    ];

    [Theory]
    [InlineData("SELECT l.id, i.qty FROM dbo.line AS l JOIN dbo.item AS i ON i.id = l.item_id", "id = 1", 1)]
    [InlineData("SELECT l.id, i.qty FROM dbo.line AS l LEFT JOIN dbo.item AS i ON i.id = l.item_id", "id = 4", 1)]
    [InlineData("SELECT l.item_id AS id, SUM(l.n) AS n FROM dbo.line AS l GROUP BY l.item_id", "id = 1", 1)]
    [InlineData("SELECT l.item_id AS id, SUM(l.n) AS n FROM dbo.line AS l GROUP BY l.item_id", "id IS NULL", 1)]
    [InlineData("SELECT i.id, x.n FROM dbo.item AS i CROSS APPLY (SELECT TOP (1) l.n FROM dbo.line AS l WHERE l.item_id = i.id ORDER BY l.n) AS x", "id = 1", 1)]
    [InlineData("SELECT i.id, l.n FROM dbo.item AS i JOIN dbo.line AS l ON l.item_id = i.id", "id = 1", 2)]
    [InlineData("SELECT i.id, l.n FROM dbo.line AS l LEFT JOIN dbo.item AS i ON i.id = l.item_id", "id IS NULL", 2)]
    [InlineData("SELECT x.id, l.n FROM dbo.line AS l CROSS APPLY (SELECT i.id FROM dbo.item AS i WHERE i.qty > l.n) AS x", "id = 1", 4)]
    [InlineData("SELECT x.id, l.n FROM dbo.line AS l CROSS APPLY (SELECT i.id, l.id AS line_id FROM dbo.item AS i) AS x WHERE l.id = x.line_id", "id = 1", 5)]
    [InlineData("SELECT l.item_id AS id, SUM(l.n) AS n FROM dbo.line AS l GROUP BY ROLLUP (l.item_id)", "id IS NULL", 2)]
    [InlineData("SELECT l.item_id AS id, SUM(l.n) AS n FROM dbo.line AS l GROUP BY l.item_id WITH ROLLUP", "id IS NULL", 2)]
    [InlineData("SELECT l.id, i.id AS b FROM dbo.line AS l CROSS JOIN dbo.item AS i CROSS APPLY (SELECT i.id AS x) AS a WHERE i.id = a.x", "id = 1", 2)]
    public async Task A_key_passes_out_of_a_name_with_the_rows_it_keeps_apart(string query, string filter, int rows) =>
        Assert.Equal($"n: {rows}", (await ObservedCall.Run(server, Named, $"SELECT COUNT(*) AS n FROM ({query}) AS d WHERE d.{filter};", errorsAsMessages: false)).ToString());

    /// <summary>One object is written for each line, though the applied row's key, or the one row it is, is compared: it is one for each line. An <c>APPLY</c> that reads nothing of the line gives the same row for each.</summary>
    [Theory]
    [InlineData("SELECT l.id FROM dbo.line AS l CROSS APPLY (SELECT i.id, l.id AS lid FROM dbo.item AS i) AS d WHERE d.id = 1 AND l.id = d.lid FOR JSON PATH", 5)]
    [InlineData("SELECT l.id FROM dbo.line AS l OUTER APPLY (SELECT i.id, l.id AS lid FROM dbo.item AS i) AS d WHERE d.id = 1 AND l.id = d.lid FOR JSON PATH", 5)]
    [InlineData("SELECT l.id FROM dbo.line AS l CROSS APPLY (SELECT i.id, l.* FROM dbo.item AS i) AS d (k, lid, item_id, n) WHERE d.k = 1 AND l.id = d.lid FOR JSON PATH", 5)]
    [InlineData("SELECT l.id FROM dbo.line AS l CROSS APPLY (SELECT l.id AS x) AS d WHERE l.id = d.x FOR JSON PATH", 5)]
    [InlineData("SELECT l.id FROM dbo.line AS l CROSS APPLY (SELECT i.id, n AS ln FROM dbo.item AS i) AS d JOIN dbo.line AS k ON k.id = l.id WHERE d.id = 1 AND l.id = d.ln FOR JSON PATH", 5)]
    [InlineData("SELECT d.id, d.lid, k.n FROM dbo.line AS l CROSS APPLY (SELECT i.id, l.id AS lid FROM dbo.item AS i) AS d JOIN dbo.line AS k ON k.id = l.id WHERE d.id = 1 FOR JSON AUTO", 5)]
    [InlineData("SELECT d.id, d.qty, l.n FROM dbo.line AS l CROSS APPLY (SELECT i.id, i.qty FROM dbo.item AS i) AS d WHERE d.id = 1 FOR JSON AUTO", 1)]
    [InlineData("SELECT l.id FROM dbo.line AS l CROSS APPLY (SELECT 1 AS x) AS d WHERE l.id = d.x FOR JSON PATH", 1)]
    public async Task A_key_or_a_row_that_an_apply_reads_is_one_for_each_outer_row_only(string query, int objects) =>
        Assert.Equal($"n: {objects}", (await ObservedCall.Run(server, Named, $"SELECT COUNT(*) AS n FROM OPENJSON(({query}));", errorsAsMessages: false)).ToString());

    private static readonly string[] Documents =
    [
        "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY); INSERT dbo.item VALUES (1), (2), (3);",
        "CREATE TABLE dbo.own (k int NOT NULL PRIMARY KEY, y xml NOT NULL); INSERT dbo.own VALUES (1, N'<r>1</r>'), (2, N'<r>2</r>'), (3, N'<r>3</r>');",
        """
        CREATE TABLE dbo.doc (id int NOT NULL PRIMARY KEY, x xml NOT NULL, s int NOT NULL, g geography NOT NULL, h hierarchyid NOT NULL);
        INSERT dbo.doc VALUES (1, N'<r>1</r>', 1, geography::Point(1, 0, 4326), '/1/'), (2, N'<r>2</r>', 2, geography::Point(2, 0, 4326), '/1/1/'), (3, N'<r>3</r>', 3, geography::Point(3, 0, 4326), '/1/1/1/');
        """,
    ];

    /// <summary>One object is written for each document, whose column an <c>APPLY</c> reads by a method, by a property or, in an XQuery, by <c>sql:column()</c>.</summary>
    [Theory]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT i.id, l.x.value('(/r)[1]', 'int') AS lid FROM dbo.item AS i) AS d WHERE l.id = d.lid AND d.id = 1 FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT i.id, x.value('(/r)[1]', 'int') AS lid FROM dbo.item AS i) AS d WHERE l.id = d.lid AND d.id = 1 FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT (SELECT l.x.value('(/r)[1]', 'int')) AS lid) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT CAST(CAST(l.x.query('/r/text()') AS varchar(9)) AS int) AS lid) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT TOP (1) i.id AS lid FROM dbo.item AS i WHERE l.x.exist('/r[. = sql:column(\"i.id\")]') = 1) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT TOP (1) n.c.value('.', 'int') AS lid FROM l.x.nodes('/r') AS n(c)) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT l.x.query('/r') AS y) AS e CROSS APPLY (SELECT e.y.value('(/r)[1]', 'int') AS lid) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT TOP (1) o.k AS lid FROM dbo.own AS o WHERE o.y.exist('/r[. = sql:column(\"l.id\")]') = 1) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT CAST(l.g.Lat AS int) AS lid) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT CAST(g.Lat AS int) AS lid) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT CAST(l.h.GetLevel() AS int) AS lid) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT TOP (1) o.k AS lid FROM dbo.own AS o WHERE o.y.exist('declare namespace q=\"urn:schemas-microsoft-com:xml-sql\"; /r[. = q:column(\"l.id\")]') = 1) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT d.id, d.lid, l.s FROM dbo.doc AS l CROSS APPLY (SELECT i.id, l.x.value('(/r)[1]', 'int') AS lid FROM dbo.item AS i) AS d WHERE d.id = 1 FOR JSON AUTO", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT i.id, CAST('' AS xml).value('declare default function namespace \"urn:schemas-microsoft-com:xml-sql\"; column(\"l.id\")', 'int') AS lid FROM dbo.item AS i) AS d WHERE d.id = 1 AND l.id = d.lid FOR JSON PATH", 3)]
    [InlineData("SELECT l.id FROM dbo.doc AS l CROSS APPLY (SELECT TOP (1) o.id AS lid FROM dbo.doc AS o WHERE o.x.exist('declare default function namespace \"urn:schemas-microsoft-com:xml-sql\"; /r[. = column(\"l.id\")]') = 1) AS d WHERE l.id = d.lid FOR JSON PATH", 3)]
    public async Task A_row_that_an_apply_reads_by_a_method_of_the_outer_row_is_one_for_each(string query, int objects) =>
        Assert.Equal($"n: {objects}", (await ObservedCall.Run(server, Documents, $"SELECT COUNT(*) AS n FROM OPENJSON(({query}));", errorsAsMessages: false)).ToString());
}

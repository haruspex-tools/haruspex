using System.Text.RegularExpressions;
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

    // ---- content that isn't known -------------------------------------------------------------------------------------

    /// <summary>Two rows are two objects whatever haruspex knows of what they hold: the warning rests on the rows alone.</summary>
    [Theory]
    [InlineData("WITH XMLNAMESPACES ('urn:q' AS q) SELECT 0 AS c FROM #item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", """{"c":0},{"c":0}""")]
    [InlineData("WITH XMLNAMESPACES ('urn:q' AS q), x AS (SELECT i.qty FROM #item AS i) SELECT x.qty FROM x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", """{"qty":5},{"qty":5}""")]
    [InlineData("WITH XMLNAMESPACES ('urn:q' AS q) SELECT i.id FROM #item AS i WHERE i.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", """{"id":1}""")]
    [InlineData("WITH XMLNAMESPACES ('urn:q' AS q) SELECT (SELECT i.qty FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d", """{"qty":5},{"qty":5}""")]
    [InlineData("SELECT NULLIF(v.c, N'x') AS d FROM #item AS i CROSS JOIN (VALUES (N'')) AS v (c) FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER", """{"d":""},{"d":""}""")]
    [InlineData("SELECT (SELECT NULLIF(v.c, N'x') AS d FROM #item AS i CROSS JOIN (VALUES (N'')) AS v (c) FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER) AS d", """{"d":""},{"d":""}""")]
    [InlineData("SELECT i.qty AS a FROM #item AS i UNION ALL SELECT 2 FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER", """{"a":5},{"a":5},{"a":2}""")]
    [InlineData("SELECT i.qty AS a, i.qty AS a FROM #item AS i FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER", """{"a":5,"a":5},{"a":5,"a":5}""")]
    [InlineData("SELECT i.id FROM #item AS i GROUP BY ALL i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", """{"id":1},{"id":2}""")]
    [InlineData("SELECT TOP (1) i.id FROM #item AS i GROUP BY ALL i.id ORDER BY i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", """{"id":1}""")]
    [InlineData("SELECT x.d FROM (SELECT i.qty FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS x (d)", """{"qty":5},{"qty":5}""")]
    [InlineData("WITH x (d) AS (SELECT i.qty FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) SELECT x.d FROM x", """{"qty":5},{"qty":5}""")]
    [InlineData("SELECT x.d FROM (VALUES (1)) AS o (n) CROSS APPLY (SELECT i.qty FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS x (d)", """{"qty":5},{"qty":5}""")]
    public async Task Json_whose_content_is_not_known_is_several_objects_too(string query, string text) =>
        Assert.EndsWith($": {text}", (await Run($"{query};")).ToString(), StringComparison.Ordinal);

    /// <summary>
    /// <c>OPENJSON</c> with a path it can't read, <c>STRING_SPLIT</c> with a separator that isn't one character and a regular expression's function with a flag there isn't fail at the first text that isn't NULL, and give no row for one
    /// that is. An outer join keeps the rows they give nothing for, and an aggregate has a row over none.
    /// </summary>
    /// <param name="query">The query, over two rows whose text is NULL and then over two that have one.</param>
    /// <param name="overNulls">What it writes over the first two; empty for nothing.</param>
    /// <param name="error">The error over the others, or null.</param>
    [Theory]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, -1) AS j", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1.5) AS j", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, N'a') AS j", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, '$a' COLLATE Latin1_General_BIN2) AS j", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 'LAX $') WITH (a int) AS j", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 0x24) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, 'ab') AS j", "", 214)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, '') AS j", "", 214)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, N',,', 1) AS j", "", 214)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, ' ') AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, N'\U0001F600' COLLATE Latin1_General_100_CI_AS_SC) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, ',', 01) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_MATCHES(t.s, '1', 'z') AS j", "", 19303)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_MATCHES(t.s, '1', 'I') AS j", "", 19303)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.s, '1', 'i ') AS j", "", 19303)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.s, '1', '') AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY REGEXP_MATCHES(t.s, '1', 'z') AS j", """{"id":1},{"id":2}""", 19303)]
    [InlineData("SELECT t.id FROM #text AS t CROSS JOIN OPENJSON(NULL, 1) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY t.id", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY ROLLUP (t.id)", "", 13607)]
    [InlineData("SELECT COUNT(*) AS n FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY GROUPING SETS ((), ())", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY (SELECT o.value FROM OPENJSON(t.s, 1) AS o) AS j", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j UNION ALL SELECT 1", """{"id":1}""", 13607)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY OPENJSON(t.s, 1) AS j", """{"id":1},{"id":2}""", 13607)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY STRING_SPLIT(t.s, 'ab') AS j", """{"id":1},{"id":2}""", 214)]
    [InlineData("SELECT t.id FROM #text AS t LEFT JOIN OPENJSON(NULL, 1) AS j ON 1 = 1", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t FULL JOIN OPENJSON(NULL, 1) AS j ON 1 = 1", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY (SELECT MAX(o.value) AS m FROM OPENJSON(t.s, 1) AS o) AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, NULL) AS j", null, 8116)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, NULL) AS j", null, 214)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY STRING_SPLIT(t.s, NULL) AS j", null, 214)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(NULL, ',') AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY STRING_SPLIT(NULL, ',') AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT((NULL), ',') AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY STRING_SPLIT((NULL), ',') AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_MATCHES(NULL, '1') AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY REGEXP_MATCHES(NULL, '1') AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_SPLIT_TO_TABLE((NULL), '1') AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY REGEXP_SPLIT_TO_TABLE((NULL), '1') AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_MATCHES(t.s, (NULL)) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY REGEXP_MATCHES(t.s, (NULL)) AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY REGEXP_MATCHES(t.s, '1', (NULL)) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY REGEXP_MATCHES(t.s, '1', (NULL)) AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY (SELECT COUNT(*) AS n FROM STRING_SPLIT(t.s, NULL) AS o) AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY (SELECT COUNT(*) AS n FROM STRING_SPLIT(NULL, ',') AS o) AS j", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, ',', - -1) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY STRING_SPLIT(t.s, ',', -(-1)) AS j", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, N'\ta') AS j", "", 13607)]
    public async Task A_call_with_a_path_or_a_separator_it_can_t_take_never_gives_a_row(string query, string? overNulls, int? error)
    {
        await server.NeedsAnyInAsync(query);
        const string Create = "CREATE TABLE #text (id int NOT NULL PRIMARY KEY, s nvarchar(99) NULL); INSERT #text VALUES (1, NULL), (2, NULL);";
        var nulls = await ObservedCall.Run(server, [], $"{Create} {query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", errorsAsMessages: false);
        if (overNulls is null)
            Assert.Equal(error, nulls.Error);
        else if (overNulls.Length == 0)
            Assert.DoesNotContain("{", nulls.ToString(), StringComparison.Ordinal);
        else
            Assert.EndsWith($": {overNulls}", nulls.ToString(), StringComparison.Ordinal);

        var filled = await ObservedCall.Run(server, [], $"{Create} UPDATE #text SET s = N'[1,2]'; {query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", errorsAsMessages: false);
        Assert.Equal(error, filled.Error);
    }

    /// <summary>The server takes a tab or the end of a line in a path wherever it takes a blank, and a blank after the dot too.</summary>
    [Theory]
    [InlineData("\t$")]
    [InlineData("lax\t$")]
    [InlineData("$\n.a")]
    [InlineData("$\r\n.a")]
    [InlineData("$.a\t")]
    [InlineData("$. a")]
    public async Task White_space_in_a_path_is_no_error(string path)
    {
        // 2022 takes white space about the path alone, not inside it.
        if (Regex.IsMatch(path, @"\$\s+\.|\.\s"))
            await server.NeedsAsync(ServerFeature.JsonPathBlank);
        var observed = await ObservedCall.Run(server, [], $"SELECT i.id FROM (VALUES (1), (2)) AS i (id) CROSS APPLY OPENJSON(N'{{\"a\":{{\"b\":1}}}}', N'{path}') AS j ORDER BY i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", errorsAsMessages: false);

        Assert.EndsWith(""": {"id":1},{"id":2}""", observed.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A caller's temporary table refuses the call for that caller alone, by the type it has there.</summary>
    [Theory]
    [InlineData("int", null)]
    [InlineData("bigint", 5373)]
    public async Task A_caller_s_table_refuses_a_call_for_that_caller_alone(string type, int? error)
    {
        var observed = await ObservedCall.Run(
            server,
            ["CREATE PROCEDURE dbo.reads AS SELECT i.id FROM (VALUES (1), (2)) AS i (id) CROSS JOIN #c AS n CROSS APPLY GENERATE_SERIES(1, n.n) AS j ORDER BY i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"],
            $"CREATE TABLE #c (n {type} NOT NULL); INSERT #c VALUES (1); EXEC dbo.reads;",
            errorsAsMessages: false);

        Assert.Equal(error, observed.Error);
        if (error is null)
            Assert.EndsWith(""": {"id":1},{"id":2}""", observed.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>GROUP BY ALL</c> has a group for each value in what <c>FROM</c> gives, those its <c>WHERE</c> rejects among them, so it has none over no rows. Neither has a <c>GROUP BY</c> with the grand total in it;
    /// only a query without one has a row over none.
    /// </summary>
    /// <param name="query">The query, over two rows whose text is NULL and then over two that have one.</param>
    /// <param name="overNulls">What it writes over the first two; empty for nothing.</param>
    /// <param name="error">The error over the others, or null.</param>
    [Theory]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j WHERE t.id > 0 GROUP BY ALL t.id", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY ALL t.id HAVING COUNT(*) >= 0", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t CROSS JOIN OPENJSON(NULL, 1) AS j CROSS JOIN #text AS u GROUP BY ALL t.id", "", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY (SELECT o.value FROM OPENJSON(t.s, 1) AS o) AS j GROUP BY ALL t.id", "", 13607)]
    [InlineData("SELECT d.id FROM (SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY ALL t.id) AS d", "", 13607)]
    [InlineData("SELECT t.id FROM #text AS t WHERE t.id > 9 GROUP BY ALL t.id", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t WHERE t.id > 9 GROUP BY ALL t.id HAVING COUNT(*) = 0", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY OPENJSON(t.s, 1) AS j GROUP BY ALL t.id", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t OUTER APPLY OPENJSON(t.s, 1) AS j WHERE t.id > 9 GROUP BY ALL t.id", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT u.id FROM #text AS u CROSS APPLY (SELECT COUNT(*) AS n FROM (SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY ALL t.id) AS e) AS d", """{"id":1},{"id":2}""", null)]
    [InlineData("SELECT t.id FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY t.id HAVING COUNT(*) >= 0", "", 13607)]
    [InlineData("SELECT 1 AS one FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j HAVING 1 = 1", """{"one":1}""", null)]
    [InlineData("SELECT COUNT(*) AS n FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY ()", "", 13607)]
    [InlineData("SELECT COUNT(*) AS n FROM #text AS t CROSS APPLY OPENJSON(t.s, 1) AS j GROUP BY GROUPING SETS ((), (t.id))", "", 13607)]
    public Task Group_by_all_of_no_rows_is_no_groups(string query, string overNulls, int? error) =>
        A_call_with_a_path_or_a_separator_it_can_t_take_never_gives_a_row(query, overNulls, error);

    /// <summary>A pattern or flags that are NULL match nothing.</summary>
    [Theory]
    [InlineData("REGEXP_MATCHES(i.name, NULL)")]
    [InlineData("REGEXP_MATCHES(i.name, 'a', NULL)")]
    [InlineData("REGEXP_SPLIT_TO_TABLE(i.name, NULL)")]
    [InlineData("REGEXP_SPLIT_TO_TABLE(i.name, 'a', NULL)")]
    public async Task A_null_pattern_or_flags_give_no_row(string call)
    {
        await server.NeedsAnyInAsync(call);
        var observed = await ObservedCall.Run(server, [], $"SELECT i.id FROM (VALUES (1, N'a'), (2, N'ba')) AS i (id, name) CROSS APPLY {call} AS j FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", errorsAsMessages: false);

        Assert.Null(observed.Error);
        Assert.DoesNotContain("{", observed.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A call refused for its arguments' types, or a value of one, refuses what holds it, wherever it stands, an <c>OUTER APPLY</c> and an <c>EXISTS</c> too.</summary>
    [Theory]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY GENERATE_SERIES(1, 'x') AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY GENERATE_SERIES(1, '3') AS j")]
    [InlineData("SELECT i.id FROM #item AS i OUTER APPLY GENERATE_SERIES(1, 3, '1') AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY GENERATE_SERIES(1, CAST(3 AS bigint)) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY GENERATE_SERIES(1.0, 3) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY GENERATE_SERIES(1e0, 3e0) AS j")]
    [InlineData("SELECT i.id FROM #item AS i OUTER APPLY GENERATE_SERIES(1, 3, 0) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY GENERATE_SERIES(1.0, 3.0, 0.0) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY STRING_SPLIT(N'a', ',', -1) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY GENERATE_SERIES(CAST(1 AS bit), CAST(1 AS bit)) AS j")]
    [InlineData("SELECT i.id FROM #item AS i WHERE EXISTS (SELECT 1 FROM GENERATE_SERIES(1, 'x') AS j)")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY STRING_SPLIT(i.id, ',') AS j")]
    [InlineData("SELECT i.id FROM #item AS i OUTER APPLY STRING_SPLIT(N'a', 1) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY STRING_SPLIT(N'a', ',', 2) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY STRING_SPLIT(N'a', ',', '1') AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY REGEXP_MATCHES(i.id, '1') AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY REGEXP_MATCHES(N'1', 1) AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY REGEXP_MATCHES(N'1', '1', N'i') AS j")]
    [InlineData("SELECT i.id FROM #item AS i CROSS APPLY REGEXP_MATCHES(N'1', '1', 'z') AS j")]
    public async Task A_call_in_from_is_refused_for_the_types_it_is_given(string query) =>
        Assert.NotNull((await Run($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")).Error);

    /// <summary>What <c>FOR JSON</c> itself refuses, whose text is never several objects.</summary>
    [Theory]
    [InlineData("SELECT i.qty + 1 FROM #item AS i FOR JSON PATH", 13605)]
    [InlineData("SELECT i.qty + 1 FROM #item AS i FOR JSON AUTO", 13605)]
    [InlineData("SELECT i.id AS a, i.qty AS a FROM #item AS i FOR JSON PATH", 13601)]
    [InlineData("SELECT i.id AS [a..b] FROM #item AS i FOR JSON PATH", 13603)]
    [InlineData("SELECT v.n FROM (VALUES (1), (2)) AS v (n) FOR JSON AUTO", null)]
    [InlineData("SELECT 1 AS a UNION ALL SELECT 2 FOR JSON AUTO", 13600)]
    [InlineData("SELECT o.value AS a FROM OPENJSON('[1,2]') AS o UNION ALL SELECT N'3' FOR JSON AUTO", 13600)]
    [InlineData("SELECT 1 AS a UNION ALL (SELECT 2 UNION ALL SELECT 3) FOR JSON AUTO", 13600)]
    [InlineData("SELECT 1 AS a UNION ALL SELECT i.qty FROM #item AS i FOR JSON AUTO", 13600)]
    [InlineData("SELECT 1 AS a UNION ALL SELECT v.n FROM (VALUES (1), (2)) AS v (n) FOR JSON AUTO", 13600)]
    [InlineData("SELECT o.value AS a FROM OPENJSON('[1,2]') AS o UNION ALL SELECT CAST(i.qty AS nvarchar(9)) FROM #item AS i FOR JSON AUTO", 13600)]
    [InlineData("SELECT 1 AS a UNION ALL (SELECT 2 UNION ALL SELECT i.qty FROM #item AS i) FOR JSON AUTO", 13600)]
    [InlineData("(SELECT 1 AS a UNION ALL SELECT 2) UNION ALL SELECT i.qty FROM #item AS i FOR JSON AUTO", 13600)]
    [InlineData("SELECT 9 AS a EXCEPT SELECT i.qty FROM #item AS i FOR JSON AUTO", 13600)]
    [InlineData("SELECT i.qty AS a FROM #item AS i UNION ALL SELECT 2 FOR JSON AUTO", null)]
    [InlineData("(SELECT i.qty AS a FROM #item AS i UNION ALL SELECT 2) UNION ALL SELECT 3 FOR JSON AUTO", null)]
    [InlineData("SELECT 1 AS a FOR JSON AUTO", 13600)]
    [InlineData("SELECT COUNT(*) FROM #item AS i GROUP BY ALL i.qty FOR JSON PATH", 13605)]
    [InlineData("SELECT COUNT(*) FROM #item AS i GROUP BY ALL i.qty FOR JSON AUTO", 13605)]
    [InlineData("SELECT i.qty AS a, COUNT(*) AS a FROM #item AS i GROUP BY ALL i.qty FOR JSON PATH", 13601)]
    [InlineData("SELECT i.qty AS [a..b] FROM #item AS i GROUP BY ALL i.qty FOR JSON PATH", 13603)]
    [InlineData("SELECT o.value AS n FROM OPENJSON('[1,2]') AS o GROUP BY ALL o.value FOR JSON AUTO", 13600)]
    [InlineData("SELECT 9 UNION ALL SELECT i.id FROM #item AS i GROUP BY ALL i.id FOR JSON PATH", 13605)]
    [InlineData("SELECT i.qty + 1, 2 FROM #item AS i UNION ALL SELECT * FROM #line AS l FOR JSON PATH", 13605)]
    [InlineData("SELECT i.qty AS a, 2 AS a FROM #item AS i UNION ALL SELECT * FROM #line AS l FOR JSON PATH", 13601)]
    [InlineData("SELECT geography::Point(1, 1, 4326) AS g FROM #item AS i FOR JSON PATH", 13604)]
    [InlineData("SELECT geography::Point(1, 1, 4326) AS g FROM #item AS i FOR JSON AUTO", 13604)]
    [InlineData("SELECT geometry::Point(1, 1, 0) AS g FROM #item AS i FOR JSON PATH", 13604)]
    [InlineData("SELECT i.id, CAST(NULL AS geography) AS g FROM #item AS i FOR JSON PATH", 13604)]
    [InlineData("SELECT i.id, CONVERT(geometry, NULL) AS g FROM #item AS i FOR JSON PATH", 13604)]
    [InlineData("SELECT i.id, TRY_CAST(NULL AS sys.geography) AS g FROM #item AS i FOR JSON AUTO", 13604)]
    [InlineData("SELECT CAST(p.g AS nvarchar(99)) AS g FROM (SELECT geography::Point(i.id, 1, 4326) AS g FROM #item AS i) AS p FOR JSON PATH", null)]
    [InlineData("SELECT CONVERT(varchar(99), p.g) AS g FROM (SELECT geography::Point(i.id, 1, 4326) AS g FROM #item AS i) AS p FOR JSON PATH", null)]
    [InlineData("SELECT geography::UnionAggregate(p.g) AS g FROM (SELECT i.id, geography::Point(i.id, 1, 4326) AS g FROM #item AS i) AS p GROUP BY p.id FOR JSON PATH", 13604)]
    [InlineData("SELECT geography::UnionAggregate(p.g) AS g FROM (SELECT i.id, geography::Point(i.id, 1, 4326) AS g FROM #item AS i) AS p GROUP BY ALL p.id FOR JSON PATH", 13604)]
    [InlineData("SELECT geography::Point(i.id, 1, 4326).STBuffer(1) AS g FROM #item AS i FOR JSON PATH", 13604)]
    [InlineData("SELECT d.p.STBuffer(1) AS g FROM (SELECT geography::Point(i.id, 1, 4326) AS p FROM #item AS i) AS d FOR JSON AUTO", 13604)]
    [InlineData("SELECT p.STBuffer(1) AS g FROM (SELECT geography::Point(i.id, 1, 4326) AS p FROM #item AS i) AS d FOR JSON PATH", 13604)]
    [InlineData("SELECT COALESCE(d.p, 'POINT(1 1)') AS g FROM (SELECT geography::Point(i.id, 1, 4326) AS p FROM #item AS i) AS d FOR JSON PATH", 13604)]
    [InlineData("SELECT 'POINT(1 1)' AS g FROM #item AS i UNION ALL SELECT geography::Point(i.id, 1, 4326) FROM #item AS i FOR JSON PATH", 13604)]
    [InlineData("SELECT geography::[Null] AS g FROM #item AS i FOR JSON PATH", 13604)]
    [InlineData("SELECT geography::Point(i.id, 1, 4326).stBuffer(1) AS g FROM #item AS i FOR JSON PATH", 6506)]
    [InlineData("SELECT geography::Point(i.id, 1, 4326).STAsText() AS g FROM #item AS i FOR JSON PATH", null)]
    [InlineData("SELECT hierarchyid::GetRoot().GetDescendant(NULL, NULL) AS h FROM #item AS i FOR JSON PATH", null)]
    [InlineData("SELECT *, 1 AS id FROM #item AS i GROUP BY ALL i.id, i.qty FOR JSON PATH", 13601)]
    [InlineData("SELECT *, 1 AS id FROM #item AS i GROUP BY ALL i.id, i.qty FOR JSON AUTO", null)]
    [InlineData("SELECT * FROM #item AS i JOIN #item AS k ON k.id = i.id GROUP BY ALL i.id, i.qty, k.id, k.qty FOR JSON PATH", 13601)]
    [InlineData("SELECT i.nope FROM #item AS i GROUP BY ALL i.nope FOR JSON PATH", 207)]
    [InlineData("SELECT hierarchyid::GetRoot() AS h FROM #item AS i FOR JSON PATH", null)]
    [InlineData("SELECT i.id AS a, i.qty AS b FROM #item AS i UNION ALL SELECT 1 FOR JSON PATH", 205)]
    public async Task For_json_refuses_what_it_can_t_write(string query, int? error) => Assert.Equal(error, (await Run($"{query}, WITHOUT_ARRAY_WRAPPER;")).Error);

    /// <summary>
    /// A function named like a method that gives a <c>geography</c> or <c>geometry</c> is called with its database's name in front, as such a method is with its source's. What it gives is written, once for each row.
    /// </summary>
    [Fact]
    public async Task A_function_named_like_a_spatial_method_gives_what_for_json_writes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var other = await server.ScratchAsync();
        await using var scratch = await server.ScratchAsync();
        await other.ExecuteAsync("CREATE FUNCTION dbo.Reduce(@a int) RETURNS int AS BEGIN RETURN @a; END;", token);
        await other.ExecuteAsync("CREATE FUNCTION dbo.STBuffer(@a int) RETURNS int AS BEGIN RETURN @a; END;", token);
        await other.ExecuteAsync("CREATE FUNCTION dbo.MakeValid() RETURNS int AS BEGIN RETURN 1; END;", token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.t (id int NOT NULL); INSERT dbo.t VALUES (1), (1);", token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var function in (string[])["Reduce(1)", "Reduce(t.id)", "STBuffer(1)", "MakeValid()"])
        {
            foreach (var query in (string[])["SELECT {0} AS a FROM dbo.t AS t FOR JSON PATH", "SELECT {0} AS a FROM dbo.t AS t FOR JSON AUTO", "SELECT d.a FROM (SELECT {0} AS a FROM dbo.t AS t) AS d FOR JSON PATH"])
            {
                await using var call = session.Command($"{string.Format(null, query, $"[{other.Name}].dbo.{function}")}, WITHOUT_ARRAY_WRAPPER;");
                var answer = await ObservedCall.Read(call, errorsAsMessages: false, token);
                Assert.Null(answer.Error);
                Assert.EndsWith(""": {"a":1},{"a":1}""", Assert.Single(answer.Sets), StringComparison.Ordinal);
            }
        }
    }

    /// <summary>What a method or a property of a CLR type of the project's own gives is written or refused by the type it gives, which only the assembly says.</summary>
    [Theory]
    [InlineData("t.c.Twice()", null)]
    [InlineData("(t.c).Twice()", null)]
    [InlineData("(t.c).Rank", null)]
    [InlineData("dbo.spot::Parse(N'3')", 13604)]
    [InlineData("dbo.spot::[Null]", 13604)]
    [InlineData("t.c", 13604)]
    public async Task What_a_method_of_the_project_s_own_type_gives_may_be_refused_by_for_json(string value, int? error)
    {
        await using var clr = await server.ClrAsync();
        await clr.ExecuteAsync("CREATE TYPE dbo.spot EXTERNAL NAME Shelf.Spot;");
        await clr.ExecuteAsync("CREATE TABLE dbo.t (c dbo.spot NULL); INSERT dbo.t VALUES (N'3'), (N'3');");

        var answer = await clr.CallAsync($"SELECT {value} AS a FROM dbo.t AS t FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;");

        Assert.Equal(error, answer.Error);
        if (error is null)
            Assert.Matches("""\{"a":\d\},\{"a":\d\}$""", Assert.Single(answer.Sets));
    }

    /// <summary>A temporary table's column has the methods of its declared type, and what each gives is written or refused as a table's is.</summary>
    [Theory]
    [InlineData("v.gg.STAsText()", null)]
    [InlineData("v.gg.STArea()", null)]
    [InlineData("(v.gg).Lat", null)]
    [InlineData("v.gg.STBuffer(1).STAsText()", null)]
    [InlineData("v.h.GetLevel()", null)]
    [InlineData("v.h.ToString()", null)]
    [InlineData("v.h.GetAncestor(1).ToString()", null)]
    [InlineData("v.x.value('(/a)[1]', 'int')", null)]
    [InlineData("v.gg", 13604)]
    [InlineData("v.gg.STBuffer(1)", 13604)]
    [InlineData("v.gg.Reduce(1).STBuffer(1)", 13604)]
    [InlineData("v.gg.Other(1)", 6506)]
    public async Task What_a_method_on_a_temporary_table_s_column_gives_is_written_by_its_type(string value, int? error)
    {
        const string Fill = """
            CREATE TABLE #q (gg geography NULL, h hierarchyid NULL, x xml NULL);
            INSERT #q VALUES (geography::Point(1, 1, 4326), '/1/', '<a>1</a>'), (geography::Point(1, 1, 4326), '/2/', '<a>2</a>');
            SELECT q.gg, q.h, q.x INTO #r FROM #q AS q;
            """;

        foreach (var source in (string[])["#q", "#r", "(SELECT q.gg, q.h, q.x FROM #q AS q)"])
        {
            var answer = await Run($"{Fill} SELECT {value} AS a FROM {source} AS v FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;");

            Assert.Equal((source, error), (source, answer.Error));
            if (error is null)
                Assert.Matches("""\{"a":.*\},\{"a":.*\}$""", Assert.Single(answer.Sets));
        }
    }

    /// <summary>The same of a CLR function's rows, which are no table to <c>AUTO</c>.</summary>
    [Fact]
    public async Task For_json_auto_refuses_the_rows_of_a_clr_function()
    {
        await using var clr = await server.ClrAsync();
        await clr.ExecuteAsync("CREATE FUNCTION dbo.split(@line nvarchar(4000)) RETURNS TABLE (field nvarchar(3)) AS EXTERNAL NAME Shelf.Shelf.Split;");

        Assert.Equal(13600, await clr.ErrorAsync("SELECT s.field FROM dbo.split(N'a,b') AS s FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));
        Assert.Equal(13600, await clr.ErrorAsync("SELECT s.field FROM dbo.split(N'a,b') AS s UNION ALL SELECT N'c' FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));
        await clr.ExecuteAsync("SELECT s.field FROM dbo.split(N'a,b') AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;");
    }

    /// <summary>A derived table or CTE that is <c>FOR JSON</c> has one column, which a column list has to name, and a CTE has to be read.</summary>
    [Theory]
    [InlineData("SELECT * FROM {0} AS c;", 8155)]
    [InlineData("SELECT 1 AS a FROM {0} AS c;", 8155)]
    [InlineData("SELECT * FROM {0} AS c (a, b);", 8159)]
    [InlineData("WITH c AS {0} SELECT * FROM c;", 8155)]
    [InlineData("WITH c (d) AS {0} SELECT 1 AS a;", 422)]
    [InlineData("WITH c (d) AS (SELECT {0}) SELECT 1 AS a;", 422)]
    [InlineData("SELECT c.a FROM {0} AS c (a);", null)]
    public async Task A_relation_of_json_is_refused_without_its_one_name(string statement, int? error) =>
        Assert.Equal(error, (await Run(string.Format(null, statement, "(SELECT i.id FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)"))).Error);

    /// <summary>An aggregate without a <c>GROUP BY</c>, or of the one group of <c>GROUP BY ()</c>, belongs to the query whose table its argument names, or to its own where it names none.</summary>
    [Theory]
    [InlineData("SELECT MAX(i.qty) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT MAX(i.qty) AS m FROM #item AS i FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT COUNT(1) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":2}""")]
    [InlineData("SELECT MAX(i.qty) AS m FROM #item AS i GROUP BY () FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT MAX(i.qty) AS m FROM #item AS i WHERE i.id > 9 GROUP BY () FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", null)]
    [InlineData("SELECT TOP (1) (SELECT MAX(i.qty) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d FROM #line AS l;", """{"m":5}""")]
    [InlineData("SELECT TOP (1) (SELECT COUNT(1) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d FROM #line AS l;", """{"m":2}""")]
    [InlineData("SELECT (SELECT MAX(l.n) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d FROM #line AS l;", """{"m":4},{"m":4}""")]
    [InlineData("SELECT MAX(i.qty) AS m FROM #item AS i GROUP BY (), () FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT (SELECT MAX(i.qty)) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT (SELECT (SELECT MAX(i.qty))) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT 1 AS m FROM #item AS i ORDER BY MAX(i.qty) FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":1}""")]
    [InlineData("SELECT d.n FROM (SELECT 1 AS n) AS d GROUP BY ALL d.n FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"n":1}""")]
    [InlineData("SELECT d.id AS n FROM (SELECT TOP (1) i.id FROM #item AS i ORDER BY i.id) AS d GROUP BY ALL d.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"n":1}""")]
    [InlineData("SELECT (SELECT d.x FROM (SELECT MAX(i.qty) AS x) AS d) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT (SELECT p.[1] FROM (SELECT MAX(i.qty) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT (SELECT p.v FROM (SELECT MAX(i.qty) AS q) AS s UNPIVOT (v FOR w IN (q)) AS p) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT (SELECT z.v FROM (SELECT p.[1] FROM (SELECT MAX(i.qty) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p) AS y UNPIVOT (v FOR w IN ([1])) AS z) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT (SELECT d.x FROM (SELECT 1 AS one) AS o CROSS APPLY (SELECT MAX(i.qty) AS x) AS d) AS m FROM #item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT (SELECT TOP (1) MAX(qty) FROM #line AS l) AS m FROM (SELECT * FROM #item) AS d FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", """{"m":5}""")]
    [InlineData("SELECT TOP (1) (SELECT MAX(qty) AS m FROM #item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d FROM #line AS l;", """{"m":5}""")]
    [InlineData("SELECT (SELECT MAX(n) AS m FROM #item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d FROM #line;", """{"m":4},{"m":4}""")]
    public async Task An_aggregate_is_one_object_whatever_it_reads(string query, string? text)
    {
        var outcome = (await Run(query)).ToString();

        if (text is null)
            Assert.DoesNotContain("{", outcome, StringComparison.Ordinal);
        else
            Assert.EndsWith($": {text}", outcome, StringComparison.Ordinal);
    }

    /// <summary>One that names an outer query's column is refused where it can't be that query's own, and beside a column of the query it stands in.</summary>
    [Theory]
    [InlineData("SELECT d.x FROM #item AS i CROSS APPLY (SELECT MAX(i.qty) AS x) AS d", 4101)]
    [InlineData("SELECT d.x FROM #item AS i OUTER APPLY (SELECT MAX(i.qty) AS x) AS d", 4101)]
    [InlineData("SELECT v.x FROM #item AS i CROSS APPLY (VALUES (MAX(i.qty))) AS v (x)", 4101)]
    [InlineData("SELECT p.v FROM #item AS i CROSS APPLY (SELECT MAX(i.qty) AS q) AS s UNPIVOT (v FOR w IN (q)) AS p", 4101)]
    [InlineData("SELECT p.[1] FROM #item AS i CROSS APPLY (SELECT MAX(i.qty) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p", 4101)]
    [InlineData("SELECT z.v FROM #item AS i CROSS APPLY (SELECT MAX(i.qty) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p UNPIVOT (v FOR w IN ([1])) AS z", 4101)]
    [InlineData("SELECT (SELECT MAX(i.qty + l.n) FROM #line AS l) AS x FROM #item AS i", 8124)]
    [InlineData("SELECT i.id FROM #item AS i WHERE i.qty = (SELECT MAX(i.qty))", 147)]
    [InlineData("SELECT i.id FROM #item AS i JOIN #line AS l ON l.n = (SELECT MAX(i.qty))", 1015)]
    [InlineData("SELECT d.x FROM #item AS i CROSS APPLY (SELECT MAX(l.n) AS x FROM #line AS l) AS d", null)]
    [InlineData("SELECT d.x FROM #item AS i CROSS JOIN (SELECT MAX(n) AS x FROM #line) AS d", null)]
    [InlineData("SELECT d.x FROM #item AS i CROSS APPLY (SELECT COUNT(*) AS x) AS d", null)]
    [InlineData("SELECT p.[1] FROM #line AS l CROSS APPLY (SELECT i.id, i.qty, 1 AS k FROM #item AS i) AS s PIVOT (MAX(qty) FOR k IN ([1])) AS p", null)]
    [InlineData("SELECT p.v FROM #line AS l CROSS APPLY (SELECT MAX(i.qty) AS q FROM #item AS i) AS s UNPIVOT (v FOR w IN (q)) AS p", null)]
    [InlineData("SELECT p.v FROM #line AS l CROSS APPLY (SELECT MAX(i.id) AS q FROM #item AS i WHERE i.id < l.n) AS s UNPIVOT (v FOR w IN (q)) AS p", null)]
    public async Task An_aggregate_of_an_outer_query_s_column_is_refused_elsewhere(string query, int? error)
    {
        var outcome = await Run($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;");

        Assert.Equal(error, outcome.Error);
        if (error is null)
            Assert.Contains("},{", outcome.ToString(), StringComparison.Ordinal);
    }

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

    /// <summary>Neither table is followed, so both queries are warned of. Run in no transaction of the test's own, since the first procedure rolls back its own.</summary>
    [Theory]
    [InlineData("BEGIN TRAN; INSERT #t (n) VALUES (1); ROLLBACK; INSERT #t (n) VALUES (2);", """{"n":2}""")]
    [InlineData("INSERT #t (n) VALUES (1); DELETE dbo.parent WHERE id = 1;", """{"n":1},{"n":9}""")]
    public async Task A_table_not_followed_may_hold_one_row_or_two(string statements, string text)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.parent (id int NOT NULL PRIMARY KEY); INSERT dbo.parent VALUES (1);", token);
        await scratch.ExecuteAsync("CREATE TRIGGER dbo.tr_parent ON dbo.parent AFTER DELETE AS BEGIN SET NOCOUNT ON; INSERT #t (n) VALUES (9); END;", token);
        await scratch.ExecuteAsync($"CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (n int NULL); {statements} SELECT t.n FROM #t AS t FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", token);
        await using var session = await scratch.SessionAsync(token);
        await using var call = session.Command("EXEC dbo.p;");

        var answer = await ObservedCall.Read(call, errorsAsMessages: false, token);

        Assert.Null(answer.Error);
        Assert.EndsWith($": {text}", Assert.Single(answer.Sets), StringComparison.Ordinal);
    }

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
    [InlineData("SELECT l.id FROM dbo.line AS l CROSS APPLY (SELECT i.id AS qty, MAX(i.id) AS m, l.id AS lid, l.id AS own FROM dbo.item AS i GROUP BY i.id) AS d WHERE d.qty = 1 AND l.id = d.lid AND d.own = l.id FOR JSON PATH", 5)]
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

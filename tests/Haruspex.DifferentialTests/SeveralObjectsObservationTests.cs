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
    public async Task A_reader_of_two_objects_takes_the_first_or_none_without_an_error(string read, string value) =>
        Assert.Equal($"d: {value}", (await Run($"SELECT {string.Format(null, read, Two)} AS d;")).ToString());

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
    public async Task A_conversion_to_json_and_a_reader_that_goes_past_the_first_object_fail(string batch) =>
        Assert.Equal(13609, (await Run(string.Format(null, batch, Two))).Error);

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
}

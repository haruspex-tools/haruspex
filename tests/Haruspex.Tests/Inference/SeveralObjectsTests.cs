using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A query <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> that may return more than one row is warned of (HAR2111, decision 0240): the claim stays one
/// object, and two rows are text that isn't JSON. What SQL Server writes, and what each reader makes of it, is observed in
/// <c>SeveralObjectsObservationTests</c>.
/// </summary>
public class SeveralObjectsTests
{
    private const string Tables = """
        CREATE TABLE shop.item (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL);
        GO
        CREATE TABLE shop.line (item_id int NOT NULL, n int NOT NULL, PRIMARY KEY (item_id, n));
        GO
        CREATE TABLE shop.box (id int NOT NULL PRIMARY KEY, doc nvarchar(max) NULL);
        GO
        CREATE TABLE shop.tag (k varchar(9) NOT NULL PRIMARY KEY, big bigint NOT NULL UNIQUE);
        GO
        CREATE VIEW shop.first_item AS SELECT TOP (1) i.id FROM shop.item AS i ORDER BY i.id;
        GO
        """;

    private static List<Diagnostic> Warnings(string body)
    {
        var run = InferProcedure.Inferred("*.*", [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p @id int, @n int AS SET NOCOUNT ON; {body}")]);
        _ = run.Expected();
        return [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2111")];
    }

    // ---- FOR JSON AUTO, which nests a join's rows -------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i LEFT JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT 1 AS one, i.id, l.n FROM shop.line AS l JOIN shop.item AS i ON l.item_id = i.id WHERE i.code = @id")]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i WITH (NOLOCK) JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT x.id, l.n FROM (SELECT TOP (1) i.id FROM shop.item AS i ORDER BY i.id) AS x JOIN shop.line AS l ON l.item_id = x.id")]
    [InlineData("WITH x AS (SELECT i.id FROM shop.item AS i WHERE i.id = @id) SELECT x.id, l.n FROM x JOIN shop.line AS l ON l.item_id = x.id")]
    public void Auto_over_a_join_whose_outermost_table_is_one_row_is_one_object(string query) =>
        Assert.Empty(Warnings($"{query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));

    [Theory]
    [InlineData("SELECT l.n, i.id FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id")]
    [InlineData("SELECT i.id, l.n FROM shop.line AS l LEFT JOIN shop.item AS i ON i.id = @id AND l.n = 1")]
    [InlineData("SELECT x.id, l.n FROM shop.line AS l CROSS APPLY (SELECT TOP (1) i.id FROM shop.item AS i WHERE i.id = l.item_id) AS x")]
    [InlineData("SELECT i.id FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, 1 AS one FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, l.n * 2 AS d FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    public void Auto_over_a_join_whose_outermost_table_may_be_several_rows_is_warned_of(string query) =>
        Assert.Single(Warnings($"{query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));

    [Fact]
    public void Path_over_the_same_join_is_warned_of() =>
        Assert.Single(Warnings("SELECT i.id, l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // ---- how many rows ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT i.id FROM shop.item AS i")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.qty = @id")]
    [InlineData("SELECT l.n FROM shop.line AS l WHERE l.item_id = @id")]
    [InlineData("WITH m AS (SELECT i.qty FROM shop.item AS i) SELECT m.qty FROM m")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = ISNULL(i.qty, @id)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = (SELECT MAX(k.id) FROM shop.item AS k WHERE k.qty = i.qty)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = ABS(CHECKSUM(NEWID()))")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id IN (@id, @n)")]
    [InlineData("SELECT TOP (@n) i.id FROM shop.item AS i ORDER BY i.id")]
    [InlineData("SELECT TOP (1) WITH TIES i.id FROM shop.item AS i ORDER BY i.qty")]
    [InlineData("SELECT 1 AS a UNION ALL SELECT 2")]
    public void A_query_that_may_return_several_rows_is_warned_of(string query)
    {
        var warning = Assert.Single(Warnings($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

        Assert.Equal(DiagnosticSeverity.Warning, warning.Code.Severity);
        Assert.Contains("may return more than one row", warning.Message, StringComparison.Ordinal);
        Assert.Contains("{…},{…}, which isn't JSON", warning.Message, StringComparison.Ordinal);
        Assert.Contains("For a list, remove WITHOUT_ARRAY_WRAPPER", warning.Message, StringComparison.Ordinal);
        Assert.Contains("TOP (1)", warning.Message, StringComparison.Ordinal);
        Assert.Empty(Warnings($"{query} FOR JSON PATH;"));
    }

    [Theory]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = @id")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.code = @id")]
    [InlineData("SELECT TOP (1) i.id FROM shop.item AS i ORDER BY i.id")]
    [InlineData("SELECT i.id FROM shop.item AS i ORDER BY i.id OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY")]
    [InlineData("SELECT COUNT_BIG(*) AS n FROM shop.item AS i")]
    [InlineData("SELECT 1 AS a")]
    [InlineData("SELECT f.id FROM shop.first_item AS f")]
    [InlineData("WITH m AS (SELECT MAX(i.qty) AS most FROM shop.item AS i) SELECT m.most FROM m")]
    [InlineData("WITH m AS (SELECT i.qty FROM shop.item AS i WHERE i.id = @id) SELECT m.qty FROM m")]
    [InlineData("SELECT l.n, i.qty FROM shop.line AS l LEFT JOIN shop.item AS i ON i.id = l.item_id WHERE l.item_id = @id AND l.n = 1")]
    [InlineData("SELECT i.id FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id")]
    [InlineData("SELECT d.id FROM (SELECT i.id FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id) AS d")]
    [InlineData("WITH d AS (SELECT i.id FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id) SELECT d.id FROM d")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = SCOPE_IDENTITY()")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = ISNULL(@id, 0)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE CAST(@id AS int) = i.id")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = @id + 1")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id IN (@id)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = (SELECT MAX(k.id) FROM shop.item AS k)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = (SELECT MAX(id) FROM shop.item)")]
    public void A_query_of_one_row_at_most_is_not(string query) =>
        Assert.Empty(Warnings($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // The key is converted to the value's type, in which two keys can be one value.
    [Theory]
    [InlineData("k", "UPPER(@v)", false)]
    [InlineData("k", "ISNULL(@v, '')", false)]
    [InlineData("k", "UPPER(@w)", true)]
    [InlineData("k", "CONCAT(@v, N'b')", true)]
    [InlineData("k", "ISNULL(@n, 0)", true)]
    [InlineData("k", "CAST(@n AS int)", true)]
    [InlineData("k", "(SELECT MIN(i.id) FROM shop.item AS i)", true)]
    [InlineData("big", "ISNULL(@n, 0)", false)]
    [InlineData("big", "SCOPE_IDENTITY()", false)]
    [InlineData("big", "CAST(@n AS float)", true)]
    [InlineData("big", "ISNULL(@f, 0)", true)]
    public void A_key_the_comparison_converts_is_warned_of(string key, string value, bool warned) => Assert.Equal(warned ? 1 : 0, Warnings(
        $"DECLARE @v varchar(9) = 'a', @w nvarchar(9) = N'a', @f float = 1; SELECT t.k FROM shop.tag AS t WHERE t.{key} = {value} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;").Count);

    [Fact]
    public void A_whole_key_read_uncommitted_by_the_procedure_s_own_level_is_not() =>
        Assert.Empty(Warnings("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT i.id FROM shop.item AS i WHERE i.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    [Fact]
    public void A_result_after_set_rowcount_1_is_not() =>
        Assert.Empty(Warnings("SET ROWCOUNT 1; SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // A guard proves that a row is there, not that there is one only.
    [Fact]
    public void A_guard_that_finds_a_row_changes_nothing() =>
        Assert.Single(Warnings("IF NOT EXISTS (SELECT 1 FROM shop.item WHERE qty = @n) THROW 50000, 'none', 1; SELECT i.id FROM shop.item AS i WHERE i.qty = @n FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // ---- where its text goes ------------------------------------------------------------------------------------------

    private const string Many = "(SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";

    [Theory]
    [InlineData($"SELECT {Many} AS d;", null)]
    [InlineData($"SELECT {Many} AS d FOR JSON PATH;", null)]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT @j AS d;", null)]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT json_query(@j, '$') AS d;", "The SQL also reads @j: json_query reads the first object")]
    [InlineData($"DECLARE @j nvarchar(max); SELECT @j = {Many}; SELECT o.[key] FROM OPENJSON(@j) AS o;", "The SQL also reads @j: openjson reads the first object")]
    [InlineData($"SELECT json_query({Many}) AS d;", "json_query reads the first object and drops the rest without an error")]
    [InlineData($"SELECT JSON_QUERY(ISNULL({Many}, '[]'), '$') AS d;", "json_query reads the first object and drops the rest without an error")]
    [InlineData($"SELECT o.[key] FROM OPENJSON({Many}) AS o;", "openjson reads the first object and drops the rest without an error")]
    [InlineData($"SELECT json_value({Many}, '$.id') AS d;", "json_value reads the first object alone, and fails (13609) for a key that object doesn't have")]
    [InlineData($"SELECT json_modify({Many}, '$.id', 1) AS d;", "json_modify fails (13609)")]
    [InlineData($"SELECT CAST({Many} AS json) AS d;", "Converting it to json fails (13609)")]
    [InlineData($"SELECT CONVERT(json, {Many}) AS d;", "Converting it to json fails (13609)")]
    [InlineData($"DECLARE @d json = {Many}; SELECT @d AS d;", "Converting it to json fails (13609)")]
    [InlineData($"SELECT TRY_CAST({Many} AS json) AS d;", "Converting it to json gives NULL")]
    [InlineData($"SELECT TRY_CONVERT(json, {Many}) AS d;", "Converting it to json gives NULL")]
    public void A_subquery_is_warned_of_once_with_what_reads_it(string body, string? reader)
    {
        var warning = Assert.Single(Warnings(body));

        if (reader is null)
            Assert.DoesNotContain("json_query", warning.Message, StringComparison.Ordinal);
        else
            Assert.Contains(reader, warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($"INSERT shop.box (id, doc) VALUES (@id, {Many});")]
    [InlineData($"INSERT shop.box (id, doc) SELECT i.id, {Many} FROM shop.item AS i;")]
    [InlineData($"INSERT shop.box (id, doc) OUTPUT inserted.doc VALUES (@id, {Many});")]
    [InlineData($"MERGE shop.box AS b USING (SELECT @id AS id) AS s ON b.id = s.id WHEN NOT MATCHED THEN INSERT (id, doc) VALUES (s.id, {Many});")]
    [InlineData($"UPDATE shop.box SET doc = {Many} WHERE id = @id;")]
    public void Text_written_to_a_table_is_warned_of(string body) => Assert.Single(Warnings(body));

    [Theory]
    [InlineData($"SELECT REPLACE({Many}, '/', '-') AS d;")]
    [InlineData($"SELECT LTRIM({Many}) AS d;")]
    [InlineData($"SELECT COMPRESS({Many}) AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SET @j = REPLACE(@j, '/', '-'); SELECT @j AS d;")]
    public void Text_a_function_changes_is_warned_of(string body) => Assert.Single(Warnings(body));

    // What stands before the text says what it is a part of: an array, or an object with one value there.
    [Theory]
    [InlineData($$"""SELECT N'{"item":' + {{Many}} + N'}' AS d;""")]
    [InlineData($$"""SELECT N'{"id":' + CAST(@id AS nvarchar(9)) + N',"item":' + {{Many}} + N'}' AS d;""")]
    [InlineData($$"""SELECT CONCAT(N'{"ok":true,"item":', {{Many}}, N'}') AS d;""")]
    [InlineData($$"""DECLARE @j nvarchar(max) = {{Many}}; SELECT N'{"items":[],"item":' + @j + N'}' AS d;""")]
    [InlineData($"SELECT {Many} + N'' AS d;")]
    [InlineData($"SELECT CONCAT({Many}, N'') AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; PRINT N'sent ' + @j; SELECT @j AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT '[' + @j + ']' AS a, @j AS d;")]
    public void Text_joined_to_text_that_opens_no_array_is_warned_of(string body) => Assert.Single(Warnings(body));

    // Brackets around it are an array of every row, isjson asks whether it is JSON, and a test for NULL reads no object. Where a value that
    // isn't a literal stands before it, the array may be open already.
    [Theory]
    [InlineData($"SELECT '[' + {Many} + ']' AS d;")]
    [InlineData($"SELECT CONCAT('[', {Many}, ']') AS d;")]
    [InlineData($$"""SELECT N'{"items":[' + {{Many}} + N']}' AS d;""")]
    [InlineData($$"""SELECT N'[{"id":0},' + {{Many}} + N']' AS d;""")]
    [InlineData($"SELECT '[' + CAST({Many} AS nvarchar(max)) + ']' AS d;")]
    [InlineData($"SELECT '[' + REPLACE({Many}, '/', '-') + ']' AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT '[' + @j + ']' AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT '[' + ISNULL(@j, '') + ']' AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT CONCAT('[', COALESCE(@j, ''), ']') AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; IF @j IS NULL SET @j = ''; SET @j = '[' + @j + ']'; SELECT @j AS d;")]
    [InlineData($"DECLARE @j nvarchar(max); SET @j = {Many}; SELECT json_query(concat('[', @j, ']')) AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = '['; SET @j += {Many}; SELECT @j + ']' AS d;")]
    [InlineData($"DECLARE @h nvarchar(9) = '['; SELECT @h + {Many} + ']' AS d;")]
    [InlineData($"SELECT ISJSON({Many}) AS d;")]
    [InlineData($"SELECT LEN({Many}) AS d;")]
    [InlineData($"SELECT IIF({Many} IS NULL, 0, 1) AS d;")]
    public void Text_that_is_put_in_brackets_or_asked_about_is_not(string body) => Assert.Empty(Warnings(body));

    [Fact]
    public void A_whole_key_compared_with_a_parameter_the_query_file_leaves_undeclared_is_not_warned_of()
    {
        static bool Warned(string column) => InferQuery.Inferred(
            Tables, $"SELECT i.id FROM shop.item AS i WHERE i.{column} = @x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;").Diagnostics.Any(d => d.Code.ToString() == "HAR2111");

        Assert.False(Warned("id"));
        Assert.True(Warned("qty"));
    }

    [Fact]
    public void The_claim_stays_one_object_of_many_rows()
    {
        var document = InferProcedure.Inferred("*.*", [("tables.sql", Tables), ("p.sql", "CREATE PROCEDURE shop.p AS SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]).Expected();
        var result = Assert.Single(Assert.Single(document.Objects).Results!);

        Assert.Equal(IrCardinality.Many, result.Cardinality);
        Assert.IsType<IrRef>(result.Type);
    }
}

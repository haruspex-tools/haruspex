namespace Haruspex.DifferentialTests;

// A column written in parentheses or after a unary plus in a select list: the name SQL Server gives it, which Binder.ColumnName follows.
public partial class BindingObservationTests
{
    /// <summary>A table with an identity column, a ROWGUIDCOL, a name that needs brackets and a string, and one row.</summary>
    private const string Wrapped = """
        CREATE TABLE dbo.obs_wrapped (id int IDENTITY(1, 1) NOT NULL PRIMARY KEY, row_guid uniqueidentifier ROWGUIDCOL NOT NULL DEFAULT NEWID(), [odd name] int NOT NULL, s varchar(10) NOT NULL);
        INSERT INTO dbo.obs_wrapped ([odd name], s) VALUES (5, 'a');
        """;

    [Theory]
    [InlineData("SELECT (t.id) FROM dbo.obs_wrapped AS t", "id")]
    [InlineData("SELECT ((t.id)) FROM dbo.obs_wrapped AS t", "id")]
    [InlineData("SELECT (id) FROM dbo.obs_wrapped", "id")]
    [InlineData("SELECT (t.[id]) FROM dbo.obs_wrapped AS t", "id")]
    [InlineData("SELECT (dbo.obs_wrapped.id) FROM dbo.obs_wrapped", "id")]
    [InlineData("SELECT ([odd name]) FROM dbo.obs_wrapped", "odd name")]
    [InlineData("SELECT (t.id) AS other FROM dbo.obs_wrapped AS t", "other")]
    [InlineData("SELECT d.id FROM (SELECT (t.id) FROM dbo.obs_wrapped AS t) AS d", "id")]
    [InlineData("SELECT * FROM (SELECT ((t.id)) FROM dbo.obs_wrapped AS t) AS d", "id")]
    [InlineData("WITH c AS (SELECT (t.id) FROM dbo.obs_wrapped AS t) SELECT (c.id) FROM c", "id")]
    [InlineData("WITH c AS (SELECT (t.id) FROM dbo.obs_wrapped AS t) SELECT * FROM c", "id")]
    [InlineData("SELECT (t.id) FROM dbo.obs_wrapped AS t UNION ALL SELECT 1", "id")]
    [InlineData("SELECT ($IDENTITY), (t.$IDENTITY), ($ROWGUID) FROM dbo.obs_wrapped AS t", "id;id;row_guid")]
    public async Task A_column_in_parentheses_keeps_its_name(string query, string names) => Assert.Equal($"name: {names}", await Names(query));

    [Theory]
    [InlineData("SELECT (t.id) + 0 FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT (t.id + 0) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT -(t.id) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT -(-t.id) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT +(-t.id) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT ~t.id FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT ~~t.id FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT CAST(t.id AS int) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT IIF(1 = 1, t.id, 0) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT (1)")]
    [InlineData("DECLARE @v int = 1; SELECT (@v)")]
    [InlineData("SELECT (SELECT t.id) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT ((SELECT t.id)) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT 1 UNION ALL SELECT (t.id) FROM dbo.obs_wrapped AS t")]
    public async Task An_expression_in_parentheses_has_no_name(string query) => Assert.Equal("name: (none)", await Names(query));

    [Theory]
    [InlineData("SELECT +t.id FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT +(t.id) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT (+t.id) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT +(+(t.id)) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT d.id FROM (SELECT +t.id FROM dbo.obs_wrapped AS t) AS d")]
    [InlineData("SELECT +$IDENTITY FROM dbo.obs_wrapped")]
    public async Task A_column_after_a_unary_plus_keeps_its_name(string query)
    {
        Assert.Equal("name: id", await Names(query));
        Assert.EndsWith(""": [{"id":1}]""", (await Run([Wrapped], query + " FOR JSON PATH;")).ToString(), StringComparison.Ordinal);
        Assert.EndsWith(""": [{"id":1}]""", (await Run([Wrapped], query + " FOR JSON AUTO;")).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_string_after_a_unary_plus_keeps_its_name_and_select_into_copies_an_identity_through_one()
    {
        Assert.Equal("name: s", await Names("SELECT +t.s FROM dbo.obs_wrapped AS t"));
        Assert.Equal(
            "name,is_identity: id,True | name,is_identity: id,True",
            (await Run([Wrapped], """
                SELECT +t.id INTO #plus FROM dbo.obs_wrapped AS t;
                SELECT (t.id) INTO #wrapped FROM dbo.obs_wrapped AS t;
                SELECT name, is_identity FROM tempdb.sys.columns WHERE object_id = OBJECT_ID('tempdb..#plus');
                SELECT name, is_identity FROM tempdb.sys.columns WHERE object_id = OBJECT_ID('tempdb..#wrapped');
                """)).ToString());
    }

    [Theory]
    [InlineData("SELECT t.s COLLATE Latin1_General_BIN2 FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT t.s COLLATE DATABASE_DEFAULT FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT (t.s) COLLATE Latin1_General_BIN2 FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT (t.s COLLATE Latin1_General_BIN2) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT ((t.s) COLLATE Latin1_General_BIN2) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT +t.s COLLATE Latin1_General_BIN2 FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT (+t.s) COLLATE DATABASE_DEFAULT FROM dbo.obs_wrapped AS t")]
    public async Task A_column_with_collate_has_no_name_in_parentheses_or_not(string query)
    {
        Assert.Equal("name: (none)", await Names(query));

        // So FOR JSON refuses it, PATH and AUTO alike.
        Assert.Equal(13605, (await Run([Wrapped], query + " FOR JSON PATH;")).Error);
        Assert.Equal(13605, (await Run([Wrapped], query + " FOR JSON AUTO;")).Error);
    }

    [Theory]
    [InlineData("SELECT (t.id) FROM dbo.obs_wrapped AS t", """[{"id":1}]""")]
    [InlineData("SELECT ((t.id)) FROM dbo.obs_wrapped AS t", """[{"id":1}]""")]
    [InlineData("SELECT (id) FROM dbo.obs_wrapped", """[{"id":1}]""")]
    [InlineData("SELECT (t.[id]) FROM dbo.obs_wrapped AS t", """[{"id":1}]""")]
    [InlineData("SELECT ([odd name]) FROM dbo.obs_wrapped", """[{"odd name":5}]""")]
    [InlineData("SELECT d.id FROM (SELECT (t.id) FROM dbo.obs_wrapped AS t) AS d", """[{"id":1}]""")]
    [InlineData("WITH c AS (SELECT (t.id) FROM dbo.obs_wrapped AS t) SELECT (c.id) FROM c", """[{"id":1}]""")]
    [InlineData("WITH c AS (SELECT ((t.id)) FROM dbo.obs_wrapped AS t) SELECT * FROM c", """[{"id":1}]""")]
    [InlineData("SELECT ($IDENTITY) FROM dbo.obs_wrapped", """[{"id":1}]""")]
    public async Task A_column_in_parentheses_is_a_for_json_key_of_its_name(string query, string json)
    {
        Assert.EndsWith(": " + json, (await Run([Wrapped], query + " FOR JSON PATH;")).ToString(), StringComparison.Ordinal);
        Assert.EndsWith(": " + json, (await Run([Wrapped], query + " FOR JSON AUTO;")).ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT (t.id) + 0 FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT (t.id + 0) FROM dbo.obs_wrapped AS t")]
    [InlineData("SELECT ((SELECT t.id)) FROM dbo.obs_wrapped AS t")]
    public async Task For_json_refuses_an_expression_in_parentheses_without_an_alias(string query)
    {
        Assert.Equal(13605, (await Run([Wrapped], query + " FOR JSON PATH;")).Error);
        Assert.Equal(13605, (await Run([Wrapped], query + " FOR JSON AUTO;")).Error);
    }

    [Fact]
    public async Task A_column_in_parentheses_names_the_column_of_a_view_a_table_made_from_it_and_output()
    {
        string[] setup = [Wrapped, "CREATE VIEW dbo.obs_wrapped_view AS SELECT (t.id), ((t.s)) FROM dbo.obs_wrapped AS t;"];
        Assert.Equal(
            "id,s: 1,a | id,odd name: 1,5 | id,s: 2,b | $action,id: UPDATE,1",
            (await Run(setup, """
                SELECT * FROM dbo.obs_wrapped_view;
                SELECT (t.id), ([odd name]) INTO #made FROM dbo.obs_wrapped AS t;
                SELECT * FROM #made;
                INSERT INTO dbo.obs_wrapped ([odd name], s) OUTPUT (inserted.id), ((inserted.s)) VALUES (6, 'b');
                MERGE dbo.obs_wrapped AS t USING (VALUES (1)) AS s (id) ON s.id = t.id WHEN MATCHED THEN UPDATE SET s = 'c' OUTPUT ($action), (deleted.id);
                """)).ToString());

        // With COLLATE there is no name to make a table's column from.
        Assert.Equal(1038, (await Run(setup, "SELECT t.s COLLATE Latin1_General_BIN2 INTO #made FROM dbo.obs_wrapped AS t;")).Error);
    }

    /// <summary>The names SQL Server describes a query's columns by, <c>(none)</c> for a column without one.</summary>
    private async Task<string> Names(string query) =>
        (await Run([Wrapped], $"SELECT STRING_AGG(ISNULL(name, '(none)'), ';') WITHIN GROUP (ORDER BY column_ordinal) AS name FROM sys.dm_exec_describe_first_result_set(N'{query};', NULL, 0);")).ToString();
}

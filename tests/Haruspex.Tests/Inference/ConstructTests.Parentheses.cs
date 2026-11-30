using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A column in parentheses in a select list, named as SQL Server names it (observed: A_column_in_parentheses_keeps_its_name).
public partial class ConstructTests
{
    [Theory]
    [InlineData("SELECT (t.id), ((t.name)) FROM dbo.t AS t")]
    [InlineData("SELECT (id), (((name))) FROM dbo.t")]
    [InlineData("SELECT (t.[id]), (dbo.t.name) FROM dbo.t")]
    [InlineData("SELECT d.id, (d.name) FROM (SELECT (t.id), ((t.name)) FROM dbo.t AS t) AS d")]
    [InlineData("SELECT * FROM (SELECT ((t.id)), (t.name) FROM dbo.t AS t) AS d")]
    [InlineData("WITH c AS (SELECT (t.id), ((t.name)) FROM dbo.t AS t) SELECT (c.id), c.name FROM c")]
    [InlineData("WITH c AS (SELECT (t.id), ((t.name)) FROM dbo.t AS t) SELECT * FROM c")]
    public void A_column_in_parentheses_is_named_after_the_column(string query)
    {
        // As a row's field and as FOR JSON's key (A_column_in_parentheses_is_a_for_json_key_of_its_name).
        foreach (var clause in new[] { "", " FOR JSON PATH", " FOR JSON AUTO" })
        {
            var doc = Procedure(query + clause + ";");

            Assert.Empty(doc.Unknowns);
            Assert.Equal(["id", "name"], RowFields(doc).Select(f => f.Name));
            Assert.Equal(["int", "nvarchar(10)"], RowFields(doc).Select(f => Assert.IsType<IrScalar>(f.Type).Sql));
        }
    }

    [Theory]
    [InlineData("SELECT (t.id) + 0 FROM dbo.t AS t")]
    [InlineData("SELECT (t.id + 0) FROM dbo.t AS t")]
    [InlineData("SELECT ((t.id) + 0) FROM dbo.t AS t")]
    [InlineData("SELECT -(t.id) FROM dbo.t AS t")]
    [InlineData("SELECT (ABS(t.id)) FROM dbo.t AS t")]
    [InlineData("SELECT (SELECT t.id) FROM dbo.t AS t")]
    [InlineData("SELECT ((SELECT t.id)) FROM dbo.t AS t")]
    [InlineData("SELECT (1) FROM dbo.t AS t")]
    [InlineData("SELECT -(-t.id) FROM dbo.t AS t")]
    [InlineData("SELECT +(-t.id) FROM dbo.t AS t")]
    [InlineData("SELECT ~t.id FROM dbo.t AS t")]
    [InlineData("SELECT CAST(t.id AS int) FROM dbo.t AS t")]
    [InlineData("SELECT IIF(1 = 1, t.id, 0) FROM dbo.t AS t")]
    // A column with COLLATE has no name, wherever the COLLATE stands (A_column_with_collate_has_no_name_in_parentheses_or_not).
    [InlineData("SELECT t.name COLLATE Latin1_General_BIN2 FROM dbo.t AS t")]
    [InlineData("SELECT (t.name) COLLATE Latin1_General_BIN2 FROM dbo.t AS t")]
    [InlineData("SELECT (t.name COLLATE Latin1_General_BIN2) FROM dbo.t AS t")]
    [InlineData("SELECT ((t.name) COLLATE Latin1_General_BIN2) FROM dbo.t AS t")]
    [InlineData("SELECT +t.name COLLATE Latin1_General_BIN2 FROM dbo.t AS t")]
    [InlineData("SELECT (+t.name) COLLATE DATABASE_DEFAULT FROM dbo.t AS t")]
    public void An_expression_in_parentheses_or_a_column_with_collate_has_no_name(string query)
    {
        // A rowset's column without a name is typed in its place, unnamed (decision 0159); FOR JSON refuses one (13605).
        Assert.Null(Assert.Single(RowFields(Procedure(query + ";"))).Name);
        foreach (var clause in new[] { " FOR JSON PATH", " FOR JSON AUTO" })
            AssertUnknown(Procedure(query + clause + ";"), "results[0]", IrUnknownReason.UnnamedColumn);
    }

    [Theory]
    [InlineData("SELECT +t.id, +t.code FROM dbo.t AS t")]
    [InlineData("SELECT +(t.id), (+t.code) FROM dbo.t AS t")]
    [InlineData("SELECT +(+(t.id)), (+(+code)) FROM dbo.t AS t")]
    [InlineData("SELECT * FROM (SELECT +t.id, (+t.code) FROM dbo.t AS t) AS d")]
    [InlineData("WITH c AS (SELECT +t.id, +(t.code) FROM dbo.t AS t) SELECT +c.id, c.code FROM c")]
    public void A_column_after_a_unary_plus_is_named_after_the_column(string query)
    {
        // A_column_after_a_unary_plus_keeps_its_name.
        foreach (var clause in new[] { "", " FOR JSON PATH", " FOR JSON AUTO" })
        {
            var doc = Procedure(query + clause + ";");

            Assert.Empty(doc.Unknowns);
            Assert.Equal(["id", "code"], RowFields(doc).Select(f => f.Name));
        }
    }

    [Theory]
    [InlineData("SELECT +o.order_id, o.note INTO #made FROM dbo.orders AS o;")]
    [InlineData("SELECT (o.order_id), o.note INTO #made FROM dbo.orders AS o;")]
    public void An_insert_that_skips_an_identity_made_through_a_unary_plus_or_parentheses_is_typed(string into)
    {
        // A_string_after_a_unary_plus_keeps_its_name_and_select_into_copies_an_identity_through_one: so this insert is accepted,
        // and puts 'a' in note (An_insert_without_a_column_list_skips_an_identity_and_a_computed_column).
        var doc = OrdersProcedure(into + " INSERT INTO #made VALUES ('a'); SELECT * FROM #made;");

        Assert.Empty(doc.Unknowns);
        Assert.Equal(["order_id", "note"], RowFields(doc).Select(f => f.Name));
    }

    [Theory]
    [InlineData("SELECT +$identity, o.note FROM dbo.orders AS o;")]
    [InlineData("SELECT ($identity), (o.note) FROM dbo.orders AS o;")]
    [InlineData("SELECT ((o.$identity)), o.note FROM dbo.orders AS o;")]
    public void Identity_in_parentheses_is_named_after_the_identity_column(string body) =>
        Assert.Equal(["order_id", "note"], RowFields(OrdersProcedure(body)).Select(f => f.Name));

    [Fact]
    public void Rowguid_in_parentheses_is_unnamed_saying_the_table_names_it()
    {
        var unknown = Unknown(OrdersProcedure("SELECT (o.$rowguid) FROM dbo.orders AS o;"), "results[0]");

        Assert.Equal(IrUnknownReason.UnnamedColumn, unknown.Reason);
        Assert.Contains("ROWGUIDCOL", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_column_in_parentheses_names_the_column_of_a_view_a_table_made_from_it_and_output()
    {
        // A_column_in_parentheses_names_the_column_of_a_view_a_table_made_from_it_and_output.
        var doc = Infer(("tables.sql", Tables), ("v.sql", "CREATE VIEW dbo.v AS SELECT (t.id), ((t.name)) FROM dbo.t AS t;"), ("p.sql", """
            CREATE PROCEDURE dbo.p AS
            SELECT * FROM dbo.v;
            SELECT (t.id), ((t.name)) INTO #made FROM dbo.t AS t;
            SELECT * FROM #made;
            UPDATE dbo.t SET code = 1 OUTPUT (inserted.id), ((deleted.name));
            MERGE dbo.t AS t USING (VALUES (1)) AS s (id) ON s.id = t.id WHEN MATCHED THEN UPDATE SET code = 2 OUTPUT ($action), (inserted.name);
            """));

        Assert.Equal(["id", "name"], RowFields(doc, 0).Select(f => f.Name));
        Assert.Equal(["id", "name"], RowFields(doc, 1).Select(f => f.Name));
        Assert.Equal(["id", "name"], RowFields(doc, 2).Select(f => f.Name));
        Assert.Equal(["$action", "name"], RowFields(doc, 3).Select(f => f.Name));
    }
}

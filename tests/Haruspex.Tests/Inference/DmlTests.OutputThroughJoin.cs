using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A write's OUTPUT through a CTE or a derived table whose source joins. Observed in DmlObservationTests' OutputThroughJoin
// part.
public partial class DmlTests
{
    private const string Joined = "WITH c AS (SELECT i.id, i.label, i.qty, n.text FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id)";

    [Fact]
    public void Output_through_a_cte_of_a_join_is_typed_from_the_table_written()
    {
        // Observed: A_write_through_a_join_changes_the_one_source_its_columns_name_and_inserted_refuses_the_others. The claim
        // idiom: a batch of one table's rows, chosen through a join, changed and returned. The CTE's WHERE and the join's ON
        // held before the write; inserted.label is the column after it, nullable as declared.
        var doc = Doc(("p", """
            CREATE PROCEDURE dbo.p @n int AS
            WITH due AS (
                SELECT TOP (@n) i.id, i.label, i.qty FROM dbo.item AS i WITH (UPDLOCK, READPAST)
                INNER JOIN dbo.note AS n ON n.id = i.id
                WHERE i.label IS NOT NULL AND n.text IS NOT NULL ORDER BY i.id)
            UPDATE due SET qty = qty + 1, label = NULL OUTPUT inserted.id, inserted.label, inserted.qty, deleted.label AS was;
            """));

        var result = Assert.Single(Results(doc));
        Assert.Equal(["id", "label", "qty", "was"], Names(doc, result.Type));
        Assert.Equal("int", Assert.IsType<IrScalar>(Field(doc, "id").Type).Sql);
        Assert.False(Field(doc, "id").Nullable);
        Assert.Equal([IrNullRule.NullableColumn], Rules(Field(doc, "label")));
        Assert.False(Field(doc, "qty").Nullable);
        Assert.Equal([IrNullRule.NullableColumn], Rules(Field(doc, "was")));
        Assert.Equal(IrCardinality.Many, result.Cardinality);
    }

    [Theory]
    [InlineData("UPDATE c SET text = N't' OUTPUT inserted.text, deleted.text AS was, inserted.id;")]
    [InlineData("INSERT INTO c (text) OUTPUT inserted.text, inserted.text AS was, inserted.id VALUES (N't');")]
    [InlineData("MERGE c USING (VALUES (1, N't')) AS s (id, t) ON c.id = s.id WHEN MATCHED THEN UPDATE SET text = s.t WHEN NOT MATCHED THEN INSERT (text) VALUES (s.t) OUTPUT inserted.text, deleted.text AS was, inserted.id;")]
    public void A_write_through_a_join_changes_the_source_its_columns_name(string write)
    {
        // Observed: the SET, the INSERT's column list or the MERGE's actions name the table written, here the join's second;
        // inserted.id, a column of the first, is refused (404).
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {Joined} {write}"));

        Assert.Equal("nvarchar(20)", Assert.IsType<IrScalar>(Field(doc, "text").Type).Sql);
        Assert.IsType<IrScalar>(Field(doc, "was").Type);
        Assert.IsType<IrUnknownType>(Field(doc, "id").Type);
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains("refuses it (404)", StringComparison.Ordinal));
    }

    [Fact]
    public void The_other_sources_columns_are_unknown_in_inserted_and_deleted_alike()
    {
        // Observed: inserted.text is refused (404); deleted.text is the join's row, null where an outer join extends it even
        // when the server describes it as not null, which is not modelled (decision 0180).
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {Joined} UPDATE c SET label = N'x' OUTPUT inserted.text AS now, deleted.text AS was, inserted.label;"));

        Assert.IsType<IrScalar>(Field(doc, "label").Type);
        Assert.IsType<IrUnknownType>(Field(doc, "now").Type);
        Assert.IsType<IrUnknownType>(Field(doc, "was").Type);
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains("inserted.text", StringComparison.Ordinal) && u.Detail.Contains("refuses it (404)", StringComparison.Ordinal));
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains("deleted.text", StringComparison.Ordinal) && u.Detail.Contains("as the join found it", StringComparison.Ordinal));
    }

    [Fact]
    public void A_star_over_inserted_through_a_join_lists_the_other_sources_columns_as_unknown()
    {
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {Joined} UPDATE c SET label = N'x' OUTPUT inserted.*;"));

        Assert.Equal(["id", "label", "qty", "text"], Names(doc, Assert.Single(Results(doc)).Type));
        Assert.IsType<IrScalar>(Field(doc, "label").Type);
        Assert.IsType<IrUnknownType>(Field(doc, "text").Type);
    }

    [Theory]
    [InlineData("WITH c AS (SELECT n.id AS note, i.id, i.label FROM dbo.note AS n LEFT JOIN dbo.item AS i ON i.id = n.id) UPDATE c SET label = N'o' OUTPUT inserted.id, inserted.label;")]
    [InlineData("WITH c AS (SELECT n.id AS note, i.id, i.label FROM dbo.note AS n FULL JOIN dbo.item AS i ON i.id = n.id) UPDATE c SET label = N'o' OUTPUT inserted.id, inserted.label;")]
    [InlineData("WITH c AS (SELECT n.text, x.id, x.label FROM dbo.note AS n OUTER APPLY (SELECT TOP (1) i.id, i.label FROM dbo.item AS i WHERE i.id = n.id ORDER BY i.id) AS x) UPDATE c SET label = N'o' OUTPUT inserted.id, inserted.label;")]
    public void An_outer_join_never_nulls_the_columns_of_the_table_written(string write)
    {
        // Observed: An_outer_join_never_nulls_the_written_tables_columns_but_may_null_the_others_where_described_not_null. A row
        // the join null-extends has no row of the table to write.
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {write}"));

        Assert.False(Field(doc, "id").Nullable);
        Assert.Equal("int", Assert.IsType<IrScalar>(Field(doc, "id").Type).Sql);
        Assert.Equal([IrNullRule.NullableColumn], Rules(Field(doc, "label")));
    }

    [Theory]
    [InlineData("WITH a AS (SELECT i.id, i.label, n.text FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id), b AS (SELECT id AS n, label AS tag, text FROM a) UPDATE b SET tag = N'd' OUTPUT inserted.n, inserted.tag;")]
    [InlineData("WITH c AS (SELECT d.id AS n, d.label AS tag FROM (SELECT i.id, i.label FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id) AS d) UPDATE c SET tag = N'd' OUTPUT inserted.n, inserted.tag;")]
    [InlineData("UPDATE p SET tag = N'd' OUTPUT inserted.n, inserted.tag FROM (SELECT i.id AS n, i.label AS tag FROM dbo.item AS i JOIN dbo.note AS x ON x.id = i.id) AS p;")]
    [InlineData("WITH c AS (SELECT i.id AS n, i.label AS tag FROM dbo.item AS i, dbo.note AS x WHERE x.id = i.id) UPDATE c SET tag = N'd' OUTPUT inserted.n, inserted.tag;")]
    [InlineData("WITH c AS (SELECT a.id AS n, a.label AS tag, b.label AS other FROM dbo.item AS a JOIN dbo.item AS b ON b.id = a.id + 1) UPDATE c SET tag = N'd' OUTPUT inserted.n, inserted.tag;")]
    [InlineData("WITH c AS (SELECT i.id AS n, i.label AS tag, x.qty FROM dbo.item AS i CROSS APPLY (SELECT TOP (1) j.qty FROM dbo.item AS j WHERE j.id > i.id ORDER BY j.id) AS x) UPDATE c SET tag = N'd' OUTPUT inserted.n, inserted.tag;")]
    [InlineData("WITH c AS (SELECT i.*, n.text FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id) UPDATE c SET label = N'd' OUTPUT inserted.id AS n, inserted.label AS tag;")]
    public void The_join_may_be_at_any_level_and_of_any_kind(string write)
    {
        // Observed: a CTE over a CTE that joins, a derived table inside a CTE, a comma join, a self join and an APPLY.
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {write}"));

        Assert.False(Field(doc, "n").Nullable);
        Assert.Equal("nvarchar(10)", Assert.IsType<IrScalar>(Field(doc, "tag").Type).Sql);
    }

    [Theory]
    [InlineData("DELETE c OUTPUT deleted.label;", "refuses a DELETE")]
    [InlineData("MERGE c USING (VALUES (1)) AS s (id) ON c.id = s.id WHEN MATCHED AND s.id = 2 THEN DELETE WHEN MATCHED THEN UPDATE SET label = N'm' OUTPUT inserted.label;", "first table")]
    [InlineData("UPDATE c SET label = N'x', text = N'y' OUTPUT inserted.label;", "two sources")]
    [InlineData("MERGE c USING (VALUES (1)) AS s (id) ON c.id = s.id WHEN MATCHED THEN UPDATE SET label = N'm' WHEN NOT MATCHED THEN INSERT (text) VALUES (N'x') OUTPUT inserted.label;", "two sources")]
    [InlineData("INSERT INTO c OUTPUT inserted.label VALUES (1, N'x', 0, N'y');", "column list")]
    public void A_write_through_a_join_the_server_refuses_or_aims_elsewhere_is_unknown_with_why(string write, string why)
    {
        // Observed: A_delete_through_a_join_is_refused_and_a_merge_delete_through_one_removes_the_first_tables_row, and the 4405s
        // of A_write_through_a_join_changes_the_one_source_its_columns_name_and_inserted_refuses_the_others.
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {Joined} {write}"));

        Assert.IsType<IrUnknownType>(Field(doc, "label").Type);
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains(why, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("DELETE p OUTPUT deleted.label FROM (SELECT i.id, i.label FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id) AS p;", "refuses a DELETE")]
    [InlineData("WITH c AS (SELECT label, text FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id) UPDATE c SET label = N'x' OUTPUT inserted.label;", "without its source")]
    [InlineData("WITH c AS (SELECT * FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id) UPDATE c SET label = N'x' OUTPUT inserted.label;", "without its source")]
    [InlineData("WITH a AS (SELECT i.id, i.label, n.text FROM dbo.item AS i JOIN dbo.note AS n ON n.id = i.id), b AS (SELECT id, label, UPPER(text) AS loud FROM a) UPDATE b SET label = N'x' OUTPUT inserted.label;", "computed")]
    [InlineData("WITH c AS (SELECT i.id, i.label, n.text FROM dbo.item AS i JOIN dbo.note_view AS n ON n.id = i.id) UPDATE c SET label = N'x' OUTPUT inserted.label;", "not one table of the project")]
    [InlineData("DECLARE @t table (id int); WITH c AS (SELECT i.id, i.label FROM dbo.item AS i JOIN @t AS t ON t.id = i.id) UPDATE c SET label = N'x' OUTPUT inserted.label;", "table variable")]
    public void A_join_whose_sources_are_not_followed_is_unknown_with_why(string write, string why)
    {
        var doc = Doc(
            ("view", "CREATE VIEW dbo.note_view AS SELECT id, text FROM dbo.note;"),
            ("p", $"CREATE PROCEDURE dbo.p AS {write}"));

        Assert.IsType<IrUnknownType>(Field(doc, "label").Type);
        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Detail.Contains(why, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("WITH c AS (SELECT TOP (1) i.id, i.qty FROM dbo.item AS i JOIN dbo.note AS n ON n.id >= i.id ORDER BY i.id) UPDATE c SET qty = 5 OUTPUT inserted.id;", IrCardinality.AtMostOne)]
    [InlineData("WITH c AS (SELECT i.id, i.qty FROM (SELECT TOP (1) * FROM dbo.item ORDER BY id) AS i JOIN dbo.note AS n ON n.id >= i.id) UPDATE c SET qty = 5 OUTPUT inserted.id;", IrCardinality.AtMostOne)]
    [InlineData("WITH a AS (SELECT i.id, i.qty FROM dbo.item AS i JOIN dbo.note AS n ON n.id >= i.id), b AS (SELECT TOP (1) * FROM a ORDER BY id) UPDATE b SET qty = 5 OUTPUT inserted.id;", IrCardinality.AtMostOne)]
    [InlineData("WITH c AS (SELECT i.id, i.qty FROM dbo.item AS i JOIN (SELECT TOP (1) * FROM dbo.note ORDER BY id) AS n ON n.id <= i.id) UPDATE c SET qty = 5 OUTPUT inserted.id;", IrCardinality.Many)]
    [InlineData("WITH c AS (SELECT i.id, i.qty FROM dbo.item AS i JOIN dbo.note AS n ON n.id >= i.id) UPDATE c SET qty = 5 OUTPUT inserted.id;", IrCardinality.Many)]
    [InlineData("WITH c AS (SELECT n.text, x.id, x.qty FROM dbo.note AS n CROSS APPLY (SELECT TOP (1) i.id, i.qty FROM dbo.item AS i WHERE i.id <= n.id ORDER BY i.id DESC) AS x) UPDATE c SET qty = 5 OUTPUT inserted.id;", IrCardinality.Many)]
    [InlineData("WITH c AS (SELECT n.text, x.id, x.qty FROM dbo.note AS n OUTER APPLY (SELECT TOP (1) i.id, i.qty FROM dbo.item AS i WHERE i.id = n.id ORDER BY i.id) AS x) UPDATE c SET qty = 5 OUTPUT inserted.id;", IrCardinality.Many)]
    [InlineData("WITH c AS (SELECT TOP (1) n.text, x.id, x.qty FROM dbo.note AS n CROSS APPLY (SELECT i.id, i.qty FROM dbo.item AS i WHERE i.id <= n.id) AS x ORDER BY n.id) UPDATE c SET qty = 5 OUTPUT inserted.id;", IrCardinality.AtMostOne)]
    [InlineData("UPDATE x SET qty = 5 OUTPUT inserted.id FROM dbo.note AS n CROSS APPLY (SELECT TOP (1) i.id, i.qty FROM dbo.item AS i WHERE i.id <= n.id ORDER BY i.id DESC) AS x;", IrCardinality.Many)]
    [InlineData("UPDATE x SET qty = 5 OUTPUT inserted.id FROM dbo.note AS n OUTER APPLY (SELECT TOP (1) i.id, i.qty FROM dbo.item AS i WHERE i.id <= n.id ORDER BY i.id DESC) AS x;", IrCardinality.Many)]
    [InlineData("UPDATE x SET qty = 5 OUTPUT inserted.id FROM (SELECT TOP (1) i.id, i.qty FROM dbo.item AS i ORDER BY i.id) AS x CROSS APPLY (SELECT n.text FROM dbo.note AS n WHERE n.id >= x.id) AS k;", IrCardinality.AtMostOne)]
    public void Top_1_limits_a_write_through_a_join_only_on_the_written_tables_way(string write, IrCardinality rows)
    {
        // Observed: A_row_joined_to_many_is_output_once_and_top_1_limits_only_on_the_written_tables_way. A TOP (1) on an APPLY's
        // applied side limits the rows for each outer row, so it doesn't count.
        var doc = Doc(("p", $"CREATE PROCEDURE dbo.p AS {write}"));

        Assert.Equal(rows, Assert.Single(Results(doc)).Cardinality);
    }
}

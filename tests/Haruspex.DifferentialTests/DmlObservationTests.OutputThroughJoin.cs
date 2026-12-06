namespace Haruspex.DifferentialTests;

// A write's OUTPUT through a CTE or a derived table whose source joins: which table the write changes, what inserted and
// deleted hold for its columns and for the other source's, and how many rows it returns.
public partial class DmlObservationTests
{
    // dbo.obs_item 1 and 2, dbo.obs_note 1, 2 and 3 (text n1, null, n3): note 3 has no item.
    private static readonly string[] ItemsAndNotes = [Item, Seed, Note, "INSERT INTO dbo.obs_note (text) VALUES (N'n1'), (NULL), (N'n3');"];
    private const string Joined = "WITH c AS (SELECT i.id, i.label, i.qty, n.text FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id)";

    [Fact]
    public async Task A_write_through_a_join_changes_the_one_source_its_columns_name_and_inserted_refuses_the_others()
    {
        // inserted and deleted of the table written are its columns as declared, after and before the write.
        const string Described = """
            SELECT CONCAT(name, ' ', system_type_name, ' ', is_nullable) AS c FROM sys.dm_exec_describe_first_result_set(N'
              WITH c AS (SELECT i.id, i.label, n.text FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id)
              UPDATE c SET label = NULL OUTPUT inserted.id, inserted.label, deleted.label AS was;', NULL, 0) ORDER BY column_ordinal;
            """;
        Assert.Equal("c: id int 0;label nvarchar(10) 1;was nvarchar(10) 1", (await Run(ItemsAndNotes, Described)).ToString());
        Assert.Equal("id,label,was: 1,null,one", (await Run(ItemsAndNotes, $"{Joined} UPDATE c SET label = NULL OUTPUT inserted.id, inserted.label, deleted.label AS was WHERE id = 1;")).ToString());

        // UPDATE: the SET says which table. inserted of the other is refused (404), alone or under a star; deleted of the other
        // is allowed, as the join found it. Columns of both are refused (4405).
        Assert.Equal(404, (await Run(ItemsAndNotes, $"{Joined} UPDATE c SET label = N'j' OUTPUT inserted.text;")).Error);
        Assert.Equal(404, (await Run(ItemsAndNotes, $"{Joined} UPDATE c SET label = N'j' OUTPUT inserted.*;")).Error);
        Assert.Equal("text: n1", (await Run(ItemsAndNotes, $"{Joined} UPDATE c SET label = N'j' OUTPUT deleted.text WHERE id = 1;")).ToString());
        Assert.Equal("text,was: t,n1", (await Run(ItemsAndNotes, $"{Joined} UPDATE c SET text = N't' OUTPUT inserted.text, deleted.text AS was WHERE id = 1;")).ToString());
        Assert.Equal(404, (await Run(ItemsAndNotes, $"{Joined} UPDATE c SET text = N't' OUTPUT inserted.label;")).Error);
        Assert.Equal(4405, (await Run(ItemsAndNotes, $"{Joined} UPDATE c SET label = N'j', text = N'k';")).Error);

        // INSERT: the column list says which; without one, it is refused.
        Assert.Equal("id,label,qty: 3,null,0", (await Run(ItemsAndNotes, $"{Joined} INSERT INTO c (id) OUTPUT inserted.id, inserted.label, inserted.qty VALUES (3);")).ToString());
        Assert.Equal(404, (await Run(ItemsAndNotes, $"{Joined} INSERT INTO c (id) OUTPUT inserted.text VALUES (3);")).Error);
        Assert.Equal(4405, (await Run(ItemsAndNotes, $"{Joined} INSERT INTO c VALUES (3, N'x', 0, N'y');")).Error);

        // MERGE without DELETE: the table its UPDATE and INSERT name, here the join's second; naming both is refused.
        Assert.Equal("$action,text,was: UPDATE,m,n1;INSERT,new,null | notes: 4", (await Run(ItemsAndNotes, $"""
            {Joined} MERGE c USING (VALUES (1, N'm'), (9, N'new')) AS s (id, t) ON c.id = s.id
            WHEN MATCHED THEN UPDATE SET text = s.t WHEN NOT MATCHED THEN INSERT (text) VALUES (s.t) OUTPUT $action, inserted.text, deleted.text AS was;
            SELECT COUNT(*) AS notes FROM dbo.obs_note;
            """)).ToString());
        Assert.Equal(404, (await Run(ItemsAndNotes, $"{Joined} MERGE c USING (VALUES (1)) AS s (id) ON c.id = s.id WHEN MATCHED THEN UPDATE SET text = N'm' OUTPUT inserted.label;")).Error);
        Assert.Equal(4405, (await Run(ItemsAndNotes, $"{Joined} MERGE c USING (VALUES (1)) AS s (id) ON c.id = s.id WHEN MATCHED THEN UPDATE SET label = N'm', text = N'm';")).Error);
        Assert.Equal(4405, (await Run(ItemsAndNotes,
            $"{Joined} MERGE c USING (VALUES (1), (9)) AS s (id) ON c.id = s.id WHEN MATCHED THEN UPDATE SET label = N'm' WHEN NOT MATCHED THEN INSERT (text) VALUES (N'x');")).Error);

        // A self join is two sources: inserted of the one not written is refused.
        const string Self = "WITH c AS (SELECT a.id, a.label, b.label AS other FROM dbo.obs_item AS a JOIN dbo.obs_item AS b ON b.id = a.id + 1)";
        Assert.Equal("id,label,other: 1,s,null", (await Run(ItemsAndNotes, $"{Self} UPDATE c SET label = N's' OUTPUT inserted.id, inserted.label, deleted.other;")).ToString());
        Assert.Equal(404, (await Run(ItemsAndNotes, $"{Self} UPDATE c SET label = N's' OUTPUT inserted.other;")).Error);

        // The join one level down: a CTE over a CTE that joins, a derived table inside a CTE, and a comma join.
        Assert.Equal("n,tag: 1,d", (await Run(ItemsAndNotes,
            "WITH a AS (SELECT i.id, i.label, n.text FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id), b AS (SELECT id AS n, label AS tag, text FROM a) UPDATE b SET tag = N'd' OUTPUT inserted.n, inserted.tag WHERE n = 1;")).ToString());
        Assert.Equal("id,label: 1,d", (await Run(ItemsAndNotes,
            "WITH c AS (SELECT d.id, d.label FROM (SELECT i.id, i.label FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id) AS d) UPDATE c SET label = N'd' OUTPUT inserted.id, inserted.label WHERE id = 1;")).ToString());
        Assert.Equal("id,label: 1,d", (await Run(ItemsAndNotes,
            "WITH c AS (SELECT i.id, i.label FROM dbo.obs_item AS i, dbo.obs_note AS n WHERE n.id = i.id) UPDATE c SET label = N'd' OUTPUT inserted.id, inserted.label WHERE id = 1;")).ToString());

        // A level's computed column over the other source is refused in inserted, like its column.
        Assert.Equal(404, (await Run(ItemsAndNotes,
            "WITH a AS (SELECT i.id, i.label, n.text FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id), b AS (SELECT id, label, UPPER(text) AS loud FROM a) UPDATE b SET label = N'd' OUTPUT inserted.loud;")).Error);
    }

    [Fact]
    public async Task A_delete_through_a_join_is_refused_and_a_merge_delete_through_one_removes_the_first_tables_row()
    {
        // DELETE through a join is refused (4405), even when the source names one table's columns only.
        Assert.Equal(4405, (await Run(ItemsAndNotes, $"{Joined} DELETE c;")).Error);
        Assert.Equal(4405, (await Run(ItemsAndNotes, "WITH c AS (SELECT i.id FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id) DELETE c OUTPUT deleted.id;")).Error);
        Assert.Equal(4405, (await Run(ItemsAndNotes, "DELETE p OUTPUT deleted.id FROM (SELECT i.id FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id) AS p;")).Error);

        // A MERGE's DELETE is taken, and removes the row of the join's first table, although the CTE names only the second's.
        Assert.Equal("id: 1 | items,notes: 1,3", (await Run(ItemsAndNotes, """
            WITH c AS (SELECT n.id, n.text FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id = i.id)
            MERGE c USING (VALUES (1)) AS s (id) ON c.id = s.id WHEN MATCHED THEN DELETE OUTPUT deleted.id;
            SELECT (SELECT COUNT(*) FROM dbo.obs_item) AS items, (SELECT COUNT(*) FROM dbo.obs_note) AS notes;
            """)).ToString());
    }

    [Fact]
    public async Task An_outer_join_never_nulls_the_written_tables_columns_but_may_null_the_others_where_described_not_null()
    {
        // The written table on the null-extended side: a row it lacks is not written, so its columns are as declared. Item 2's
        // note has a null text; note 3 has no item.
        Assert.Equal("id,text: 1,o;2,o", (await Run(ItemsAndNotes,
            "WITH c AS (SELECT i.id AS item, n.id, n.text FROM dbo.obs_item AS i LEFT JOIN dbo.obs_note AS n ON n.id = i.id) UPDATE c SET text = N'o' OUTPUT inserted.id, inserted.text;")).ToString());
        Assert.Equal("id: 1;2", (await Run(ItemsAndNotes,
            "WITH c AS (SELECT i.id, i.qty, n.text FROM dbo.obs_note AS n FULL JOIN dbo.obs_item AS i ON n.id = i.id) UPDATE c SET qty = 7 OUTPUT inserted.id;")).ToString());

        // Through OUTER APPLY too: a note without an item has no row of it to write.
        Assert.Equal("id,label: 1,o;2,o", (await Run(ItemsAndNotes,
            "WITH c AS (SELECT n.text, x.id, x.label FROM dbo.obs_note AS n OUTER APPLY (SELECT TOP (1) i.id, i.label FROM dbo.obs_item AS i WHERE i.id = n.id ORDER BY i.id) AS x) UPDATE c SET label = N'o' OUTPUT inserted.id, inserted.label;")).ToString());

        // The other source's column in deleted is null where the outer join extends it, qty int NOT NULL included.
        Assert.Equal("id,qty: 1,1;2,2;3,null", (await Run(ItemsAndNotes,
            "WITH c AS (SELECT n.id, n.text, i.qty FROM dbo.obs_note AS n LEFT JOIN dbo.obs_item AS i ON i.id = n.id) UPDATE c SET text = N'o' OUTPUT inserted.id, deleted.qty;")).ToString());

        // Under OUTER APPLY the server describes that column as not null, and returns null in it: its metadata is wrong there,
        // which is why haruspex leaves deleted's columns of a source not written unknown (decision 0180).
        const string Applied = "WITH c AS (SELECT n.id, n.text, x.qty FROM dbo.obs_note AS n OUTER APPLY (SELECT TOP (1) i.qty FROM dbo.obs_item AS i WHERE i.id = n.id ORDER BY i.id) AS x) UPDATE c SET text = N'o' OUTPUT inserted.id, deleted.qty";
        Assert.Equal("c: id int 0;qty int 0", (await Run(ItemsAndNotes,
            $"SELECT CONCAT(name, ' ', system_type_name, ' ', is_nullable) AS c FROM sys.dm_exec_describe_first_result_set(N'{Applied.Replace("'", "''", StringComparison.Ordinal)};', NULL, 0) ORDER BY column_ordinal;")).ToString());
        Assert.Equal("id,qty: 1,1;2,2;3,null", (await Run(ItemsAndNotes,
            $"DECLARE @t table (id int, qty int); {Applied} INTO @t; SELECT id, qty FROM @t ORDER BY id;")).ToString());
    }

    [Fact]
    public async Task A_row_joined_to_many_is_output_once_and_top_1_limits_only_on_the_written_tables_way()
    {
        // Item 1 joins notes 1, 2 and 3; item 2 joins notes 2 and 3.
        const string Count = "DECLARE @t table (id int); {0} INTO @t; SELECT COUNT(*) AS n, COUNT(DISTINCT id) AS d FROM @t;";
        const string CountFrom = "DECLARE @t table (id int); {0}; SELECT COUNT(*) AS n, COUNT(DISTINCT id) AS d FROM @t;";
        Assert.Equal("n,d: 2,2", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, Count,
            "WITH c AS (SELECT i.id, i.qty, n.text FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id >= i.id) UPDATE c SET qty = 5 OUTPUT inserted.id"))).ToString());

        // TOP (1) over the join, or on the written table's way down, limits it to one row; on the other source's way, not.
        Assert.Equal("n,d: 1,1", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, Count,
            "WITH c AS (SELECT TOP (1) i.id, i.qty FROM dbo.obs_item AS i JOIN dbo.obs_note AS n ON n.id >= i.id ORDER BY i.id) UPDATE c SET qty = 5 OUTPUT inserted.id"))).ToString());
        Assert.Equal("n,d: 1,1", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, Count,
            "WITH c AS (SELECT i.id, i.qty, n.text FROM (SELECT TOP (1) * FROM dbo.obs_item ORDER BY id) AS i JOIN dbo.obs_note AS n ON n.id >= i.id) UPDATE c SET qty = 5 OUTPUT inserted.id"))).ToString());
        Assert.Equal("n,d: 2,2", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, Count,
            "WITH c AS (SELECT i.id, i.qty FROM dbo.obs_item AS i JOIN (SELECT TOP (1) * FROM dbo.obs_note ORDER BY id) AS n ON n.id <= i.id) UPDATE c SET qty = 5 OUTPUT inserted.id"))).ToString());

        // A TOP (1) on the applied side of an APPLY limits the rows for each outer row, not the write: every note applies an
        // item, so both items are written.
        Assert.Equal("n,d: 2,2", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, Count,
            "WITH c AS (SELECT n.text, x.id, x.qty FROM dbo.obs_note AS n CROSS APPLY (SELECT TOP (1) i.id, i.qty FROM dbo.obs_item AS i WHERE i.id <= n.id ORDER BY i.id DESC) AS x) UPDATE c SET qty = 5 OUTPUT inserted.id"))).ToString());

        // So does one in the write's own FROM, CROSS or OUTER APPLY: the derived table written is read for each note.
        Assert.Equal("n,d: 2,2", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, CountFrom,
            "UPDATE x SET qty = 5 OUTPUT inserted.id INTO @t FROM dbo.obs_note AS n CROSS APPLY (SELECT TOP (1) i.id, i.qty FROM dbo.obs_item AS i WHERE i.id <= n.id ORDER BY i.id DESC) AS x"))).ToString());
        Assert.Equal("n,d: 2,2", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, CountFrom,
            "UPDATE x SET qty = 5 OUTPUT inserted.id INTO @t FROM dbo.obs_note AS n OUTER APPLY (SELECT TOP (1) i.id, i.qty FROM dbo.obs_item AS i WHERE i.id <= n.id ORDER BY i.id DESC) AS x"))).ToString());

        // On an APPLY's left side it is read once, and limits the write.
        Assert.Equal("n,d: 1,1", (await Run(ItemsAndNotes, string.Format(System.Globalization.CultureInfo.InvariantCulture, CountFrom,
            "UPDATE x SET qty = 5 OUTPUT inserted.id INTO @t FROM (SELECT TOP (1) i.id, i.qty FROM dbo.obs_item AS i ORDER BY i.id) AS x CROSS APPLY (SELECT n.text FROM dbo.obs_note AS n WHERE n.id >= x.id) AS k"))).ToString());
    }
}

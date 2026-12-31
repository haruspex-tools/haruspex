namespace Haruspex.Tests.Inference;

// A MERGE's INSERT that reads its target, or a WHEN NOT MATCHED BY SOURCE that reads its source, refuses its module (docs/decisions/0304).
public partial class RefusedObjectTests
{
    private const string Merged = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL, g geometry NULL);
        GO
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, v int NULL, z int NULL);
        GO
        CREATE SCHEMA x;
        GO
        CREATE TABLE x.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL);
        GO
        CREATE TABLE dbo.sg (id int NOT NULL PRIMARY KEY, v int NULL, q geometry NULL, k geometry NULL);
        GO
        CREATE TABLE dbo.tg (id int NOT NULL PRIMARY KEY, v int NULL, o geometry NULL);
        GO
        CREATE SYNONYM dbo.unset FOR dbo.gone;
        """;

    private const string Into = "MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id ", Inserts = "WHEN NOT MATCHED THEN INSERT (id, v) VALUES ", BySource = "WHEN NOT MATCHED BY SOURCE THEN UPDATE SET ";
    private const string OfTarget = ", a column of its target, which has no row there, and SQL Server refuses it (error 4104)", OfSource = ", a column of its source, which has no row there, and SQL Server refuses it (error 4104)";
    private const string First = ", unless it finds another error first";

    [Theory]
    [InlineData($"{Into}{Inserts}(q.id, 1);", $"the MERGE's INSERT reads q.id{OfTarget}")]
    [InlineData($"{Into}{Inserts}(o.id, (SELECT MAX(a.v) FROM dbo.o AS a WHERE a.id = q.id));", $"the MERGE's INSERT reads q.id{OfTarget}")]
    [InlineData($"{Into}{Inserts}(q.id, {Date});", $"the MERGE's INSERT reads q.id{OfTarget}")]
    [InlineData($"MERGE dbo.k USING dbo.o ON o.id = k.id {Inserts}(dbo.k.id, 1);", $"the MERGE's INSERT reads dbo.k.id{OfTarget}")]
    [InlineData($"{Into}{BySource}v = o.v;", $"the MERGE's WHEN NOT MATCHED BY SOURCE reads o.v{OfSource}")]
    [InlineData($"{Into}{BySource}w = {Date}, v = o.v;", $"the MERGE's WHEN NOT MATCHED BY SOURCE reads o.v{OfSource}")]
    public void What_a_when_reads_of_the_table_with_no_row_there_refuses_the_module(string merge, string why)
    {
        var message = Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Merged, merge))).Message;

        Assert.Contains(why, message, StringComparison.Ordinal);
        Assert.DoesNotContain(First, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($"{Into}{Inserts}(o.v + {Date}, q.id);")]
    [InlineData($"{Into}{Inserts}(q.id, w);")]
    [InlineData($"{Into}{Inserts}(q.id);")]
    [InlineData($"{Into}WHEN NOT MATCHED AND q.v = 1 THEN INSERT (id, v) VALUES (q.id, 1);")]
    [InlineData($"{Into}{BySource}v = o.v {Inserts}(o.v + {Date}, 1);")]
    [InlineData($"{Into}{Inserts}(k.id, {Date});")]
    // Which is first goes by the columns the actions write.
    [InlineData($"{Into}WHEN MATCHED THEN UPDATE SET v = o.v + {Date} {Inserts}(o.id, q.v);")]
    [InlineData($"{Into}WHEN MATCHED THEN UPDATE SET w = o.v + {Date} {BySource}v = o.v;")]
    [InlineData($"{Into}{BySource}v = o.v WHEN MATCHED THEN UPDATE SET w = o.v + {Date};")]
    [InlineData($"{Into}{BySource}w = o.v, v = q.v + {Date};")]
    [InlineData($"{Into}{BySource}w = q.w + {Date}, v = o.v;")]
    // A column the target lacks, which the source has.
    [InlineData($"{Into}WHEN MATCHED THEN UPDATE SET w += {Date}, z = 1;")]
    public void Beside_what_the_server_may_refuse_first_it_is_said_with_a_doubt(string merge) =>
        Assert.Contains(First, Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Merged, merge))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData($"{Into}{Inserts}(o.id, o.v);")]
    [InlineData($"{Into}{Inserts}(id, v);")]
    [InlineData($"{Into}{Inserts}((SELECT MAX(q.id) FROM dbo.o AS q), 1);")]
    [InlineData($"{Into}{Inserts}(o.id, q.g.STNumPoints());")]
    [InlineData($"{Into}WHEN MATCHED THEN UPDATE SET v = q.v + o.v;")]
    [InlineData($"{Into}{BySource}v = q.w;")]
    [InlineData($"MERGE dbo.k AS a USING dbo.k AS k ON a.id = k.id {Inserts}(k.id, k.v);")]
    [InlineData($"MERGE x.k USING dbo.k ON x.k.id = dbo.k.id {Inserts}(k.id, 1);")]
    // By a column's name, whose property is read.
    [InlineData($"MERGE dbo.k AS q USING dbo.sg AS o ON o.id = q.id {Inserts}(o.id, q.STSrid);")]
    [InlineData($"MERGE dbo.k USING dbo.sg AS o ON o.id = k.id {Inserts}(o.id, k.STSrid);")]
    [InlineData($"MERGE dbo.k AS q USING (SELECT id, q FROM dbo.sg) AS o ON o.id = q.id {Inserts}(o.id, q.STSrid);")]
    [InlineData($"MERGE dbo.k AS q USING dbo.sg AS o ON o.id = q.id {Inserts}(o.id, o.q.STSrid);")]
    [InlineData($"{Into}{Inserts}(o.id, (SELECT MAX(q.STSrid) FROM dbo.sg));")]
    [InlineData($"MERGE dbo.tg AS q USING dbo.o AS o ON o.id = q.id {BySource}v = o.STSrid;")]
    // Over a table that isn't there as the module is created.
    [InlineData($"MERGE dbo.k AS q USING dbo.unset AS o ON o.id = q.id {Inserts}(q.id, 1);")]
    [InlineData($"MERGE dbo.k AS q USING dbo.gone(1) AS o ON o.id = q.id {Inserts}(q.id, 1);")]
    [InlineData($"CREATE TABLE #t (id int, v int); MERGE #t AS q USING dbo.o AS o ON o.id = q.id {Inserts}(q.id, 1);")]
    [InlineData($"CREATE TABLE #t (id int, v int); MERGE dbo.k AS q USING #t AS o ON o.id = q.id {Inserts}(q.id, 1);")]
    public void A_name_the_server_takes_or_may_take_refuses_nothing(string merge) =>
        Assert.Empty(Refusals(Inferred("Latin1_General_100_CI_AS", Merged, merge)));
}

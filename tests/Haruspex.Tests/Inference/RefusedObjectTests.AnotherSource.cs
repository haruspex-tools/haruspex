namespace Haruspex.Tests.Inference;

// A SET that names a column of another source than what the write writes refuses its module (docs/decisions/0296).
public partial class RefusedObjectTests
{
    private const string Sourced = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL);
        GO
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, v int NULL);
        GO
        CREATE TABLE dbo.held (id int NOT NULL PRIMARY KEY, x xml NULL, g geometry NULL, v int NULL, w int NULL);
        GO
        CREATE VIEW dbo.kv AS SELECT id, v, w FROM dbo.k;
        GO
        CREATE SYNONYM dbo.sk FOR dbo.k;
        GO
        CREATE VIEW dbo.kd AS SELECT DISTINCT id, v, w FROM dbo.k;
        """;

    [Theory]
    [InlineData("UPDATE dbo.k SET o.v = 1", "o.v = 1 sets o.v, not a column of the UPDATE's target")]
    [InlineData("UPDATE q SET k.v = 1 FROM dbo.k AS q", "k.v = 1 sets k.v, not a column of the UPDATE's target")]
    [InlineData("UPDATE q SET dbo.q.v = 1 FROM dbo.k AS q", "dbo.q.v = 1 sets dbo.q.v, not a column of the UPDATE's target")]
    [InlineData("DECLARE @t TABLE (v int); UPDATE q SET [@t].v = 1 FROM @t AS q", "[@t].v = 1 sets [@t].v, not a column of the UPDATE's target")]
    [InlineData($"UPDATE q SET v = {Date}, o.v += {Date} FROM dbo.k AS q JOIN dbo.o AS o ON o.id = q.id", "sets o.v, not a column of the UPDATE's target")]
    [InlineData("DECLARE @d date; UPDATE dbo.k SET o.v = 1, @d = v = 1", "o.v = 1 sets o.v, not a column of the UPDATE's target")]
    [InlineData("UPDATE dbo.kd SET o.v = 1", "sets o.v, not a column of the UPDATE's target")]
    [InlineData("UPDATE dbo.k SET .v = 1", "sets .v, not a column of the UPDATE's target")]
    [InlineData("UPDATE dbo.k SET .q.v = 1 FROM dbo.k AS q", "sets .q.v, not a column of the UPDATE's target")]
    [InlineData("UPDATE q SET .q.v = 1 FROM dbo.k AS q", "sets .q.v, not a column of the UPDATE's target")]
    [InlineData("WITH q AS (SELECT * FROM dbo.k) UPDATE q SET .q.v = 1", "sets .q.v, not a column of the UPDATE's target")]
    [InlineData("MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET o.v = 1;", "sets o.v, not a column of the MERGE's target")]
    public void A_set_of_a_column_of_another_source_refuses_the_module(string write, string why) =>
        Assert.Contains($"{why}, which SQL Server refuses (error 4104), so the procedure cannot be created; name a column of the target, alone or by the target's name", Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, write))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("UPDATE dbo.k SET k.v = 1 FROM dbo.k AS q")]
    [InlineData("UPDATE k SET dbo.k.v = 1")]
    [InlineData("UPDATE dbo.k SET [\uFF4B].v = 1")]
    [InlineData("DECLARE @t TABLE (v int); UPDATE @t SET [@t].v = 1")]
    [InlineData("DECLARE @t TABLE (v int); UPDATE @t SET [\uFF20t].v = 1")]
    [InlineData("MERGE dbo.k USING dbo.o AS o ON o.id = k.id WHEN MATCHED THEN UPDATE SET dbo.k.v = 1;")]
    // An empty name before the target's own is no schema.
    [InlineData("UPDATE dbo.k SET .k.v = 1")]
    [InlineData("UPDATE dbo.k SET .[k].v = 1 FROM dbo.k AS q")]
    [InlineData("UPDATE dbo.kv SET .kv.v = 1")]
    [InlineData("MERGE dbo.k USING dbo.o AS o ON o.id = k.id WHEN MATCHED THEN UPDATE SET .k.v = 1;")]
    // The database's own name may be the first of four, and a column's the first of two.
    [InlineData("UPDATE dbo.k SET shop.dbo.k.v = 1")]
    [InlineData("UPDATE dbo.held SET g.STSrid = 1")]
    [InlineData("UPDATE dbo.held SET x.v = 1")]
    [InlineData("UPDATE dbo.held SET g.v = 1")]
    // A table made as it runs, and one the project lacks.
    [InlineData("CREATE TABLE #t (v int); UPDATE #t SET o.v = 1")]
    [InlineData("UPDATE dbo.gone SET o.v = 1")]
    [InlineData("UPDATE dbo.k SET o.v = 1 WHERE v IN (SELECT 1 FROM dbo.gone)")]
    public void A_set_by_a_name_the_server_takes_or_may_take_refuses_nothing(string write) =>
        Assert.Empty(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, write)));

    [Fact]
    public void An_empty_name_before_a_synonym_s_own_is_not_said_to_be_another_source_s() =>
        Assert.DoesNotContain(Inferred("Latin1_General_100_CI_AS", Sourced, "UPDATE dbo.sk SET .sk.v = 1").Diagnostics, d => d.Message.Contains("4104", StringComparison.Ordinal));

    [Theory]
    [InlineData("UPDATE q SET o.v = 1 FROM dbo.k AS q JOIN dbo.o FOR SYSTEM_TIME ALL AS o ON o.id = q.id")]
    [InlineData("UPDATE q SET o.v = 1 FROM dbo.k AS q WHERE EXISTS (SELECT 1 FROM dbo.o FOR SYSTEM_TIME ALL)")]
    [InlineData("WITH c AS (SELECT id FROM dbo.o FOR SYSTEM_TIME ALL) UPDATE q SET o.v = 1 FROM dbo.k AS q JOIN c ON c.id = q.id")]
    [InlineData("MERGE dbo.k AS q USING (SELECT id FROM dbo.o FOR SYSTEM_TIME ALL) AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET o.v = 1;")]
    public void Beside_a_table_read_for_system_time_which_may_have_no_history_the_error_is_said_with_a_doubt(string write) =>
        Assert.Contains("(error 4104, unless it finds another error first)", Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, write))).Message, StringComparison.Ordinal);

    [Fact]
    public void After_a_name_of_four_parts_an_error_of_the_set_is_said_with_a_doubt() =>
        Assert.Contains("(error 206, unless it finds another error first)", Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, $"UPDATE dbo.k SET shop.dbo.k.v = {Date}"))).Message, StringComparison.Ordinal);
}

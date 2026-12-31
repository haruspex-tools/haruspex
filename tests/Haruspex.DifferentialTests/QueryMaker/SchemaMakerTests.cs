using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>Schemas made from a seed, the rows made for them, and how a finding over one shrinks.</summary>
public class SchemaMakerTests(SqlServerFixture server)
{
    private static readonly IReadOnlyList<int> Seeds = [.. Enumerable.Range(1, 60)];

    [Fact]
    public void A_seed_gives_one_schema_and_most_seeds_another()
    {
        Assert.Equal(SchemaMaker.Make(3).Script, SchemaMaker.Make(3).Script);
        Assert.Equal(Seeds.Count, Seeds.Select(s => SchemaMaker.Make(s).Script).Distinct().Count());
        Assert.Equal(Seeds.Count / SchemaMaker.WrittenEvery, Seeds.Count(s => SchemaMaker.For(s).Writable));
    }

    [Theory]
    [InlineData("PRIMARY KEY")]
    [InlineData("FOREIGN KEY")]
    [InlineData("UNIQUE (")]
    [InlineData("CREATE UNIQUE INDEX")]
    [InlineData(" IS NOT NULL;")]
    [InlineData("CHECK (")]
    [InlineData("NOCHECK CONSTRAINT")]
    [InlineData(" DEFAULT ")]
    [InlineData(" AS (")]
    [InlineData(" PERSISTED")]
    [InlineData(" smalldatetime")]
    [InlineData(" numeric(")]
    [InlineData(" nchar(")]
    [InlineData(" binary(")]
    [InlineData(" smallmoney")]
    [InlineData("(1)")]
    public void Each_kind_of_constraint_and_type_is_made_in_some_schema(string text) =>
        Assert.Contains(Seeds, s => SchemaMaker.Make(s).Script.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void Haruspex_reads_every_column_with_the_type_the_schema_gives_it()
    {
        foreach (var seed in Seeds.Take(20))
        {
            var schema = SchemaMaker.Make(seed);
            foreach (var table in schema.Tables)
            {
                var inferred = Inference.Infer($"CREATE PROCEDURE qm.p AS SELECT * FROM {table.Name};", Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")), schema.Script, declared: false);
                var row = (IrRef)((IrArray)inferred.Object!.Results![0].Type).Items;
                foreach (var (column, field) in table.Columns.Zip(inferred.Ir!.Types[row.Name].Fields).Where(c => !c.First.Computed))
                {
                    Assert.Equal(column.Name, field.Name);
                    if (field.Type is IrScalar { Sql: { } sql })
                        Assert.Equal(column.Type, sql.Replace(" ", "", StringComparison.Ordinal));
                    Assert.True(column.Nullable || field.NullableBecause.Count == 0, $"seed {seed}, {table.Name}.{column.Name} may be null");
                }
            }
        }
    }

    public static TheoryData<int> Deployed => [.. Seeds.Take(8)];

    [Theory]
    [MemberData(nameof(Deployed))]
    public async Task The_server_takes_every_schema_and_every_row_made_for_it(int seed)
    {
        var schema = SchemaMaker.Make(seed);
        await server.NeedsAnyInAsync(schema.Script);
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in Deployer.Batches(schema.Script))
            await scratch.ExecuteAsync(batch, TestContext.Current.CancellationToken);
        foreach (var set in DataMaker.Sets(seed, schema))
        {
            var report = new BatchReport(seed);
            await Batch.LoadAsync(scratch, set, report, TestContext.Current.CancellationToken);
            Assert.True(report.RowsRefused.Count == 0, $"{string.Join("; ", report.RowsRefused.Keys)}\n{schema.Script}");
        }
    }

    [Fact]
    public async Task A_case_shrunk_to_no_tables_still_loads()
    {
        await using var scratch = await server.ScratchAsync();
        var none = DataMaker.Sets(1)[0] with { Rows = [], Schema = DatabaseSchema.Of([]) };

        Assert.Equal(0, await Batch.LoadAsync(scratch, none, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Some_rows_a_filtered_index_leaves_out_share_its_key()
    {
        var shared = from seed in Seeds
                     from set in DataMaker.Sets(seed, SchemaMaker.Make(seed))
                     from table in set.Schema.Tables
                     from key in table.Keys.Where(k => k.Filter is not null)
                     from same in set.Rows.Where(r => r.Table == table).GroupBy(r => string.Join('\n', key.Columns.Select(c => r[c])))
                     where same.Count() > 1
                     select (Row: same.First(), Key: key, Rows: same.ToList());

        Assert.NotEmpty(shared);
        Assert.All(shared, s => Assert.True(s.Rows.Count(r => r[s.Key.Filter!] != "NULL") <= 1));
    }

    [Fact]
    public async Task A_finding_shrinks_to_the_tables_columns_and_constraints_it_needs()
    {
        var schema = Seeds.Select(SchemaMaker.Make).First(s => s.Tables.Count > 2 && s.Tables[1].Rules.Count > 2);
        var (table, column) = (schema.Tables[1].Name, schema.Tables[1].Columns.First(c => !c.Computed).Name);
        var data = DataMaker.Sets(5, schema)[1];

        // Fails for as long as the table and the column are there, whatever else is.
        var (_, shrunk, _) = await Shrinker.ShrinkAsync(Node.Text($"SELECT s.{column} FROM {table} AS s;"), data,
            (_, d) => Task.FromResult(d.Schema.Tables.Any(t => t.Name == table && t.Columns.Any(c => c.Name == column))), budget: 5000);

        var left = Assert.Single(shrunk.Schema.Tables);
        Assert.Equal(column, Assert.Single(left.Columns).Name);
        Assert.Empty(left.Rules);
        Assert.Equal($"CREATE SCHEMA qm;\nGO\n\n{left.Script}", shrunk.Schema.Script);
    }

    [Fact]
    public async Task A_finding_over_the_written_schema_drops_the_tables_it_does_not_name()
    {
        var data = DataMaker.Sets(5)[1];

        var (_, shrunk, _) = await Shrinker.ShrinkAsync(Node.Text("SELECT s.name FROM qm.station AS s;"), data, (_, _) => Task.FromResult(true), budget: 5000);

        Assert.Equal("qm.station", Assert.Single(shrunk.Schema.Tables).Name);
        Assert.DoesNotContain("CREATE TABLE qm.instrument", shrunk.Schema.Script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE qm.station", shrunk.Schema.Script, StringComparison.Ordinal);
    }
}

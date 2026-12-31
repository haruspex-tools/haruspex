namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A schema a batch runs over: the one written by hand (<see cref="Schema"/>), or one made from a seed (<see cref="SchemaMaker"/>).</summary>
/// <param name="TableScript">The script that creates its tables.</param>
/// <param name="Tables">Every table, parents before the tables that refer to them, which is the order rows are inserted in.</param>
/// <param name="Writable">Whether procedures may write to it: the writes know the tables of the schema written by hand.</param>
internal sealed record DatabaseSchema(string TableScript, IReadOnlyList<Table> Tables, bool Writable)
{
    /// <summary>The procedures the generated ones call.</summary>
    public IReadOnlyList<Callee> Callees { get; init; } = [];

    /// <summary>The script that creates it, as the batch deploys it, haruspex reads it and a shrunk case repeats it.</summary>
    public string Script => TableScript + string.Concat(Callees.Select(c => c.Script));

    private const string CreateSchema = "CREATE SCHEMA qm;\nGO\n";

    /// <summary>A schema of <paramref name="tables"/>, whose script their own definitions give.</summary>
    public static DatabaseSchema Of(IReadOnlyList<Table> tables) =>
        new(CreateSchema + string.Concat(tables.Select(t => "\n" + t.Script)), tables, Writable: false);

    /// <summary>
    /// Every schema one table, constraint or column smaller, with the data that fits it: what the shrinker tries once the rows are
    /// as few as they get. A table <paramref name="body"/> names stays, and so does one another refers to and a column a constraint
    /// or a computed column reads. Whether the rest still compiles is the server's to say.
    /// </summary>
    public static IEnumerable<DataSet> Smaller(DataSet data, string body)
    {
        var schema = data.Schema;
        foreach (var callee in schema.Callees)
        {
            if (!body.Contains(callee.Name, StringComparison.Ordinal))
            {
                yield return data with { Schema = schema with { Callees = [.. schema.Callees.Where(c => c != callee)] } };
                continue;
            }

            foreach (var smaller in callee.Smaller())
                yield return data with { Schema = schema with { Callees = [.. schema.Callees.Select(c => c == callee ? smaller : c)] } };
        }

        // What a procedure still called names stays too.
        body += string.Concat(schema.Callees.Select(c => c.Script));
        foreach (var table in schema.Tables.Reverse())
        {
            if (body.Contains(table.Name, StringComparison.Ordinal) || schema.Tables.Any(t => t != table && t.ForeignKeys.Any(k => k.Parent == table.Name)))
                continue;
            var kept = schema.Tables.Where(t => t != table).ToList();
            yield return data with { Schema = schema.With(kept, table), Rows = [.. data.Rows.Where(r => r.Table != table)] };
        }

        // The hand-written script holds its constraints as text, so only its tables go.
        foreach (var table in schema.Tables.Where(t => t.IsMade))
        {
            foreach (var rule in table.Rules)
                yield return Replace(data, table, table.Without(rule));
            foreach (var column in table.Columns.Where(c => table.Columns.Count > 1 && !table.Reads(c)))
                yield return Replace(data, table, table with { Columns = [.. table.Columns.Where(c => c != column)] });
        }
    }

    private DatabaseSchema With(IReadOnlyList<Table> kept, Table gone) =>
        gone.IsMade ? Of(kept) with { Callees = Callees } : this with { Tables = kept, TableScript = string.Join("GO\n", Server.Deployer.Batches(TableScript).Where(b => !b.Contains($"CREATE TABLE {gone.Name}\n", StringComparison.Ordinal)).Select(b => b.TrimEnd('\n') + "\n")) };

    private static DataSet Replace(DataSet data, Table old, Table table) => data with
    {
        Schema = Of([.. data.Schema.Tables.Select(t => t == old ? table : t)]) with { Callees = data.Schema.Callees },
        Rows = [.. data.Rows.Select(r => r.Table == old ? new Row(table, [.. r.Values.Where(v => table.Columns.Any(c => c.Name == v.Column))]) : r)],
    };
}

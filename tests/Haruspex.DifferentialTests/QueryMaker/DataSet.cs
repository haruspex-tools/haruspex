namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A data set: its rows, parents before children, in the order they are inserted.</summary>
internal sealed record DataSet(string Name, DataKind Kind, IReadOnlyList<Row> Rows)
{
    /// <summary>The schema whose tables the rows are of.</summary>
    public DatabaseSchema Schema { get; init; } = QueryMaker.Schema.Whole;

    public string Script => string.Join("\n", Rows.Select(r => r.Insert));

    public DataSet Without(Row row) => this with { Rows = [.. Rows.Where(r => !ReferenceEquals(r, row))] };
}

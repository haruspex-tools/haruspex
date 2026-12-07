namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A row to insert: a value for each column a row gives, as SQL literals.</summary>
internal sealed record Row(Table Table, IReadOnlyList<(string Column, string Value)> Values)
{
    public string Insert =>
        $"INSERT INTO {Table.Name} ({string.Join(", ", Values.Select(v => v.Column))}) VALUES ({string.Join(", ", Values.Select(v => v.Value))});";

    public string this[string column] => Values.Single(v => v.Column == column).Value;
}

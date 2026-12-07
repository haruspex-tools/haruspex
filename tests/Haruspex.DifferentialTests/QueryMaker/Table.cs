namespace Haruspex.DifferentialTests.QueryMaker;

internal sealed record Table(string Name, IReadOnlyList<Column> Columns, IReadOnlyList<ForeignKey> ForeignKeys)
{
    public Column this[string name] => Columns.Single(c => c.Name == name);
}

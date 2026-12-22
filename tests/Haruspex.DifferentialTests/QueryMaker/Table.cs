using System.Text;
using System.Text.RegularExpressions;

namespace Haruspex.DifferentialTests.QueryMaker;

internal sealed record Table(string Name, IReadOnlyList<Column> Columns, IReadOnlyList<ForeignKey> ForeignKeys)
{
    public Column this[string name] => Columns.Single(c => c.Name == name);

    /// <summary>What at most one row has: a primary key, a UNIQUE constraint or a unique index.</summary>
    public IReadOnlyList<TableKey> Keys { get; init; } = [];

    /// <summary>The constraints and indexes of a table made from a seed; empty for one written by hand.</summary>
    public IReadOnlyList<TableRule> Rules { get; init; } = [];

    /// <summary>Whether it was made from a seed, so its columns hold their own definitions.</summary>
    public bool IsMade => Columns.Any(c => c.Definition.Length > 0);

    /// <summary>The batches that create a table made from a seed.</summary>
    public string Script
    {
        get
        {
            var lines = Columns.Select(c => $"    {c.Name} {c.Definition}").Concat(Rules.Where(r => r.Inside.Length > 0).Select(r => $"    CONSTRAINT {r.Name} {r.Inside}"));
            var text = new StringBuilder($"CREATE TABLE {Name}\n(\n{string.Join(",\n", lines)}\n);\nGO\n");
            foreach (var rule in Rules.Where(r => r.After.Length > 0))
                text.Append(rule.After).Append("\nGO\n");
            return text.ToString();
        }
    }

    /// <summary>The table without one of its constraints or indexes, and without the key it was.</summary>
    public Table Without(TableRule rule) => this with
    {
        Rules = [.. Rules.Where(r => r != rule)],
        Keys = [.. Keys.Where(k => k.Rule != rule.Name)],
        ForeignKeys = [.. ForeignKeys.Where(k => k.Rule != rule.Name)],
    };

    /// <summary>Whether a constraint, an index or a computed column reads the column.</summary>
    public bool Reads(Column column) =>
        Rules.Any(r => r.Columns.Contains(column.Name)) || Columns.Any(c => c.Computed && Regex.IsMatch(c.Definition, $@"\b{column.Name}\b"));
}

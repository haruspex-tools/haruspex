using System.Collections.Frozen;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Which columns a procedure returns are strings cut by characters out of a computed column. A computed column's collation
/// isn't followed, so haruspex claims such a column as long as the widest character of any collation makes it, though
/// the database's collation is declared (decision 0243). Every value fits the claim. The same goes for the column of names
/// that <c>UNPIVOT</c> makes, and for no other column of it.
/// </summary>
internal static class ComputedCuts
{
    private static readonly FrozenSet<string> Cutting = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "SUBSTRING", "STUFF", "UPPER", "LOWER");

    /// <summary>
    /// The names of those columns: a cut written in a select list, of a computed column or of one that a derived table or a
    /// CTE gives on by a name.
    /// </summary>
    /// <param name="schema">The script of the schema.</param>
    /// <param name="procedure">The procedure's <c>CREATE PROCEDURE</c>.</param>
    public static IReadOnlySet<string> Of(string schema, string procedure)
    {
        var tables = new ComputedColumns();
        Parse(schema).Accept(tables);
        var selected = new Selected();
        Parse(procedure).Accept(selected);

        // A column of a query has its expression's collation, so what reads one computed is read on by its new name.
        var computed = tables.Names;
        for (var before = -1; before != computed.Count;)
        {
            before = computed.Count;
            computed.UnionWith([.. selected.Columns.Where(c => c.Name is not null && Reads(c.Expression, computed)).Select(c => c.Name!)]);
        }

        // A name column is known by its source's alias too, as p.w, since another source's w may be any column.
        computed.UnionWith(selected.UnpivotedNames);
        for (var before = -1; before != computed.Count;)
        {
            before = computed.Count;
            computed.UnionWith([.. selected.GivenOn.Where(g => ReadsUnpivoted(g.Expression, computed)).Select(g => g.Name)]);
        }

        return selected.Columns.Where(c => c.Name is not null && Cuts(c.Expression, computed)).Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static TSqlFragment Parse(string script)
    {
        using var reader = new StringReader(script);
        return new TSql170Parser(initialQuotedIdentifiers: true).Parse(reader, out _);
    }

    private static bool Reads(TSqlFragment expression, HashSet<string> names)
    {
        var found = new Reading(names);
        expression.Accept(found);
        return found.Any;
    }

    private static bool ReadsUnpivoted(TSqlFragment expression, HashSet<string> names) =>
        Reads(expression, names.Where(n => n.Contains('.', StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static bool Cuts(TSqlFragment expression, HashSet<string> names)
    {
        var found = new Cut(names);
        expression.Accept(found);
        return found.Any;
    }

    private sealed class ComputedColumns : TSqlFragmentVisitor
    {
        public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(ColumnDefinition node)
        {
            if (node.ComputedColumnExpression is not null)
                Names.Add(node.ColumnIdentifier.Value);
        }
    }

    private sealed class Selected : TSqlFragmentVisitor
    {
        public List<(string? Name, ScalarExpression Expression)> Columns { get; } = [];

        /// <summary>The column of names of each <c>UNPIVOT</c>, as <c>alias.name</c>.</summary>
        public List<string> UnpivotedNames { get; } = [];

        private readonly List<(string Source, string Name, ScalarExpression Expression)> given = [];
        private readonly List<(string Source, string Alias)> aliases = [];

        /// <summary>What a derived table or CTE gives on by a name, as <c>alias.name</c>, with what it is.</summary>
        public IEnumerable<(string Name, ScalarExpression Expression)> GivenOn => given.SelectMany(g => aliases
            .Where(a => a.Source.Equals(g.Source, StringComparison.OrdinalIgnoreCase)).Select(a => a.Alias).Append(g.Source)
            .Select(source => ($"{source}.{g.Name}", g.Expression)));

        public override void Visit(SelectScalarExpression node) => Columns.Add((NameOf(node), node.Expression));

        public override void Visit(UnpivotedTableReference node) => UnpivotedNames.Add($"{node.Alias.Value}.{node.PivotColumn.Value}");

        public override void Visit(QueryDerivedTable node) => Gives(node.Alias.Value, node.QueryExpression);

        public override void Visit(CommonTableExpression node) => Gives(node.ExpressionName.Value, node.QueryExpression);

        public override void Visit(NamedTableReference node)
        {
            if (node.Alias is { } alias)
                aliases.Add((node.SchemaObject.BaseIdentifier.Value, alias.Value));
        }

        private void Gives(string source, QueryExpression query)
        {
            switch (query)
            {
                case QuerySpecification specification:
                    given.AddRange(specification.SelectElements.OfType<SelectScalarExpression>().Where(e => NameOf(e) is not null).Select(e => (source, NameOf(e)!, e.Expression)));
                    break;
                case QueryParenthesisExpression parenthesis:
                    Gives(source, parenthesis.QueryExpression);
                    break;
                case BinaryQueryExpression binary:
                    Gives(source, binary.FirstQueryExpression);
                    Gives(source, binary.SecondQueryExpression);
                    break;
            }
        }

        private static string? NameOf(SelectScalarExpression node) =>
            node.ColumnName?.Value ?? (node.Expression as ColumnReferenceExpression)?.MultiPartIdentifier?.Identifiers[^1].Value;
    }

    private sealed class Reading(HashSet<string> names) : TSqlFragmentVisitor
    {
        public bool Any { get; private set; }

        public override void Visit(ColumnReferenceExpression node) => Any |= node.MultiPartIdentifier is { Identifiers: [.., var last] identifiers }
            && (names.Contains(last.Value) || (identifiers.Count == 2 && names.Contains($"{identifiers[0].Value}.{last.Value}")));
    }

    private sealed class Cut(HashSet<string> names) : TSqlFragmentVisitor
    {
        public bool Any { get; private set; }

        public override void Visit(FunctionCall node) => Any |= Cutting.Contains(node.FunctionName.Value) && Reads(node, names);

        public override void Visit(LeftFunctionCall node) => Any |= Reads(node, names);

        public override void Visit(RightFunctionCall node) => Any |= Reads(node, names);
    }
}

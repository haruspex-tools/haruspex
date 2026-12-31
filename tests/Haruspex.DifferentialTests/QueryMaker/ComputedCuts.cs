using System.Collections.Frozen;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Which columns a procedure returns are strings cut by characters out of a computed column. A computed column's collation
/// isn't followed, so haruspex claims such a column as long as the widest character of any collation makes it, though
/// the database's collation is declared (decision 0243). Every value fits the claim.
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
        // The procedures of the schema too: what one computes, its caller reads on.
        Parse(schema).Accept(selected);
        Parse(procedure).Accept(selected);

        // A column of a query has its expression's collation, so what reads one computed is read on by its new name.
        var computed = tables.Names;
        for (var before = -1; before != computed.Count;)
        {
            before = computed.Count;
            computed.UnionWith([.. selected.Columns.Where(c => c.Name is not null && Reads(c.Expression, computed)).Select(c => c.Name!)]);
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

        // A string that a statement runs.
        public override void Visit(StringLiteral node)
        {
            if (node.Value.Contains("SELECT ", StringComparison.Ordinal))
                Parse(node.Value).Accept(this);
        }

        public override void Visit(SelectScalarExpression node) =>
            Columns.Add((node.ColumnName?.Value ?? (node.Expression as ColumnReferenceExpression)?.MultiPartIdentifier?.Identifiers[^1].Value, node.Expression));
    }

    private sealed class Reading(HashSet<string> names) : TSqlFragmentVisitor
    {
        public bool Any { get; private set; }

        public override void Visit(ColumnReferenceExpression node) => Any |= node.MultiPartIdentifier is { Identifiers: [.., var last] } && names.Contains(last.Value);
    }

    private sealed class Cut(HashSet<string> names) : TSqlFragmentVisitor
    {
        public bool Any { get; private set; }

        public override void Visit(FunctionCall node) => Any |= Cutting.Contains(node.FunctionName.Value) && Reads(node, names);

        public override void Visit(LeftFunctionCall node) => Any |= Reads(node, names);

        public override void Visit(RightFunctionCall node) => Any |= Reads(node, names);
    }
}

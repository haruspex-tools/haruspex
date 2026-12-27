using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A subquery in a <c>PRINT</c> (1046) or in an <c>OUTPUT</c> (10705), which SQL Server refuses as it parses the text, over a missing table too, whatever is in it (observed:
/// <c>What_the_server_refuses_as_it_parses_is_reported_in_the_text_s_order</c>).
/// </summary>
public static class MisplacedSubquery
{
    /// <summary>The first in <paramref name="definition"/>, reached or not, and where it starts; null where there is none.</summary>
    /// <param name="definition">A module's statements, or a query file's.</param>
    public static (ModuleRefusal Why, int Offset)? First(TSqlFragment definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var finder = new Finder();
        definition.Accept(finder);
        return finder.Found;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public (ModuleRefusal Why, int Offset)? Found { get; private set; }

        public override void Visit(PrintStatement node) => Add(node, "PRINT", 1046, "set a variable to it, and print the variable");

        public override void Visit(OutputClause node) => Add(node, "OUTPUT", 10705, "give the rows to a table variable with OUTPUT … INTO, and read that beside the subquery");

        public override void Visit(OutputIntoClause node) => Add(node, "OUTPUT", 10705, "give the rows to the table without it, and read that beside the subquery");

        private void Add(TSqlFragment holder, string shown, int error, string remedy)
        {
            var subqueries = new Subqueries();
            holder.Accept(subqueries);
            if (subqueries.First is { } first && (Found is not { } found || first < found.Offset))
                Found = (ModuleRefusal.Subquery(shown, error, remedy), first);
        }
    }

    private sealed class Subqueries : TSqlFragmentVisitor
    {
        public int? First { get; private set; }

        public override void ExplicitVisit(ScalarSubquery node) => First = Math.Min(First ?? int.MaxValue, node.StartOffset);
    }
}

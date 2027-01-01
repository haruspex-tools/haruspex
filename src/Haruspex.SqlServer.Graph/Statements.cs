using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>Lists the statements of a script or a body, those inside others included.</summary>
internal sealed class Statements : TSqlFragmentVisitor
{
    private readonly List<TSqlStatement> found = [];

    /// <summary>Every statement of a list, at any depth, but those in the body of a module that it defines.</summary>
    public static List<TSqlStatement> In(StatementList list)
    {
        if (new RunText(list, null, false).IsDefinition)
            return [list.Statements[0]];
        var finder = new Statements();
        list.Accept(finder);
        return finder.found;
    }

    public override void Visit(TSqlStatement node) => found.Add(node);
}

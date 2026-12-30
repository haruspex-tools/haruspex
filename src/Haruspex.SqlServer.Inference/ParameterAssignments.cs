using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds an assignment to one parameter, each variable as the binder resolves it: SET, SELECT @p =, an UPDATE's SET @p =, FETCH
/// INTO, or an OUTPUT argument.
/// </summary>
internal sealed class ParameterAssignments(LocalName parameter, Func<VariableReference, VariableResolution> resolve) : TSqlFragmentVisitor
{
    public bool Found { get; private set; }

    private void Check(VariableReference? variable) => Found |= variable is not null && resolve(variable).Name == parameter;

    public override void Visit(SetVariableStatement node) => Check(node.Variable);

    public override void Visit(SelectSetVariable node) => Check(node.Variable);

    public override void Visit(AssignmentSetClause node) => Check(node.Variable);

    public override void Visit(FetchCursorStatement node)
    {
        foreach (var variable in node.IntoVariables)
            Check(variable);
    }

    public override void Visit(ExecuteParameter node)
    {
        if (node.IsOutput)
            Check(node.ParameterValue as VariableReference);
    }
}

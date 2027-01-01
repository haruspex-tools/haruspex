using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>The parts of a declaration that a statement can turn off without dropping them: a table's foreign keys and checks, the link to its history, and a policy's predicates.</summary>
internal sealed class SwitchedParts : TSqlFragmentVisitor
{
    /// <summary>Finds them in a statement.</summary>
    /// <param name="statement">The statement.</param>
    public SwitchedParts(TSqlStatement statement)
    {
        statement.Accept(this);
    }

    /// <summary>The foreign keys, the checks and the edge constraints.</summary>
    public List<ConstraintDefinition> Constraints { get; } = [];

    /// <summary>What names the history.</summary>
    public List<SystemVersioningTableOption> Versioning { get; } = [];

    /// <summary>A security policy's predicates.</summary>
    public List<SecurityPredicateAction> Predicates { get; } = [];

    public override void Visit(ForeignKeyConstraintDefinition node) => Constraints.Add(node);

    public override void Visit(CheckConstraintDefinition node) => Constraints.Add(node);

    public override void Visit(GraphConnectionConstraintDefinition node) => Constraints.Add(node);

    public override void Visit(SystemVersioningTableOption node) => Versioning.Add(node);

    // ScriptDom's own visitor passes over them.
    public override void Visit(SecurityPolicyStatement node) => Predicates.AddRange(node.SecurityPredicateActions);
}

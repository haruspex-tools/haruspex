using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Two spellings in a body that may be one variable, or one temporary table: <c>@cafe</c> declared and <c>@café</c> set. The server's
/// collation decides, which nothing says, and <see cref="LocalName"/> takes them for two, so what the body does to one would be missed
/// for the other. Such a body is unknown (docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md). Observed:
/// <c>NameClaimObservationTests</c>.
/// </summary>
/// <param name="First">The spelling written first, or the caller's.</param>
/// <param name="Second">The other.</param>
/// <param name="At">Where the other is written.</param>
public sealed record SharedSpelling(string First, string Second, TSqlFragment At)
{
    /// <summary>Why nothing is claimed of the body, to go before a comma.</summary>
    public string Why => $"The body names {First} and {Second}, which {NameComparison.Server.Describe} may take for one, so what either holds isn't known";

    /// <summary>
    /// The first two spellings that may be one; null where there are none. Two that the body itself both declares, or both creates, are
    /// two: the server refuses a second of one name (134, 2714).
    /// </summary>
    /// <param name="parameters">The body's parameters.</param>
    /// <param name="statements">The body.</param>
    /// <param name="held">The temporary tables a caller made, which the body can name too.</param>
    public static SharedSpelling? In(IReadOnlyList<Parameter> parameters, StatementList statements, IEnumerable<LocalName> held)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(held);
        var found = new Collector();
        statements.Accept(found);
        var made = found.Made.Concat(parameters.Select(p => new LocalName(p.Name))).ToHashSet();
        List<(LocalName Name, TSqlFragment At)> names =
        [
            .. parameters.Select(p => (new LocalName(p.Name), (TSqlFragment)statements)),
            .. held.Select(h => (h, (TSqlFragment)statements)),
            .. found.Named.OrderBy(n => n.At.StartOffset),
        ];
        names = [.. names.DistinctBy(n => n.Name)];
        for (var i = 1; i < names.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (NameComparison.Server.May(names[j].Name.Text, names[i].Name.Text) && !(made.Contains(names[i].Name) && made.Contains(names[j].Name)))
                    return new SharedSpelling(names[j].Name.Text, names[i].Name.Text, names[i].At);
            }
        }

        return null;
    }

    /// <summary>Each variable and temporary table a body names, at any depth, and which of them it declares or creates.</summary>
    private sealed class Collector : TSqlFragmentVisitor
    {
        public List<(LocalName Name, TSqlFragment At)> Named { get; } = [];

        public HashSet<LocalName> Made { get; } = [];

        public override void Visit(DeclareVariableElement node) => Make(node.VariableName);

        public override void Visit(DeclareTableVariableBody node) => Make(node.VariableName);

        public override void Visit(CreateTableStatement node) => Create(node.SchemaObjectName);

        public override void Visit(SelectStatement node) => Create(node.Into);

        public override void Visit(VariableReference node) => Named.Add((new LocalName(node.Name), node));

        public override void Visit(SchemaObjectName node)
        {
            if (Temporary(node) is { } name)
                Named.Add((new LocalName(name.Value), name));
        }

        /// <summary>Only the value passed: the name before it is the callee's parameter.</summary>
        public override void ExplicitVisit(ExecuteParameter node) => node.ParameterValue?.Accept(this);

        private void Create(SchemaObjectName? table)
        {
            if (Temporary(table) is { } name)
                Make(name);
        }

        private void Make(Identifier? name)
        {
            if (name is null)
                return;
            Made.Add(new LocalName(name.Value));
            Named.Add((new LocalName(name.Value), name));
        }

        private static Identifier? Temporary(SchemaObjectName? name) => name?.BaseIdentifier is { Value: ['#', ..] } identifier ? identifier : null;
    }
}

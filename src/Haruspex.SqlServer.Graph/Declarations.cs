using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// Finds each <see cref="Declaration"/> of a source, at any depth: one under an <c>IF</c>, in a deployment script or in a module's body may run, so what it says is possible. What
/// a body adds stays once it has run, and whoever then uses the object sets it off. Every other statement of a script only does something once, and is no object's
/// (<see cref="ObjectGraph"/>).
/// </summary>
internal sealed class Declarations : TSqlFragmentVisitor
{
    private readonly KeptStatement from;
    private readonly bool inBody;
    private readonly List<Declaration> found = [];
    private readonly HashSet<ObjectName> reduced;
    private readonly ModelNames names;

    private Declarations(KeptStatement from, bool inBody, ModelNames names, HashSet<ObjectName> reduced)
    {
        this.from = from;
        this.inBody = inBody;
        this.names = names;
        this.reduced = reduced;
    }

    /// <summary>The declarations of a source, in the order read, and the tables that some statement of it takes a part away from.</summary>
    /// <param name="kept">The source.</param>
    /// <param name="bodies">The statements of each module's body, and where the module is.</param>
    /// <param name="names">What names mean in it.</param>
    public static (IReadOnlyList<Declaration> Found, IReadOnlySet<ObjectName> Reduced) In(KeptSource kept, IEnumerable<(StatementList Statements, SourceSpan Span)> bodies, ModelNames names)
    {
        var found = new List<Declaration>();
        var reduced = new HashSet<ObjectName>();
        foreach (var (statement, inBody) in kept.Statements.Select(s => (s, false)).Concat(bodies.Select(b => (new KeptStatement(b.Span, b.Statements, IsDeployed: false), true))))
        {
            var finder = new Declarations(statement, inBody, names, reduced);
            statement.Statements.Accept(finder);
            found.AddRange(finder.found);
        }

        return (found, reduced);
    }

    /// <summary>
    /// The object a statement's name is of; null for a temporary one and one of a linked server, which no such statement takes. A script runs as a user whose schema is taken for
    /// <c>dbo</c>, as the model takes it; a body's caller isn't known.
    /// </summary>
    private NameParts? Named(SchemaObjectName? name) =>
        name is { BaseIdentifier.Value: { Length: > 0 } one, ServerIdentifier: null } && !one.StartsWith('#')
            ? names.Here(new NameParts(null, Part(name.DatabaseIdentifier), Part(name.SchemaIdentifier), one)) is var here ? here with { Schema = here.Schema ?? (inBody ? null : "dbo") } : null
            : null;

    private static string? Part(Identifier? part) => part?.Value is { Length: > 0 } written ? written : null;

    public override void Visit(TSqlStatement node)
    {
        switch (node)
        {
            case CreateTableStatement table:
                Add(table, table.SchemaObjectName, "table");
                break;
            case AlterTableDropTableElementStatement drop:
                Reduce(drop.SchemaObjectName);
                break;
            case AlterTableStatement table:
                Add(table, table.SchemaObjectName);
                break;
            case IndexDefinition:
                // A part of the table's own definition.
                break;
            case IndexStatement index:
                Add(index, index.OnName);
                break;
            case CreateColumnStoreIndexStatement index:
                Add(index, index.OnName);
                break;
            case CreateSpatialIndexStatement index:
                Add(index, index.Object);
                break;
            case DropIndexStatement drop:
                foreach (var clause in drop.DropIndexClauses)
                    Reduce(clause switch { DropIndexClause { Object: var on } => on, BackwardsCompatibleDropIndexClause { Index: var on } => on, _ => null });
                break;
            case DropObjectsStatement drop:
                foreach (var one in drop.Objects)
                    Reduce(one);
                break;
            case CreateTypeTableStatement type:
                Add(type, type.Name, "type", isType: true);
                break;
            case SecurityPolicyStatement policy:
                Add(policy, policy.Name, policy is CreateSecurityPolicyStatement ? "security-policy" : null);
                break;
            case QueueStatement queue:
                Add(queue, queue.Name, queue is CreateQueueStatement ? "queue" : null);
                break;
            case CreateAggregateStatement aggregate:
                Add(aggregate, aggregate.Name, "aggregate");
                break;
            case CreateRuleStatement rule:
                Add(rule, rule.Name, "rule");
                break;
            case CreateDefaultStatement given:
                Add(given, given.Name, "default");
                break;
        }
    }

    private void Add(TSqlStatement statement, SchemaObjectName? name, string? kind = null, bool isType = false)
    {
        if (Named(name) is { } owner)
            found.Add(new Declaration(statement, from, owner, kind, isType, !inBody && !from.IsDeployed && ReferenceEquals(from.Statements.Statements[0], statement), inBody));
    }

    private void Reduce(SchemaObjectName? name)
    {
        if (Named(name) is not { } one)
            return;
        if (one.Schema is { } schema)
            reduced.Add(new ObjectName(schema, one.Name));

        // Without a schema, in a body, it may be each of the name.
        else
            reduced.UnionWith(names.ObjectNamed(one).Objects.Select(o => o.Name));
    }
}

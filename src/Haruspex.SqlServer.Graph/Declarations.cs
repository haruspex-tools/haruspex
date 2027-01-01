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
    private readonly bool isDynamic;
    private readonly List<Declaration> found = [];
    private readonly HashSet<ObjectName> reduced;
    private readonly ModelNames names;

    private Declarations(KeptStatement from, bool inBody, bool isDynamic, ModelNames names, HashSet<ObjectName> reduced)
    {
        this.from = from;
        this.inBody = inBody;
        this.isDynamic = isDynamic;
        this.names = names;
        this.reduced = reduced;
    }

    /// <summary>The declarations of a source, in the order read, and the tables that some statement of it takes a part away from.</summary>
    /// <param name="kept">The source.</param>
    /// <param name="bodies">The statements of each module's body, and where the module is.</param>
    /// <param name="ran">The SQL that scripts and bodies run from strings.</param>
    /// <param name="names">What names mean in it.</param>
    public static (IReadOnlyList<Declaration> Found, IReadOnlySet<ObjectName> Reduced) In(
        KeptSource kept, IEnumerable<(StatementList Statements, SourceSpan Span)> bodies, IEnumerable<RanText> ran, ModelNames names)
    {
        var found = new List<Declaration>();
        var reduced = new HashSet<ObjectName>();
        List<(KeptStatement Statement, bool InBody, bool IsDynamic)> each =
        [
            .. kept.Statements.Select(s => (s, false, false)),
            .. bodies.Select(b => (new KeptStatement(b.Span, b.Statements, IsDeployed: false), true, false)),

            // One of another database is no object's here, and a module's body is among the bodies.
            .. ran.Where(r => r.Text.Database is null && !r.Text.IsDefinition).Select(r => (new KeptStatement(r.Span, r.Text.Statements, r.IsDeployed), r.InBody, true)),
        ];
        foreach (var (statement, inBody, isDynamic) in each)
        {
            var finder = new Declarations(statement, inBody, isDynamic, names, reduced);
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
        name is not null && names.Written(name) is { Server: null } here && !here.Name.StartsWith('#')
            ? here with { Schema = here.Schema ?? (inBody ? null : "dbo") }
            : null;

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
            found.Add(new Declaration(statement, from, owner, kind, isType, !inBody && !isDynamic && !from.IsDeployed && ReferenceEquals(from.Statements.Statements[0], statement), inBody) { IsDynamic = isDynamic });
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

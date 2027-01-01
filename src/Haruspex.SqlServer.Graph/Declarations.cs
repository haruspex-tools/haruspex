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
    private readonly Undone undone;
    private readonly ModelNames names;

    private Declarations(KeptStatement from, bool inBody, bool isDynamic, ModelNames names, Undone undone)
    {
        this.from = from;
        this.inBody = inBody;
        this.isDynamic = isDynamic;
        this.names = names;
        this.undone = undone;
    }

    /// <summary>The declarations of a source, in the order read, and what its statements take away or turn off.</summary>
    /// <param name="kept">The source.</param>
    /// <param name="bodies">The statements of each module's body, and where the module is.</param>
    /// <param name="ran">The SQL that scripts and bodies run from strings.</param>
    /// <param name="names">What names mean in it.</param>
    public static (IReadOnlyList<Declaration> Found, Undone Undone) In(
        KeptSource kept, IEnumerable<(StatementList Statements, SourceSpan Span)> bodies, IEnumerable<RanText> ran, ModelNames names)
    {
        var found = new List<Declaration>();
        var undone = new Undone();
        List<(KeptStatement Statement, bool InBody, bool IsDynamic)> each =
        [
            .. kept.Statements.Select(s => (s, false, false)),
            .. bodies.Select(b => (new KeptStatement(b.Span, b.Statements, IsDeployed: false), true, false)),

            // One of another database is no object's here, and a module's body is among the bodies.
            .. ran.Where(r => r.Text.Database is null && !r.Text.IsDefinition).Select(r => (new KeptStatement(r.Span, r.Text.Statements, r.IsDeployed), r.InBody, true)),
        ];
        foreach (var (statement, inBody, isDynamic) in each)
        {
            var finder = new Declarations(statement, inBody, isDynamic, names, undone);
            statement.Statements.Accept(finder);
            found.AddRange(finder.found);
        }

        return (found, undone);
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
                Reduce(drop.SchemaObjectName, IsTable, node);
                break;
            case AlterTableStatement table:
                Add(table, table.SchemaObjectName);
                TurnOff(table);
                break;
            case IndexDefinition:
                // A part of the table's own definition.
                break;
            case IndexStatement index:
                Add(index, index.OnName);
                if (index is AlterIndexStatement { AlterIndexType: AlterIndexType.Disable } off)
                {
                    Reduce(index.OnName, o => o is View, node, orNamed: false);
                    undone.DisabledIndexes.AddRange(Meant(index.OnName, IsTable).Select(t => (t, off.All ? null : off.Name.Value)));
                }

                if (index is CreateIndexStatement { Clustered: not true } made)
                    undone.Nonclustered.AddRange(Meant(index.OnName, IsTable).Select(t => (t, made.Name.Value, made.Unique)));
                break;
            case CreateColumnStoreIndexStatement index:
                Add(index, index.OnName);
                break;
            case CreateSpatialIndexStatement index:
                Add(index, index.Object);
                break;
            case DropIndexStatement drop:
                foreach (var clause in drop.DropIndexClauses)
                    Reduce(clause switch { DropIndexClause { Object: var on } => on, BackwardsCompatibleDropIndexClause { Index: var on } => on, _ => null }, IsIndexed, node);
                break;
            case DropTriggerStatement { TriggerScope: not TriggerScope.Normal } drop:
                foreach (var one in drop.Objects)
                    DdlTrigger(drop.TriggerScope, one.BaseIdentifier.Value, isDrop: true, drop);
                break;
            case EnableDisableTriggerStatement { TriggerEnforcement: TriggerEnforcement.Disable, TriggerObject.TriggerScope: not TriggerScope.Normal and var scope } disable:
                foreach (var one in disable.All ? [null] : disable.TriggerNames.Select(n => (string?)n.BaseIdentifier.Value))
                    DdlTrigger(scope, one, isDrop: false, disable);
                break;
            case EnableDisableTriggerStatement { TriggerEnforcement: TriggerEnforcement.Disable }:
            case AlterSchemaStatement:
            case ExecuteStatement:
            case InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource }:
                Changes(node);
                break;
            case DropObjectsStatement drop:
                if (drop is DropTriggerStatement or DropSynonymStatement)
                    Changes(drop);
                foreach (var one in drop.Objects)
                    Reduce(one, o => IsOf(drop, o), node);
                break;
            case CreateTypeTableStatement type:
                Add(type, type.Name, "type", isType: true);
                break;
            case SecurityPolicyStatement policy:
                Add(policy, policy.Name, policy is CreateSecurityPolicyStatement ? "security-policy" : null);
                if (policy.SecurityPolicyOptions.Any(o => o is { OptionKind: SecurityPolicyOptionKind.State, OptionState: OptionState.Off }))
                    undone.OffPolicies.UnionWith(Meant(policy.Name, IsPolicy));
                if (policy.SecurityPredicateActions.Any(a => a.ActionType != SecurityPredicateActionType.Create))
                    Reduce(policy.Name, IsPolicy, node);
                break;
            case QueueStatement queue:
                Add(queue, queue.Name, queue is CreateQueueStatement ? "queue" : null);
                if (queue.QueueOptions.Any(o => IsOff(o) || (queue is AlterQueueStatement && o.OptionKind is QueueOptionKind.ActivationProcedureName or QueueOptionKind.ActivationDrop)))
                    Reduce(queue.Name, IsQueue, node);
                break;
            case DropQueueStatement drop:
                Reduce(drop.Name, IsQueue, node);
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

    /// <summary>Notes that a statement takes a part of an object away.</summary>
    private void Reduce(SchemaObjectName? name, Func<SchemaObject, bool> isOfKind, TSqlStatement by, bool orNamed = true)
    {
        foreach (var one in Meant(name, isOfKind, orNamed))
        {
            if (!undone.Reduced.TryGetValue(one, out var each))
                undone.Reduced.Add(one, each = []);
            each.Add((from.Span.At(by.StartLine, by.StartColumn), IsOfFolder));
        }
    }

    /// <summary>Whether what is read is in a script of a folder itself, which runs in the order it is written.</summary>
    private bool IsOfFolder => !inBody && !from.IsDeployed;

    /// <summary>The objects of a statement's kind that its name may be of. Without a schema, in a body, it may be each of the name. With <paramref name="orNamed"/>, so is one the project doesn't have.</summary>
    private IEnumerable<ObjectName> Meant(SchemaObjectName? name, Func<SchemaObject, bool> isOfKind, bool orNamed = true)
    {
        if (Named(name) is not { } one)
            return [];
        var meant = names.ObjectNamed(one).Objects.Where(isOfKind).Select(o => o.Name);
        return orNamed && one.Schema is { } schema ? meant.Append(new ObjectName(schema, one.Name)) : meant;
    }

    private static bool IsTable(SchemaObject one) => one is Table;

    private static bool IsIndexed(SchemaObject one) => one is Table or View;

    private static bool IsPolicy(SchemaObject one) => one is OtherObject { Kind: OtherObjectKind.SecurityPolicy };

    private static bool IsQueue(SchemaObject one) => one is OtherObject { Kind: OtherObjectKind.Queue };

    /// <summary>Whether a drop is of an object's kind, of the kinds that a declaration says more of than a module does.</summary>
    private static bool IsOf(DropObjectsStatement drop, SchemaObject one) => drop switch
    {
        DropTableStatement => IsTable(one),
        DropViewStatement => one is View,
        DropSecurityPolicyStatement => IsPolicy(one),
        DropAggregateStatement or DropRuleStatement or DropDefaultStatement => one is OtherObject,
        _ => false,
    };

    /// <summary>What a change of a table turns off: its triggers, its constraints or its history.</summary>
    private void TurnOff(AlterTableStatement table)
    {
        switch (table)
        {
            case AlterTableTriggerModificationStatement { TriggerEnforcement: TriggerEnforcement.Disable }:
                Changes(table);
                break;
            case AlterTableConstraintModificationStatement { ConstraintEnforcement: ConstraintEnforcement.NoCheck } off:
                undone.Unchecked.AddRange(Meant(off.SchemaObjectName, IsTable).SelectMany(t => off.All ? [(t, null)] : off.ConstraintNames.Select(n => (t, (string?)n.Value))));
                break;
            case AlterTableSetStatement set when set.Options.Any(o => o is SystemVersioningTableOption { OptionState: OptionState.Off }):
                undone.Unversioned.UnionWith(Meant(set.SchemaObjectName, IsTable));
                break;
        }
    }

    private static bool IsOff(QueueOption option) => option is QueueStateOption { OptionKind: QueueOptionKind.Status or QueueOptionKind.ActivationStatus, OptionState: OptionState.Off };

    private void Changes(TSqlStatement statement) => undone.Statements[from.Span.At(statement.StartLine, statement.StartColumn)] = statement;

    private void DdlTrigger(TriggerScope scope, string? name, bool isDrop, TSqlStatement statement) =>
        undone.DdlTriggers.Add((scope == TriggerScope.AllServer, name, isDrop, from.Span.At(statement.StartLine, statement.StartColumn), IsOfFolder));
}

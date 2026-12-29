using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Which tables, views and functions may read a row other than as it is committed now: with <c>NOLOCK</c> or <c>READUNCOMMITTED</c>, or under
/// <c>FOR SYSTEM_TIME</c>, itself or in anything it names. The config file's <c>assume.scansFindEachKeyOnce</c> says nothing of such a read
/// (<c>docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md</c>), so a claim comes back only over what is shown here to make none.
/// </summary>
/// <remarks>
/// An over-approximation by name, as <see cref="MaskedReaders"/> is: a definition may make one when its text does, when it names, anywhere and in any part of a name,
/// another that may, or when anything it reads isn't proven to be here (<see cref="DefinitionReads"/>), found until nothing more is added. A name that matches when the object is another only
/// keeps a claim away. A system view and a full-text search are read in ways not known here, so each counts as one. A table reads what its computed columns' expressions
/// do. A security policy adds its predicate, an inline function, to every read of its table. The model doesn't name the predicate, so a table with a policy counts as one, and so does what reads it.
/// </remarks>
/// <param name="model">The model.</param>
internal sealed class UncommittedReaders(DatabaseModel model)
{
    private readonly Lazy<(HashSet<ObjectName> Objects, NameMap<bool> Names)> found = new(() => Find(model));
    private readonly Dictionary<TSqlFragment, bool> texts = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether <paramref name="named"/>, a table, a view or a function, may make such a read. One that isn't the model's own, as another database's isn't, may unless it is a table that computes nothing.</summary>
    public bool May(SchemaObject named) => named switch
    {
        Table table when !ReferenceEquals(model.FindTable(table.Name), table) => ReadsMore(table),
        View when !ReferenceEquals(model.FindReadable(named.Name), named) => true,
        Function when !ReferenceEquals(model.FindFunction(named.Name), named) => true,
        _ => found.Value.Objects.Contains(named.Name),
    };

    /// <summary>Whether <paramref name="text"/>, a part of a statement, makes such a read or names what may. What it names and the model doesn't have isn't asked.</summary>
    public bool May(TSqlFragment text)
    {
        if (!texts.TryGetValue(text, out var may))
        {
            var reads = new Reads(model);
            text.Accept(reads);
            texts[text] = may = reads.IsOne || reads.Names.Any(n => found.Value.Names.MayBe(n).Any());
        }

        return may;
    }

    private static (HashSet<ObjectName>, NameMap<bool>) Find(DatabaseModel model)
    {
        var objects = new HashSet<ObjectName>();
        var named = new NameMap<bool>(model.Names);

        // Through a synonym a function of another database is read, whose body isn't asked.
        foreach (var synonym in model.Synonyms.Where(s => DefinitionReads.Unproven(s, model) || IsForeignFunction(s, model)))
            named.TryAdd(synonym.Name.Name, true);

        // A body that reads a table of another database names it, or a synonym there, and what that table reads isn't asked elsewhere.
        foreach (var other in model.Databases.Values)
        {
            foreach (var read in other.Tables.Where(ReadsMore).Concat<SchemaObject>(other.Synonyms.Where(s => !IsForOwnRows(s, other))))
                named.TryAdd(read.Name.Name, true);
        }

        var bodies = model.Functions.Cast<SchemaObject>().Concat(model.Views).Concat(model.Tables)
            .Select(o => (Object: o, Names: NamesIn(o, model)))
            .ToList();
        bool changed;
        do
        {
            changed = false;
            foreach (var (definition, names) in bodies.Where(b => !objects.Contains(b.Object.Name)))
            {
                if (names is not null && !names.SelectMany(named.MayBe).Any())
                    continue;
                objects.Add(definition.Name);
                named.TryAdd(definition.Name.Name, true);
                changed = true;
            }

            foreach (var synonym in model.Synonyms.Where(s => !named.Contains(s.Name.Name) && named.MayBe(s.For.Name).Any()))
                changed |= named.TryAdd(synonym.Name.Name, true);
        }
        while (changed);

        return (objects, named);
    }

    /// <summary>Whether a read of <paramref name="table"/>, one of another database, may read more than its rows: by a security policy or a computed column.</summary>
    private static bool ReadsMore(Table table) => table.SecurityPolicy is not null || table.Columns.Any(c => c.IsComputed);

    /// <summary>Whether <paramref name="synonym"/> surely stands for a table of its own database, <paramref name="other"/>, that reads nothing but its rows.</summary>
    private static bool IsForOwnRows(Synonym synonym, DatabaseModel other) =>
        synonym.For is { Server: null, Database: null, Schema: { } schema, Name: var name } && other.FindTable(new ObjectName(schema, name)) is { } table && !ReadsMore(table);

    private static bool IsForeignFunction(Synonym synonym, DatabaseModel model) =>
        synonym.For is { Database: { } database, Schema: { } schema, Name: var name }
        && model.Databases.GetValueOrDefault(database)?.FindFunction(new ObjectName(schema, name)) is not null;

    /// <summary>The names a definition may read; null where it makes such a read itself, reads what isn't proven to be here, or isn't known.</summary>
    private static HashSet<string>? NamesIn(SchemaObject definition, DatabaseModel model)
    {
        if (DefinitionOf(definition) is not { } fragments)
            return null;
        var reads = new Reads(model);
        foreach (var fragment in fragments)
        {
            fragment.Accept(reads);
            var (objects, unproven) = DefinitionReads.Of(fragment, model, definition.Name.Schema);
            if (reads.IsOne || unproven is not null)
                return null;
            reads.Names.UnionWith(objects.Select(o => o.Name));
        }

        return reads.Names;
    }

    /// <summary>What an object runs; null where the source doesn't say. A CLR scalar function's code reads on a connection of its own, outside the query.</summary>
    private static IReadOnlyList<TSqlFragment>? DefinitionOf(SchemaObject definition) => definition switch
    {
        Function { Redefinition: not null } or View { Redefinition: not null } or Table { SecurityPolicy: not null } => null,
        ScalarFunction { Body: SqlBody body } => [body.Statements],
        ScalarFunction { Body: ClrBody or NoBody } => [],
        TableFunction { Body: SqlBody body } => [body.Statements],
        InlineFunction inline => [inline.Query],
        View { Query: { } query } => [query],
        Table table => [.. table.Columns.Select(c => c.ComputedExpression).OfType<TSqlFragment>()],
        _ => null,
    };

    /// <summary>What a text reads by itself, and every name in it.</summary>
    private sealed class Reads(DatabaseModel model) : TSqlFragmentVisitor
    {
        public bool IsOne { get; private set; }

        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        public override void Visit(Identifier node) => Names.Add(node.Value);

        public override void Visit(TableHint node) => IsOne |= node.HintKind is TableHintKind.NoLock or TableHintKind.ReadUncommitted;

        public override void Visit(NamedTableReference node) => IsOne |= node.TemporalClause is not null || SystemViews.MayBeNamedBy(node, model);

        public override void Visit(SchemaObjectFunctionTableReference node) => IsOne |= SystemViews.MayBeNamedBy(node, model);

        public override void Visit(FullTextTableReference node) => IsOne = true;
    }
}

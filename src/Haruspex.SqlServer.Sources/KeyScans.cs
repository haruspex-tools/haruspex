using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What the sources hold that may have SQL Server scan a table for one of its keys: columnstore indexes, indexed views and security policies,
/// wherever a statement makes one (<see cref="WeakeningStatements"/>), or a package lists it. Settled onto the tables once everything is read
/// (<see cref="Settle"/>), since an index, its view and the tables of the view may each be in a file of their own.
/// </summary>
/// <remarks>
/// An index a script disables or drops still counts: the scripts don't say which statement runs last, and counting it only drops a claim.
/// A package says whether an index is disabled, so a disabled one of a package isn't recorded.
/// </remarks>
internal sealed class KeyScans
{
    private readonly List<WrittenIndex> indexes = [];
    private readonly List<ViewText> views = [];
    private readonly List<(WrittenName On, ObjectName Policy)> policies = [];

    /// <summary>What a package lists of a table it doesn't say, which may be any: the first index that would have one scanned, and the first policy.</summary>
    private KeyScanCause? unplacedIndex;
    private ObjectName? unplacedPolicy;

    /// <summary>Records what <paramref name="statement"/> makes, if it is one of these.</summary>
    /// <param name="statement">A statement at any depth of a script.</param>
    /// <param name="file">Its file.</param>
    public void Read(TSqlStatement statement, string file)
    {
        var span = SyntaxReader.Span(file, statement);
        switch (statement)
        {
            case CreateIndexStatement index:
                Add(index.OnName, index.Name.Value, index.Clustered == true, isColumnstore: false, index.Unique, span.At(index));
                break;
            case CreateColumnStoreIndexStatement columnstore:
                Add(columnstore.OnName, columnstore.Name.Value, columnstore.Clustered == true, isColumnstore: true, isUnique: false, span.At(columnstore));
                break;
            case CreateTableStatement { Definition: { } definition } table:
                Add(table.SchemaObjectName, definition, span);
                break;
            case AlterTableAddTableElementStatement add:
                Add(add.SchemaObjectName, add.Definition, span);
                break;
            case ViewStatementBody view:
                var names = new NamedTables();
                view.SelectStatement?.Accept(names);
                views.Add(new ViewText(new WrittenName(view.SchemaObjectName), [.. names.Found]));
                break;
            case SecurityPolicyStatement policy:
                var name = SyntaxReader.Name(policy.Name);
                policies.AddRange(policy.SecurityPredicateActions.Select(a => (new WrittenName(a.TargetObjectName), name)));
                break;
        }
    }

    /// <summary>Records an index a package lists of a table or a view.</summary>
    /// <param name="on">The table or view; null where the package doesn't say, so that it may be any.</param>
    /// <param name="name">The index's name.</param>
    /// <param name="isClustered">Whether it is clustered.</param>
    /// <param name="isColumnstore">Whether it is a columnstore index.</param>
    /// <param name="isUnique">Whether it is unique.</param>
    /// <param name="at">Where it is listed.</param>
    public void AddIndex(ObjectName? on, string name, bool isClustered, bool isColumnstore, bool isUnique, SourceLocation at)
    {
        if (on is { } of)
            indexes.Add(new WrittenIndex(new WrittenName(of), name, isClustered, isColumnstore, isUnique, at));
        else if (isColumnstore)
            unplacedIndex ??= new KeyScanCause(KeyScanKind.Columnstore, name);
        else if (isClustered && isUnique)
            unplacedIndex ??= new KeyScanCause(KeyScanKind.UnreadIndexedView, name);
    }

    /// <summary>Records a table that a package's security policy filters.</summary>
    /// <param name="on">The table; null where the package doesn't say, so that it may be any.</param>
    /// <param name="policy">The policy.</param>
    public void AddPolicy(ObjectName? on, ObjectName policy)
    {
        if (on is { } of)
            policies.Add((new WrittenName(of), policy));
        else
            unplacedPolicy ??= policy;
    }

    /// <summary>What gives each table its cause, its policy and which of its keys is clustered, from everything read.</summary>
    /// <remarks>
    /// A name written may be a table's that is spelt otherwise, where the database's collation takes the two for one, or isn't known to tell them apart (<see cref="ObjectsMeant"/>).
    /// Every table it may be loses the claim. That the name is a table's, and so not that of a view the source doesn't define, is taken only from one that <c>Is</c> says it is.
    /// </remarks>
    /// <param name="meant">Which objects a written name may be.</param>
    /// <param name="tables">The tables the source defines.</param>
    /// <param name="otherTables">Tables that scripts make or change, which may have no definition.</param>
    /// <param name="definedViews">The views the source defines, with or without their text.</param>
    public Func<Table, Table> Settle(ObjectsMeant meant, IReadOnlyCollection<ObjectName> tables, IReadOnlyCollection<ObjectName> otherTables, IReadOnlyCollection<ObjectName> definedViews)
    {
        Func<string, IEnumerable<ObjectName>> ByName(IReadOnlyCollection<ObjectName> names) => meant.ByName(names, n => n);
        IEnumerable<ObjectName> Named(Func<string, IEnumerable<ObjectName>> names, WrittenName written) => names(written.Name.Name).Where(n => written.MayBe(n, meant));
        bool Names(Func<string, IEnumerable<ObjectName>> names, WrittenName written) => Named(names, written).Any(n => written.Is(n, meant));

        var (known, changed, defined) = (ByName(tables), ByName(otherTables), ByName(definedViews));
        var (causes, clusteredCauses) = (new Dictionary<ObjectName, KeyScanCause>(), new Dictionary<ObjectName, KeyScanCause>());
        var viewsNamed = meant.ByName(views, v => v.Name.Name);
        var everywhere = unplacedIndex;
        foreach (var index in indexes)
        {
            var reading = (DeploymentScripts.IsUnnamed(index.On.Name) ? views : viewsNamed(index.On.Name.Name)).Where(v => index.On.MayBe(v.Name, meant)).ToList();
            var isRead = reading.Any(v => index.On.Is(v.Name.Name, meant));
            foreach (var view in reading)
            {
                var cause = new KeyScanCause(KeyScanKind.IndexedView, view.Name.Name.ToString());
                foreach (var table in view.Tables.SelectMany(read => Named(known, read)))
                {
                    causes.TryAdd(table, cause);

                    // The server may scan a view of a join in place of both tables, whatever key each is looked up by (observed:
                    // An_indexed_view_of_a_join_has_both_tables_scanned_for_their_clustered_keys). It refuses an index on a view that joins a table to itself (observed: What_an_indexed_view_may_read), so two names are two tables.
                    if (view.Tables.Count > 1)
                        clusteredCauses.TryAdd(table, cause);
                }
            }

            if (index.IsColumnstore)
            {
                foreach (var table in Named(known, index.On))
                    causes[table] = new KeyScanCause(KeyScanKind.Columnstore, index.Name);
            }

            // A view without its text, or an object the source doesn't define that is given what makes a view an indexed one: which tables it reads can't be told. One in
            // another database reads that database's tables.
            var isTextless = !isRead && Named(defined, index.On).Any();
            var mayBeAView = index is { IsClustered: true, IsUnique: true, IsColumnstore: false, On.IsElsewhere: false }
                && !isRead && !Names(known, index.On) && !Names(changed, index.On);
            if (isTextless || mayBeAView)
                everywhere ??= new KeyScanCause(KeyScanKind.UnreadIndexedView, index.On.Name.ToString());
        }

        var clustered = indexes.Where(i => i.IsClustered).SelectMany(i => Named(known, i.On).Select(table => (Table: table, i.At))).ToLookup(i => i.Table, i => i.At);
        var filtered = policies.SelectMany(p => Named(known, p.On).Select(table => (Table: table, p.Policy))).ToLookup(p => p.Table, p => p.Policy);
        return table => table with
        {
            KeyScan = causes.GetValueOrDefault(table.Name) ?? everywhere,
            ClusteredKeyScan = clusteredCauses.GetValueOrDefault(table.Name) ?? everywhere,
            SecurityPolicy = filtered[table.Name].Select(p => (ObjectName?)p).FirstOrDefault() ?? unplacedPolicy,

            // Of two clustered indexes only one can stand, and a primary key that says neither is made nonclustered beside another, so a key counts as clustered only where it is the
            // one clustered index written (observed: A_primary_key_that_says_neither_is_clustered_unless_the_table_has_another_clustered_index).
            UniqueKeys = [.. table.UniqueKeys.Select(k => k.IsClustered && clustered[table.Name].Any(at => at != k.At) ? k with { IsClustered = false } : k)],
        };
    }

    private void Add(SchemaObjectName on, TableDefinition definition, SourceSpan span)
    {
        foreach (var key in definition.TableConstraints.Concat(definition.ColumnDefinitions.SelectMany(c => c.Constraints)).OfType<UniqueConstraintDefinition>())
        {
            if (SyntaxReader.IsWrittenClustered(key) == true)
                Add(on, key.ConstraintIdentifier?.Value ?? "", isClustered: true, isColumnstore: false, isUnique: true, span.At(key));
        }

        foreach (var index in definition.Indexes.Concat(definition.ColumnDefinitions.Select(c => c.Index).OfType<IndexDefinition>()))
        {
            var kind = index.IndexType?.IndexTypeKind;
            Add(
                on,
                index.Name?.Value ?? "",
                kind is IndexTypeKind.Clustered or IndexTypeKind.ClusteredColumnStore,
                kind is IndexTypeKind.ClusteredColumnStore or IndexTypeKind.NonClusteredColumnStore,
                index.Unique,
                span.At(index));
        }
    }

    private void Add(SchemaObjectName on, string name, bool isClustered, bool isColumnstore, bool isUnique, SourceLocation at)
    {
        // A temporary table's rows are the session's own.
        if (!on.BaseIdentifier.Value.StartsWith('#'))
            indexes.Add(new WrittenIndex(new WrittenName(on), name, isClustered, isColumnstore, isUnique, at));
    }

    /// <summary>
    /// An object's name as a statement writes it. Without a schema it may be one of that name in any, and one written through a SQLCMD variable nothing sets
    /// may be any object. A database's part is left out of the comparison, since it may be this one's.
    /// </summary>
    private sealed record WrittenName(ObjectName Name, bool IsQualified, bool IsElsewhere)
    {
        public WrittenName(SchemaObjectName name)
            : this(new ObjectName(SyntaxReader.Name(name).Schema, name.BaseIdentifier.Value), name.SchemaIdentifier is not null, name.DatabaseIdentifier is not null)
        {
        }

        public WrittenName(ObjectName name)
            : this(name, true, false)
        {
        }

        public bool MayBe(ObjectName other, ObjectsMeant meant) => DeploymentScripts.IsUnnamed(Name) || meant.May(Name, IsQualified, other);

        public bool MayBe(WrittenName other, ObjectsMeant meant) => MayBe(other.Name, meant) || (!other.IsQualified && other.MayBe(Name, meant));

        /// <summary>
        /// Whether the name is taken for <paramref name="other"/>'s, or for that of an object of its name in another schema where this one is written without any. Two that differ
        /// only in case are taken for one unless the collation is known to tell them apart (<see cref="Sources.WrittenName.Is"/>).
        /// </summary>
        public bool Is(ObjectName other, ObjectsMeant meant) => DeploymentScripts.IsUnnamed(Name)
            || (Sources.WrittenName.Is(Name.Name, other.Name, meant.Names) && (!IsQualified || Sources.WrittenName.Is(Name.Schema, other.Schema, meant.Names)));
    }

    private sealed record WrittenIndex(WrittenName On, string Name, bool IsClustered, bool IsColumnstore, bool IsUnique, SourceLocation At);

    /// <summary>A view's text, and each object it names where a table may be. The server refuses an index on a view that reads another view, a synonym or a function's rows
    /// (observed: What_an_indexed_view_may_read), so the tables it names are all it reads.</summary>
    private sealed record ViewText(WrittenName Name, EquatableArray<WrittenName> Tables);

    private sealed class NamedTables : TSqlFragmentVisitor
    {
        public List<WrittenName> Found { get; } = [];

        public override void Visit(NamedTableReference node) => Found.Add(new WrittenName(node.SchemaObject));
    }
}

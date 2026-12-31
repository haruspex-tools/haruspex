using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Which of a script's statements that create a table, type, sequence, view or function surely run and leave what they
/// create, by what stands around them; what they say themselves is asked elsewhere (<c>SurelyCreatedTable</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>The batch</b> (observed: <c>RefusedScriptObservationTests</c>). A statement that fails before a <c>CREATE TABLE</c> ends its batch, and one
/// that doesn't bind, before or after it, stops the whole batch from running: a <c>SELECT</c> of a missing column, a variable never declared,
/// a second table whose computed column names none. So any other statement is a doubt, but for a <c>SET</c> of a session's setting, a
/// <c>PRINT</c> of a literal, another definition that is sure itself and, after it, an index or key, whose own failure leaves the table
/// there where nothing it says by itself is wrong.
/// </para>
/// <para>
/// <b>The script.</b> A transaction may be rolled back and <c>SET NOEXEC</c> stops what follows it, so either anywhere in the script is a doubt
/// of everything in it. One under a condition, and never turned off, stops the script's own modules with its tables (<see cref="IsGuarded"/>). A schema it creates further on isn't there yet, and what it renames, moves or drops is there no more. A change of user, and a <c>USE</c> that parts its definitions
/// between databases, are doubts of all of them too.
/// </para>
/// </remarks>
internal sealed class ScriptCreations
{
    /// <summary>The settings that change no more than how a definition is read, or what a client is told.</summary>
    private const SetOptions Harmless = SetOptions.AnsiNulls | SetOptions.QuotedIdentifier | SetOptions.AnsiPadding | SetOptions.AnsiWarnings | SetOptions.AnsiNullDfltOn
        | SetOptions.AnsiNullDfltOff | SetOptions.AnsiDefaults | SetOptions.ArithAbort | SetOptions.ConcatNullYieldsNull | SetOptions.NumericRoundAbort | SetOptions.NoCount | SetOptions.XactAbort;

    /// <summary>The most columns a key had before SQL Server 2016, half of what it may have since (1904).</summary>
    private const int MostKeyColumns = 16;

    private static readonly string?[] SystemDatabases = ["master", "model", "msdb", "tempdb"];

    private readonly List<string> schemas = [];
    private readonly List<string> dropped = [];
    private readonly Dictionary<TSqlStatement, string> doubts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<TSqlStatement, TSqlStatement> shared = new(ReferenceEqualityComparer.Instance);

    /// <summary>Reads what stands around each definition of <paramref name="script"/>.</summary>
    /// <param name="script">The script.</param>
    public ScriptCreations(TSqlScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var outside = script.Batches.SelectMany(b => b.Statements).Where(s => s is not (ProcedureStatementBodyBase or TriggerStatementBody or ViewStatementBody)).ToList();
        var stops = new Stops(outside);
        foreach (var statement in outside)
            statement.Accept(stops);

        // Turned off again, a guard that held skips what stands between, and what follows is created without it.
        var guards = stops.NoExec.Except(outside).ToList();
        var stopped = stops.Found ?? IsSpreadOverDatabases(script, stops.Uses) ?? (guards.Count < stops.NoExec.Count || (guards.Count > 0 && stops.StartsAgain) ? "a SET NOEXEC of its script" : null);
        IsGuarded = guards.Count > 0;
        // Where the last statement that creates or alters each name is: a drop with none after it takes the name away.
        var last = new Dictionary<ObjectName, int>();
        foreach (var statement in script.Batches.SelectMany(b => b.Statements))
        {
            if ((Created(statement) ?? Stops.NameOf(statement)) is { } made)
                last[SyntaxReader.Name(made)] = statement.StartOffset;
        }

        TakenAway =
        [
            .. stops.Renamed,
            .. stops.Dropped.Where(d => !last.TryGetValue(d.Name, out var at) || at <= d.At).Select(d => d.Name.Name),
        ];

        OtherNames = stops.Named;
        ReadSchemas(script, stopped is null);
        var later = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in script.Batches.Reverse())
        {
            var made = batch.Statements.Where(s => Created(s) is not null).ToList();
            if (made.Count > 1)
            {
                foreach (var statement in made)
                    shared[statement] = batch.Statements[0];
            }

            var stopping = new Beside(batch, static (s, isAfter) => !IsHarmless(s, isAfter));
            for (var place = batch.Statements.Count - 1; place >= 0; place--)
            {
                var statement = batch.Statements[place];
                if ((Created(statement) ?? Stops.NameOf(statement)) is { } name && Doubt(place, stopping, name, stopped, later) is { } doubt)
                    doubts[statement] = doubt;
                else if (statement is AlterViewStatement or AlterFunctionStatement)
                    doubts[statement] = "an ALTER of its script, which leaves the one before it if it fails";
                later.UnionWith(SchemaCreations.Of(statement));
            }
        }
    }

    /// <summary>Whether a <c>SET NOEXEC ON</c> under a condition may stop the script for good (<see cref="SchemaObject.IsGuarded"/>).</summary>
    public bool IsGuarded { get; }

    /// <summary>
    /// The names of the objects the script renames, moves to another schema or drops and doesn't create after, or a part of which it renames,
    /// without their schemas, which such a statement may leave out; empty for one it doesn't write as a literal, so may be any.
    /// </summary>
    public IReadOnlyList<string> TakenAway { get; }

    /// <summary>
    /// The names the script gives what the model doesn't hold: a default, a rule, a queue, a table <c>SELECT … INTO</c> makes, and what it creates
    /// under a condition or in dynamic SQL written as a literal, which may be there or not.
    /// </summary>
    public IReadOnlyList<ObjectName> OtherNames { get; }

    /// <summary>The schemas the script surely leaves, in its order (<see cref="SchemaCreations"/>).</summary>
    public IReadOnlyList<string> Schemas => schemas;

    /// <summary>The schemas the script drops, under a condition or not, and doesn't create after.</summary>
    public IReadOnlyList<string> DroppedSchemas => dropped;

    /// <summary>Reads the schemas each batch creates and drops. One is surely created only alone, or beside statements that surely run.</summary>
    private void ReadSchemas(TSqlScript script, bool isRun)
    {
        foreach (var batch in script.Batches)
        {
            var stopping = new Beside(batch, static (s, isAfter) => SchemaCreations.Of(s).Count == 0 && (Created(s) is not null || !IsHarmless(s, isAfter)));
            for (var place = 0; place < batch.Statements.Count; place++)
            {
                var statement = batch.Statements[place];
                var drops = new SchemaDrops();
                if (statement is not (ProcedureStatementBodyBase or TriggerStatementBody or ViewStatementBody))
                    statement.Accept(drops);
                if (drops.Names.Count > 0)
                    schemas.RemoveAll(s => drops.Names.Contains(s, StringComparer.OrdinalIgnoreCase));
                dropped.AddRange(drops.Names);

                if (!isRun || SchemaCreations.Of(statement) is not { Count: > 0 } created
                    || (statement is CreateSchemaStatement ? batch.Statements.Count > 1 : stopping.Any(place)))
                {
                    continue;
                }

                schemas.AddRange(created);
                dropped.RemoveAll(d => created.Contains(d, StringComparer.OrdinalIgnoreCase));
            }
        }
    }

    /// <summary>
    /// Why the script's definitions may not all be in the project's database: a <c>USE</c> parts them, or puts them in a system database; null where one
    /// database is in use for all of them, which is taken to be the project's, whose name isn't known.
    /// </summary>
    private static string? IsSpreadOverDatabases(TSqlScript script, List<(int At, string Database)> uses)
    {
        // Both are in the script's order, so the USE in force is followed as the definitions are, not looked for at each.
        var used = new HashSet<string?>(StringComparer.OrdinalIgnoreCase);
        var next = 0;
        foreach (var statement in script.Batches.SelectMany(b => b.Statements))
        {
            if (Created(statement) is null && statement is not (ProcedureStatementBodyBase or TriggerStatementBody or ViewStatementBody) && SchemaCreations.Of(statement).Count == 0)
                continue;
            while (next < uses.Count && uses[next].At < statement.StartOffset)
                next++;
            used.Add(next == 0 ? null : uses[next - 1].Database);
        }

        return used.Count > 1 || used.Any(d => SystemDatabases.Contains(d, StringComparer.OrdinalIgnoreCase)) ? "a USE of its script" : null;
    }

    /// <summary>Why <paramref name="definition"/> may not run or its result not stay, in a few words; null where nothing around it stops it.</summary>
    /// <param name="definition">A statement of the script that creates a table, type or sequence.</param>
    public string? Doubt(TSqlStatement definition) => doubts.GetValueOrDefault(definition);

    /// <summary>The first statement of a definition's batch, when it holds another that creates a table, type or sequence; null when not.</summary>
    /// <param name="definition">A statement of the script that creates a table, type or sequence.</param>
    public TSqlStatement? SharedBatch(TSqlStatement definition) => shared.GetValueOrDefault(definition);

    private static string? Doubt(int place, Beside stopping, SchemaObjectName name, string? stops, HashSet<string> later)
    {
        if (stops is not null)
            return stops;
        if (stopping.Any(place))
            return "another statement of its batch";
        return name.SchemaIdentifier is { Value: var schema } && later.Contains(schema) ? "a schema created after it" : null;
    }

    /// <summary>
    /// Whether a batch holds, beside a statement, one that <paramref name="stops"/> it, asked of each of them: the first that would if it
    /// stood before another and the last that would if it stood after one answer for every place in the batch.
    /// </summary>
    /// <param name="batch">The batch.</param>
    /// <param name="stops">Whether a statement stops another, given whether it stands after it.</param>
    private sealed class Beside(TSqlBatch batch, Func<TSqlStatement, bool, bool> stops)
    {
        private readonly int first = batch.Statements.TakeWhile(s => !stops(s, false)).Count();
        private readonly int last = batch.Statements.Count - 1 - batch.Statements.Reverse().TakeWhile(s => !stops(s, true)).Count();

        /// <summary>Whether another statement stops the one at <paramref name="place"/>.</summary>
        public bool Any(int place) => first < place || last > place;
    }

    private static SchemaObjectName? Created(TSqlStatement statement) => statement switch
    {
        CreateTableStatement table => table.SchemaObjectName,
        CreateTypeStatement type => type.Name,
        CreateSequenceStatement sequence => sequence.Name,
        _ => null,
    };

    /// <summary>Whether a statement of a definition's batch, <paramref name="isAfter"/> it or before it, leaves that definition to run and stay.</summary>
    private static bool IsHarmless(TSqlStatement statement, bool isAfter) => statement switch
    {
        PredicateSetStatement set => (set.Options & ~Harmless) == 0,
        PrintStatement { Expression: StringLiteral } => true,

        // Those the model holds, each of which is asked of with the rest of its batch (SchemaObject.SharedBatch).
        CreateTableStatement { Definition: not null, SchemaObjectName: { Count: <= 2, BaseIdentifier.Value: var table } } => !table.StartsWith('#'),
        CreateTypeUddtStatement { Name.Count: <= 2 } alias => SyntaxReader.Type(alias.DataType) is not null,
        CreateTypeTableStatement { Name.Count: <= 2 } or CreateSequenceStatement { Name.Count: <= 2 } => true,
        CreateIndexStatement { FilterPredicate: null, IndexOptions.Count: 0, OnName.Count: <= 2 } index =>
            isAfter && (index.Clustered != true || index.IncludeColumns.Count == 0) && AreKeyColumns([.. index.Columns.Select(c => Name(c.Column)), .. index.IncludeColumns.Select(Name)]),
        AlterTableAddTableElementStatement { SchemaObjectName.Count: <= 2, Definition: { ColumnDefinitions.Count: 0, TableConstraints: [var constraint] } } =>
            isAfter && constraint.ConstraintIdentifier?.Value.StartsWith('#') != true && IsHarmless(constraint),
        _ => false,
    };

    /// <summary>
    /// Whether an <c>ALTER TABLE</c> that adds <paramref name="constraint"/> alone fails, if it does, without stopping its batch. The server checks what
    /// it says by itself as it compiles the batch, such as a column listed twice, and what it says of the table as it runs.
    /// </summary>
    private static bool IsHarmless(ConstraintDefinition constraint) => constraint switch
    {
        UniqueConstraintDefinition { IndexOptions.Count: 0, IsEnforced: null, IndexType: null or { IndexTypeKind: null or IndexTypeKind.Clustered or IndexTypeKind.NonClustered } } unique => AreKeyColumns([.. unique.Columns.Select(c => Name(c.Column))]),
        ForeignKeyConstraintDefinition { IsEnforced: null, ReferenceTableName: { Count: <= 2, BaseIdentifier.Value: var referenced }, Columns: var columns, ReferencedTableColumns: var others } =>
            !referenced.StartsWith('#') && AreKeyColumns([.. columns.Select(c => c.Value)])
            && (others.Count == 0 || (others.Count == columns.Count && AreKeyColumns([.. others.Select(c => c.Value)]))),
        _ => false,
    };

    /// <summary>A column's name; null for a pseudo-column, which has none.</summary>
    private static string? Name(ColumnReferenceExpression column) => column.MultiPartIdentifier?.Identifiers[^1].Value;

    /// <summary>Whether <paramref name="names"/> are few enough for a key of any version, and no two may be one column.</summary>
    private static bool AreKeyColumns(IReadOnlyList<string?> names) =>
        names.Count <= MostKeyColumns && !names.Contains(null) && names.Distinct(NameComparison.Folded).Count() == names.Count;

    /// <summary>
    /// What the statements outside any module, at any depth and in dynamic SQL written as a literal, may undo or stop, rename, take away or name. SQL
    /// built at run time isn't known, and neither is what a procedure they run does.
    /// </summary>
    /// <param name="outside">The script's statements that are no module's.</param>
    private sealed class Stops(IEnumerable<TSqlStatement> outside) : TSqlFragmentVisitor
    {
        private readonly HashSet<TSqlStatement> outside = outside.ToHashSet<TSqlStatement>(ReferenceEqualityComparer.Instance);

        /// <summary>The statement that runs the dynamic SQL being read, or null.</summary>
        private ExecuteStatement? running;

        /// <summary>The first statement that may undo or stop what the rest of the script does.</summary>
        public string? Found { get; private set; }

        /// <summary>Each <c>SET NOEXEC ON</c>.</summary>
        public List<TSqlStatement> NoExec { get; } = [];

        /// <summary>Whether there is a <c>SET NOEXEC OFF</c>.</summary>
        public bool StartsAgain { get; private set; }

        public List<string> Renamed { get; } = [];

        /// <summary>
        /// The types and sequences dropped, and where, and what dynamic SQL drops or alters, or drops an index of. Any other drop or change is read elsewhere
        /// (<see cref="WeakeningStatements"/>).
        /// </summary>
        public List<(ObjectName Name, int At)> Dropped { get; } = [];

        /// <summary>The names given to what the model doesn't hold.</summary>
        public List<ObjectName> Named { get; } = [];

        /// <summary>Each <c>USE</c>, in order.</summary>
        public List<(int At, string Database)> Uses { get; } = [];

        public override void Visit(ExecuteStatement node)
        {
            Renamed.AddRange(NameChanges.Renamed(node));
            DropType(node);
            if (LiteralDynamicSql.Batch(node) is not { } text)
                return;

            var before = running;
            running ??= node;
            foreach (var statement in text.Batches.SelectMany(b => b.Statements))
            {
                if (NameOf(statement) is { } module)
                {
                    Name(module);
                    if (statement is AlterFunctionStatement or CreateOrAlterFunctionStatement or AlterViewStatement or CreateOrAlterViewStatement)
                        Drop(statement, [module]);
                }
                else
                {
                    statement.Accept(this);
                }
            }

            running = before;
        }

        /// <summary>An <c>INSERT … EXEC</c> of <c>sp_rename</c> or <c>sp_droptype</c>.</summary>
        public override void Visit(InsertStatement node)
        {
            Renamed.AddRange(NameChanges.Renamed(node));
            DropType(node);
        }

        public override void Visit(AlterSchemaStatement node) => Renamed.Add(node.ObjectName.BaseIdentifier.Value);

        public override void Visit(DropTypeStatement node) => Drop(node, [node.Name]);

        public override void Visit(DropObjectsStatement node)
        {
            if (running is not null || node is DropSequenceStatement)
                Drop(node, node.Objects);
        }

        public override void Visit(DropIndexStatement node)
        {
            if (running is not null)
                Drop(node, SyntaxReader.DroppedIndexes(node).Select(d => d.Table));
        }

        public override void Visit(CreateIndexStatement node)
        {
            if (running is not null && SyntaxReader.DropsExisting(node))
                Drop(node, [node.OnName]);
        }

        public override void Visit(AlterTableStatement node)
        {
            if (running is not null)
                Drop(node, [node.SchemaObjectName]);
        }

        public override void Visit(AlterIndexStatement node)
        {
            if (running is not null)
                Drop(node, [node.OnName]);
        }

        public override void Visit(AlterTableAddTableElementStatement node)
        {
            if (!IsTheScripts(node))
                Named.AddRange(TableCreationReader.ConstraintNames(node.Definition).Select(n => new ObjectName(SyntaxReader.Name(node.SchemaObjectName).Schema, n)));
        }

        public override void Visit(CreateTableStatement node)
        {
            if (IsTheScripts(node))
                return;
            Name(node.SchemaObjectName);
            if (node.Definition is { } definition)
                Named.AddRange(TableCreationReader.ConstraintNames(definition).Select(n => new ObjectName(SyntaxReader.Name(node.SchemaObjectName).Schema, n)));
        }

        public override void Visit(CreateSequenceStatement node)
        {
            if (!IsTheScripts(node))
                Name(node.Name);
        }

        public override void Visit(CreateSynonymStatement node)
        {
            if (!IsTheScripts(node))
                Name(node.Name);
        }

        public override void Visit(CreateDefaultStatement node) => Name(node.Name);

        public override void Visit(CreateRuleStatement node) => Name(node.Name);

        public override void Visit(CreateQueueStatement node) => Name(node.Name);

        public override void Visit(CreateAggregateStatement node) => Name(node.Name);

        public override void Visit(CreateExternalTableStatement node) => Name(node.SchemaObjectName);

        public override void Visit(CreateSecurityPolicyStatement node) => Name(node.Name);

        public override void Visit(SelectStatement node)
        {
            if (node.Into is { } made)
                Name(made);
        }

        public override void Visit(UseStatement node)
        {
            // Dynamic SQL's own lasts as long as it does.
            if (running is null)
                Uses.Add((node.StartOffset, node.DatabaseName.Value));
        }

        public override void Visit(BeginTransactionStatement node) => Found ??= "a transaction its script begins";

        public override void Visit(SetUserStatement node) => Found ??= "another user its script runs as";

        public override void Visit(ExecuteAsStatement node) => Found ??= "another user its script runs as";

        public override void Visit(PredicateSetStatement node)
        {
            // As a USE, a setting dynamic SQL makes ends with it.
            if (running is not null)
                return;
            if ((node.Options & SetOptions.NoExec) != 0)
            {
                if (node.IsOn)
                    NoExec.Add(node);
                else
                    StartsAgain = true;
            }

            if (node.IsOn && (node.Options & (SetOptions.ParseOnly | SetOptions.FmtOnly | SetOptions.ImplicitTransactions | SetOptions.AnsiDefaults)) != 0)
                Found ??= "a SET that stops or holds back its script";
        }

        /// <summary>Whether a statement is one of the script's own, which its reader reads.</summary>
        private bool IsTheScripts(TSqlStatement statement) => running is null && outside.Contains(statement);

        private void Drop(TSqlStatement statement, IEnumerable<SchemaObjectName> names) =>
            Dropped.AddRange(names.Select(n => (SyntaxReader.Name(n), (running ?? statement).StartOffset)));

        /// <summary>The type an <c>sp_droptype</c> drops: any, as an empty old name is, where it isn't written as a literal.</summary>
        private void DropType(TSqlStatement statement)
        {
            if (NameChanges.TypeCall(statement) is not (var name, false))
                return;
            if (name is null)
                Renamed.Add("");
            else
                Dropped.Add((new ObjectName("dbo", name), (running ?? statement).StartOffset));
        }

        private void Name(SchemaObjectName name)
        {
            if (!name.BaseIdentifier.Value.StartsWith('#'))
                Named.Add(SyntaxReader.Name(name));
        }

        /// <summary>The name of the module a statement creates or alters, or null.</summary>
        public static SchemaObjectName? NameOf(TSqlStatement statement) => statement switch
        {
            ProcedureStatementBody procedure => procedure.ProcedureReference.Name,
            FunctionStatementBody function => function.Name,
            ViewStatementBody view => view.SchemaObjectName,
            TriggerStatementBody trigger => trigger.Name,
            _ => null,
        };
    }

    /// <summary>The schemas a statement drops, at any depth and in dynamic SQL written as a literal.</summary>
    private sealed class SchemaDrops : TSqlFragmentVisitor
    {
        public List<string> Names { get; } = [];

        public override void Visit(DropSchemaStatement node) => Names.Add(node.Schema.BaseIdentifier.Value);

        public override void Visit(ExecuteStatement node) => LiteralDynamicSql.Batch(node)?.Accept(this);
    }
}

using System.Collections.Concurrent;
using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A database's schema as data: what its source declares, and nothing about where that source came from or
/// what the references in its bodies point to.
/// </summary>
/// <remarks>
/// <para>Each name is unique within its collection; the constructor refuses duplicates. A reader that meets a
/// duplicate in its source reports it and keeps one.</para>
/// <para>
/// <b>One order.</b> Every collection of schema objects is in source order: by file, in ordinal order of the files' relative
/// paths, then by where the object starts (<see cref="SourceSpan.InSourceOrder"/>). The constructor sorts them, so the order
/// is the model's, whatever order a reader adds them in, and the same folder gives the same model however its files are
/// listed. Order is never a name's order: a reader that lists names in a message, or wants them sorted, sorts them itself.
/// The parts of an object (columns, constraints, keys, parameters) are in the order they are declared, and the foreign keys
/// and table redefinitions are in the order their reader read them.
/// </para>
/// <para>Read-only, and only a description: nothing here builds, compares or deploys a database.</para>
/// </remarks>
public sealed class DatabaseModel
{
    private readonly Dictionary<ObjectName, Table> tables = [];
    private readonly Dictionary<ObjectName, UserType> userTypes = [];
    private readonly Dictionary<ObjectName, Procedure> procedures = [];
    private readonly Dictionary<ObjectName, Function> functions = [];
    private readonly Dictionary<ObjectName, View> views = [];
    private readonly Dictionary<ObjectName, Synonym> synonyms = [];
    private readonly Dictionary<ObjectName, SchemaObject> readable = [];
    private readonly Dictionary<ObjectName, Redefinition> tableRedefinitions = [];
    private readonly ILookup<ObjectName, Trigger> triggersOn;
    private readonly ILookup<ObjectName, CascadingKey> keysTo;

    /// <summary>Creates a model.</summary>
    /// <param name="tables">The tables.</param>
    /// <param name="userTypes">The alias, CLR and table types (<c>CREATE TYPE</c>).</param>
    /// <param name="procedures">The procedures.</param>
    /// <param name="functions">The user-defined functions.</param>
    /// <param name="views">The views.</param>
    /// <param name="synonyms">The synonyms.</param>
    /// <param name="triggers">
    /// The DML triggers. A name may appear more than once: a source that creates and alters one has two definitions, and
    /// which applies depends on the order the scripts run, so a reader should take every one.
    /// </param>
    /// <param name="cascadingKeys">The foreign keys whose actions change their table's rows, in the order they were read.</param>
    /// <param name="tableRedefinitions">
    /// Statements that change a table after its definition in a way the model does not apply, at most one per table name, in
    /// the order they were read. A name may have no table: a table dropped and never created is still worth knowing about.
    /// </param>
    /// <exception cref="ArgumentException">A name appears twice in one collection.</exception>
    public DatabaseModel(
        IEnumerable<Table> tables,
        IEnumerable<UserType> userTypes,
        IEnumerable<Procedure> procedures,
        IEnumerable<Function> functions,
        IEnumerable<View> views,
        IEnumerable<Synonym> synonyms,
        IEnumerable<Trigger> triggers,
        IEnumerable<CascadingKey> cascadingKeys,
        IEnumerable<Redefinition> tableRedefinitions)
    {
        Tables = Keyed(tables, this.tables);
        UserTypes = Keyed(userTypes, this.userTypes);
        Procedures = Keyed(procedures, this.procedures);
        Functions = Keyed(functions, this.functions);
        Views = Keyed(views, this.views);
        Synonyms = Keyed(synonyms, this.synonyms);
        Triggers = InSourceOrder(triggers ?? throw new ArgumentNullException(nameof(triggers)));
        CascadingKeys = [.. cascadingKeys ?? throw new ArgumentNullException(nameof(cascadingKeys))];
        foreach (var redefinition in tableRedefinitions ?? throw new ArgumentNullException(nameof(tableRedefinitions)))
            this.tableRedefinitions.Add(redefinition.Name, redefinition);
        TableRedefinitions = [.. this.tableRedefinitions.Values];

        // SQL Server gives a schema one namespace for its tables, views, synonyms, functions and procedures, so a script that
        // deploys has one object of a name. One that doesn't may have two; the first read is the one a name in FROM means.
        foreach (var named in InSourceOrder<SchemaObject>([.. Views, .. Synonyms, .. Functions]))
            readable.TryAdd(named.Name, named);

        triggersOn = Triggers.ToLookup(t => t.Parent);
        keysTo = CascadingKeys.ToLookup(k => k.Referenced);
    }

    /// <summary>The database's own settings, when the source records them (a DACPAC does); null when it doesn't (a folder of scripts).</summary>
    public DatabaseSettings? Settings { get; init; }

    /// <summary>
    /// The collation a column without <c>COLLATE</c> takes: the database's own, as its source records it (<see cref="Settings"/>),
    /// or else the one the config file declares (<see cref="WithDeclaredCollation"/>); null when neither says, and then nothing
    /// that depends on how a column compares strings is claimed for such a column.
    /// </summary>
    public string? DefaultCollation { get; init; }

    /// <summary>
    /// The collation the database compares its names by, one of <see cref="CatalogCollations"/>'s, as its source records it
    /// (<see cref="Settings"/>) or else as the config file declares it; null when neither says, and then a name is taken for another
    /// only where each collation it may be does.
    /// </summary>
    public string? CatalogCollation { get; init; }

    /// <summary>
    /// How SQL Server compares this database's names, the objects', schemas' and columns' and every alias's and CTE's in its
    /// bodies: by <see cref="CatalogCollation"/>, which may be <see cref="DefaultCollation"/> or another
    /// (docs/decisions/0220-names-are-compared-as-the-collation-compares-them.md).
    /// </summary>
    public NameComparison Names => field ??= NameComparison.Of(DefaultCollation, CatalogCollation);

    /// <summary>The names that mean the server's own object rather than this database's, as <see cref="Names"/> compares them.</summary>
    public ServerNames ServerNames => field ??= new ServerNames(Names);

    /// <summary>
    /// This model, with <paramref name="collation"/> as its <see cref="DefaultCollation"/> if its source records none: a folder of
    /// scripts doesn't say what database it deploys to, so the config file may. A source that records one keeps its own.
    /// </summary>
    public DatabaseModel WithDeclaredCollation(string? collation) => collation is null || DefaultCollation is not null
        ? this
        : With(Settings, collation, CompatibilityLevel, LevelIsDeclared);

    /// <summary>
    /// This model, with <paramref name="catalog"/> as its <see cref="CatalogCollation"/> if its source records none. A source that
    /// records one keeps its own.
    /// </summary>
    public DatabaseModel WithDeclaredCatalogCollation(string? catalog) => catalog is null || CatalogCollation is not null
        ? this
        : With(Settings, DefaultCollation, CompatibilityLevel, LevelIsDeclared, catalog);

    /// <summary>
    /// The database's compatibility level, which decides what some functions and expressions give: the one its source records
    /// (<see cref="Settings"/>), or else the one its source gives though its other settings aren't known (<see cref="WithLevel"/>);
    /// null when nothing says, and then a claim that a level could make wrong isn't made
    /// (docs/decisions/0201-a-level-not-known-gives-no-claim-that-is-wrong-at-a-supported-one.md).
    /// </summary>
    public int? CompatibilityLevel { get => Settings?.CompatibilityLevel ?? field; init; }

    /// <summary>
    /// This model, with <paramref name="level"/> as its <see cref="CompatibilityLevel"/> if none is known. A source that records
    /// one keeps its own.
    /// </summary>
    public DatabaseModel WithLevel(int? level) => level is null || CompatibilityLevel is not null
        ? this
        : With(Settings, DefaultCollation, level, declared: false);

    /// <summary>
    /// This model, with <paramref name="level"/> as its <see cref="CompatibilityLevel"/> if its source gives none, as the config file
    /// declares it. A source that gives one keeps its own.
    /// </summary>
    public DatabaseModel WithDeclaredLevel(int? level) => level is null || CompatibilityLevel is not null
        ? this
        : With(Settings, DefaultCollation, level, declared: true);

    /// <summary>
    /// Whether <see cref="CompatibilityLevel"/> is the config file's rather than the source's, so that a reason resting on it names
    /// what the reader would change (docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md).
    /// </summary>
    public bool LevelIsDeclared { get; init; }

    /// <summary>
    /// This model, with <paramref name="settings"/> as the database's, as a package built from the same scripts records them: a
    /// test reads a folder this way to compare it with its package, which records a compatibility level a folder can't.
    /// </summary>
    public DatabaseModel WithSettings(DatabaseSettings settings) => With(settings, DefaultCollation, level: null, declared: false);

    /// <summary>This model, with <paramref name="descriptions"/> as the ones found in its extended properties.</summary>
    /// <param name="descriptions">The descriptions.</param>
    public DatabaseModel WithDescriptions(Descriptions descriptions) => With(Settings, DefaultCollation, CompatibilityLevel, LevelIsDeclared, descriptions: descriptions);

    // The one copy of a model, so that what is added to one is in every copy (DatabaseModelCopyTests).
    private DatabaseModel With(DatabaseSettings? settings, string? collation, int? level, bool declared, string? catalog = null, Descriptions? descriptions = null) =>
        new(Tables, UserTypes, Procedures, Functions, Views, Synonyms, Triggers, CascadingKeys, TableRedefinitions)
        {
            Settings = settings,
            Unread = Unread,
            Databases = Databases,
            DefaultCollation = collation,
            CatalogCollation = catalog ?? CatalogCollation ?? settings?.CatalogCollation,
            CompatibilityLevel = level,
            LevelIsDeclared = declared,
            ExtendedProperties = ExtendedProperties,
            Descriptions = descriptions ?? Descriptions,
            XmlSchemaCollections = XmlSchemaCollections,
            Sequences = Sequences,
            Schemas = Schemas,
            OtherNames = OtherNames,
            GivenKeys = GivenKeys,
            NamesMade = NamesMade,
            Assemblies = Assemblies,
            DdlTriggers = DdlTriggers,
            NameChanges = NameChanges,
            UnreadScripts = UnreadScripts,
            TriggersThroughVariable = TriggersThroughVariable,
            Kept = Kept,
        };

    /// <summary>
    /// The triggers that may be on another table or view than the one they write, since a SQLCMD variable nothing sets is part of either name: each once for every
    /// such table or view, as its <see cref="Trigger.Parent"/>. What writes to one may fire them (<see cref="TriggersOn"/>). They aren't among <see cref="Triggers"/>, since
    /// nothing of the trigger's own body may be judged by a table that it may not be on.
    /// </summary>
    public IReadOnlyList<Trigger> TriggersThroughVariable { get; init; } = [];

    /// <summary>
    /// The source's statements, which a graph of the objects reads the foreign keys, the checks and the policies from. Null where the read wasn't asked to keep them, which
    /// isn't the same as a source without any.
    /// </summary>
    public KeptSource? Kept { get; init; }

    /// <summary>The XML schema collections, in source order: what a typed <c>xml</c> column, variable or parameter is bound to.</summary>
    public IReadOnlyList<XmlSchemaCollection> XmlSchemaCollections
    {
        get;
        init
        {
            var keyed = new Dictionary<ObjectName, XmlSchemaCollection>();
            field = Keyed(value ?? throw new ArgumentNullException(nameof(value)), keyed);
            xmlSchemaCollections = keyed;
        }
    } = [];

    private Dictionary<ObjectName, XmlSchemaCollection> xmlSchemaCollections = [];

    /// <summary>The XML schema collection with this name, or null.</summary>
    public XmlSchemaCollection? FindXmlSchemaCollection(ObjectName name) => xmlSchemaCollections.GetValueOrDefault(name);

    /// <summary>
    /// The schemas the source surely creates, in the order read: <c>dbo</c>, which every database has, is not one of them. An object in
    /// any other schema is created only where something else creates the schema first.
    /// </summary>
    public IReadOnlyList<CreatedSchema> Schemas { get; init => field = value ?? throw new ArgumentNullException(nameof(value)); } = [];

    /// <summary>
    /// Every name that a statement of the source gives an object, a type or an XML schema collection, wherever the statement is, and where: a name the model holds nothing of may still be
    /// one that another is taken for in another case (<see cref="NameComparison.MayMeet"/>). Empty where the collation ignores case.
    /// </summary>
    public IReadOnlyList<(NameSet Space, ObjectName Name, SourceLocation At)> NamesMade { get; init => field = value ?? throw new ArgumentNullException(nameof(value)); } = [];

    /// <summary>
    /// The names the source takes for what the model doesn't hold: a constraint <c>ALTER TABLE</c> adds, in its table's schema, a rule, a queue or a
    /// table <c>SELECT … INTO</c> makes. SQL Server keeps a schema's constraints and other objects in one set of names, so such a name may be taken
    /// before a table that uses it is created.
    /// </summary>
    public IReadOnlyList<ObjectName> OtherNames { get; init => field = value ?? throw new ArgumentNullException(nameof(value)); } = [];

    /// <summary>
    /// The tables a statement of any script, query file or module body gives a unique key after their definition, as each names them: a
    /// foreign key to one may find the key there, whose order beside it the source doesn't say.
    /// </summary>
    public IReadOnlyList<ObjectName> GivenKeys { get; init => field = value ?? throw new ArgumentNullException(nameof(value)); } = [];

    /// <summary>The sequences, in source order: what <c>NEXT VALUE FOR</c> names.</summary>
    public IReadOnlyList<Sequence> Sequences
    {
        get;
        init
        {
            var keyed = new Dictionary<ObjectName, Sequence>();
            field = Keyed(value ?? throw new ArgumentNullException(nameof(value)), keyed);
            sequences = keyed;
        }
    } = [];

    private Dictionary<ObjectName, Sequence> sequences = [];

    /// <summary>The sequence with this name, or null.</summary>
    public Sequence? FindSequence(ObjectName name) => sequences.GetValueOrDefault(name);

    /// <summary>The assemblies, in source order: what a CLR type's values come from.</summary>
    public IReadOnlyList<ClrAssembly> Assemblies
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = [.. value.OrderBy(a => a.Span, SourceSpan.InSourceOrder)];
            assemblies = field.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        }
    } = [];

    private Dictionary<string, ClrAssembly> assemblies = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The assembly with this name, matched without case as the server matches an assembly's name; or null.</summary>
    public ClrAssembly? FindAssembly(string name) => assemblies.GetValueOrDefault(name);

    /// <summary>
    /// The triggers on the database or the server that the source defines, in source order. A name may appear more than once, as a
    /// DML trigger's may (see the constructor).
    /// </summary>
    public IReadOnlyList<DdlTrigger> DdlTriggers
    {
        get;
        init => field = [.. (value ?? throw new ArgumentNullException(nameof(value))).OrderBy(t => t.Span, SourceSpan.InSourceOrder)];
    } = [];

    /// <summary>
    /// Every extended property the source sets, in the order read: what the descriptions are found in, once the config file
    /// has said which names are descriptions (<see cref="Descriptions"/>).
    /// </summary>
    public EquatableArray<ExtendedProperty> ExtendedProperties { get; init; } = [];

    /// <summary>
    /// The descriptions found in <see cref="ExtendedProperties"/>; none until the reader that knows the config file's names
    /// finds them (docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md).
    /// </summary>
    public Descriptions Descriptions { get; init; } = Descriptions.None;

    /// <summary>
    /// The parts of the database the source refers to but which weren't read (a referenced package that wasn't found): a name
    /// that binds to nothing may be defined in one, so a reader saying it is missing can say where it may be. Empty when the
    /// source is whole as far as it knows.
    /// </summary>
    public EquatableArray<UnreadPart> Unread { get; init; } = [];

    /// <summary>
    /// Each statement that may make an object of a name appear in a schema, or take one away, after the definitions the model
    /// holds (<see cref="NameChange"/>), in the order they were read.
    /// </summary>
    public EquatableArray<NameChange> NameChanges { get; init; } = [];

    /// <summary>The deployment scripts and strings that can't be read (<see cref="UnreadScript"/>).</summary>
    public EquatableArray<UnreadScript> UnreadScripts { get; init; } = [];

    /// <summary>The statements of <see cref="NameChanges"/> in one set of names.</summary>
    /// <param name="set">The set.</param>
    public IEnumerable<NameChange> NameChangesIn(NameSet set) => NameChanges.Where(c => c.Space == set);

    /// <summary>
    /// The project's own type called <c>json</c> or <c>vector</c>, in any schema and any case, whether the source defines it or a statement of a body or a script may make it; null
    /// for none, as in nearly every project. SQL Server 2022, which has neither type, creates one, and it is then what the name without a schema means there
    /// (docs/decisions/0297-a-project-s-own-type-called-json-leaves-the-name-unknown.md). A statement whose name isn't written as a literal isn't counted.
    /// </summary>
    /// <param name="keyword">The name of the type SQL Server 2025 has.</param>
    public string? OwnTypeCalled(string keyword) => ownTypes.GetOrAdd(keyword, _ =>
        Named(NameSet.Types).Where(n => IsCalled(n.Name.Name, keyword)).Select(n => n.Name.ToString())
            .Concat(NameChangesIn(NameSet.Types).Where(c => c is { Appears: true, Name: { } name } && IsCalled(name, keyword)).Select(c => c.Schema is { } schema ? $"{schema}.{c.Name}" : c.Name))
            .FirstOrDefault());

    /// <summary>
    /// Whether a type's name may be what is written as a keyword. In any case, whatever the collation: a column written <c>JSON</c> finds a type called <c>JSON</c> where one written
    /// <c>json</c> doesn't, and the model holds both as <c>json</c>.
    /// </summary>
    /// <param name="name">The type's name, without its schema.</param>
    /// <param name="keyword">The keyword.</param>
    public bool IsCalled(string name, string keyword) => NameComparison.Folds(name, keyword) || Names.Compare(name, keyword) != NameMatch.Different;

    private readonly ConcurrentDictionary<string, string?> ownTypes = new(StringComparer.Ordinal);

    /// <summary>
    /// The statement that may put another object in the place of <paramref name="name"/>, which a name written with its schema then
    /// reads: one that may make an object of the name appear, where another may take one away. Either alone can't: an object
    /// taken away makes the read fail, and one made where the name is taken fails itself. A script's rename or transfer of an object of the
    /// name, or to it, counts by itself, since the definition the model holds may then be of neither. Null when none may.
    /// </summary>
    /// <param name="space">The set of names it is in.</param>
    /// <param name="name">The name, with its schema.</param>
    public NameChange? Replaced(NameSet space, ObjectName name) =>
        NameChange.Replacing([.. NameChanges.Where(c => c.Space == space && c.MayName(name.Schema, name.Name, Names))]) ?? Doubted(space, name);

    /// <summary>
    /// Why a name that isn't written as an object's is, but as one's in another case, may mean another object (<see cref="Respelling"/>): a text the source doesn't hold, as another
    /// database's isn't, may write it. Null where only the one can be meant, as in every namespace without such a pair.
    /// </summary>
    private NameChange? Doubted(NameSet space, ObjectName name)
    {
        meeting ??= new[] { NameSet.Objects, NameSet.Types, NameSet.XmlSchemaCollections }
            .SelectMany(s => Names.Meeting(Named(s), n => [n.Name.Schema, n.Name.Name]).SelectMany(p => new[] { (s, p.One, p.Other), (s, One: p.Other, Other: p.One) }))
            .ToLookup(p => (p.s, p.One.Name), p => (One: p.One.Name, Other: p.Other.Name, p.Other.At));
        return meeting[(space, name)].Where(p => !p.One.IsWritten(name)).Select(p => new NameChange(space, name.Schema, name.Name, true, "", p.At)
        {
            Respelling = new Respelling(name.ToString(), p.One.ToString(), p.Other.ToString(), Names.Describe, null),
        }).FirstOrDefault();
    }

    private ILookup<(NameSet Space, ObjectName Name), (ObjectName One, ObjectName Other, SourceLocation At)>? meeting;

    /// <summary>The names the model holds in a set of names, and those that a statement of the source gives an object (<see cref="NamesMade"/>).</summary>
    private List<(ObjectName Name, SourceLocation At)> Named(NameSet space)
    {
        IEnumerable<SchemaObject> held = space switch
        {
            NameSet.Objects => [.. Tables, .. Readable, .. Procedures, .. Sequences],
            NameSet.Types => UserTypes,
            NameSet.XmlSchemaCollections => XmlSchemaCollections,
        };
        return [.. held.Select(o => (o.Name, o.Span.Start)).Concat(NamesMade.Where(m => m.Space == space).Select(m => (m.Name, m.At))).DistinctBy(n => n.Name)];
    }

    /// <summary>
    /// The other databases the source refers to and holds the schema of, by the name a three-part name in a body writes the
    /// database by: a name (<c>master</c>) or a SQLCMD variable (<c>$(Ledger)</c>), compared ignoring case. Empty when there are
    /// none; a database a body names that isn't here is unknown.
    /// </summary>
    public IReadOnlyDictionary<string, DatabaseModel> Databases
    {
        get;
        init => field = new Dictionary<string, DatabaseModel>(value ?? throw new ArgumentNullException(nameof(value)), StringComparer.OrdinalIgnoreCase);
    } = new Dictionary<string, DatabaseModel>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tables, in source order.</summary>
    public IReadOnlyList<Table> Tables { get; }

    /// <summary>The alias, CLR and table types, in source order.</summary>
    public IReadOnlyList<UserType> UserTypes { get; }

    /// <summary>The procedures, in source order.</summary>
    public IReadOnlyList<Procedure> Procedures { get; }

    /// <summary>The user-defined functions, in source order.</summary>
    public IReadOnlyList<Function> Functions { get; }

    /// <summary>The views, in source order.</summary>
    public IReadOnlyList<View> Views { get; }

    /// <summary>The synonyms, in source order.</summary>
    public IReadOnlyList<Synonym> Synonyms { get; }

    /// <summary>The DML triggers, in source order; a name may appear more than once (see the constructor).</summary>
    public IReadOnlyList<Trigger> Triggers { get; }

    /// <summary>The foreign keys whose actions change their table's rows, in the order they were read.</summary>
    public IReadOnlyList<CascadingKey> CascadingKeys { get; }

    /// <summary>The statements that change a table in a way the model does not apply, in the order they were read.</summary>
    public IReadOnlyList<Redefinition> TableRedefinitions { get; }

    /// <summary>The table with this name, or null.</summary>
    public Table? FindTable(ObjectName name) => tables.GetValueOrDefault(name);

    /// <summary>The alias, CLR or table type with this name, or null.</summary>
    public UserType? FindUserType(ObjectName name) => userTypes.GetValueOrDefault(name);

    /// <summary>The procedure with this name, or null.</summary>
    public Procedure? FindProcedure(ObjectName name) => procedures.GetValueOrDefault(name);

    /// <summary>The function with this name, or null.</summary>
    public Function? FindFunction(ObjectName name) => functions.GetValueOrDefault(name);

    /// <summary>
    /// The function a call by this name, written with its schema, runs: none where the name is, or may be, one the server keeps
    /// (<see cref="ServerNames"/>), since the server refuses the call.
    /// </summary>
    public Function? FindCalled(ObjectName name) => FindFunction(name) is { } function && ServerNames.Taking(name) is null ? function : null;

    /// <summary>
    /// The view, synonym or function this name means in a FROM clause, besides a table: a <see cref="View"/>, a
    /// <see cref="Synonym"/> or a <see cref="Function"/>, or null when it is none of them. Of two with one name, which only a
    /// script that doesn't deploy can have, the first in source order.
    /// </summary>
    public SchemaObject? FindReadable(ObjectName name) => readable.GetValueOrDefault(name);

    /// <summary>
    /// Every view, synonym and function a name in a FROM clause may mean besides a table, one for each name (see
    /// <see cref="FindReadable"/>), in source order.
    /// </summary>
    public IEnumerable<SchemaObject> Readable => readable.Values;

    /// <summary>The statement that changes the table with this name after its definition, or null.</summary>
    public Redefinition? FindTableRedefinition(ObjectName name) => tableRedefinitions.GetValueOrDefault(name);

    /// <summary>
    /// The DML triggers on this table or view: those that name it, in source order, and then those that name none the model has, but
    /// whose name for it the database may take for this one's (<see cref="MayBeNamed"/>).
    /// </summary>
    public IEnumerable<Trigger> TriggersOn(ObjectName parent) =>
        triggersOn[parent].Concat(TriggersThroughVariable.Where(t => t.Parent == parent)).Concat((triggersElsewhere ??= [.. Triggers.Where(t => !IsTableOrView(t.Parent))]).Where(t => t.Parent != parent && MayBeNamed(t.Parent, parent)));

    /// <summary>
    /// The foreign keys with actions that reference this table: deleting or updating its rows changes theirs. One that names no table the
    /// model has counts where its name may be this one's, as a trigger's does (<see cref="TriggersOn"/>).
    /// </summary>
    public IEnumerable<CascadingKey> CascadingKeysTo(ObjectName referenced) =>
        keysTo[referenced].Concat((keysElsewhere ??= [.. CascadingKeys.Where(k => !IsTableOrView(k.Referenced))]).Where(k => k.Referenced != referenced && MayBeNamed(k.Referenced, referenced)));

    private List<Trigger>? triggersElsewhere;
    private List<CascadingKey>? keysElsewhere;

    private bool IsTableOrView(ObjectName name) => FindTable(name) is not null || FindReadable(name) is not null;

    /// <summary>
    /// Whether the database may take <paramref name="written"/>, a name of this database written in a statement, for
    /// <paramref name="declared"/>: unless the catalog's collation tells their names or their schemas apart.
    /// </summary>
    public bool MayBeNamed(ObjectName written, ObjectName declared) =>
        written.Database is null && declared.Database is null && Names.May(written.Name, declared.Name) && Names.May(written.Schema, declared.Schema);

    private static T[] Keyed<T>(IEnumerable<T> objects, Dictionary<ObjectName, T> into)
        where T : SchemaObject
    {
        ArgumentNullException.ThrowIfNull(objects);
        var ordered = InSourceOrder(objects);
        foreach (var named in ordered)
            into.Add(named.Name, named);
        return ordered;
    }

    /// <summary>The objects in source order; a sort that keeps the order of two that start at the same place.</summary>
    private static T[] InSourceOrder<T>(IEnumerable<T> objects)
        where T : SchemaObject => [.. objects.OrderBy(o => o.Span, SourceSpan.InSourceOrder)];
}

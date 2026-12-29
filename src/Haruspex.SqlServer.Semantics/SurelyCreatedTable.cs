using System.Numerics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Whether SQL Server surely creates a table of the project, by what its <c>CREATE TABLE</c> declares apart from its computed columns'
/// expressions, <c>CHECK</c>s and <c>DEFAULT</c>s: its columns and their types, keys, foreign keys, names and clauses.
/// </summary>
/// <remarks>
/// <para>
/// <b>A list of what is accepted.</b> The server refuses a table for more reasons than haruspex could list, so this asks the other
/// question: a table is surely created only where everything in its definition is a form seen to be accepted, and any other form is a
/// doubt. A form missing here costs a warning; one wrongly here gives an untrue one, so each is observed, and tables made at random of
/// them are created on a server (<c>RefusedTableObservationTests</c>).
/// </para>
/// <para>
/// <b>What the limits are of</b> (observed). A row must fit in 8,060 bytes counting its fixed columns, a bit for each column and 6 bytes;
/// columns that vary in length don't count. A key takes 32 columns, and of its fixed ones 900 bytes when clustered or 1,700 when not.
/// </para>
/// </remarks>
public sealed class SurelyCreatedTable
{
    private const int MostColumns = 1024;
    private const int MostRowBytes = 8060;
    private const int RowHeaderBytes = 6;
    private const int MostKeyColumns = 32;
    private const int MostClusteredKeyBytes = 900;
    private const int MostKeyBytes = 1700;
    private const int MostVectorDimensions = 1998;
    private const int MostDecimalDigits = 38;
    private const int MostFractionalSeconds = 7;
    private const int MostKeys = 250;

    /// <summary>The doubt of an object whose source doesn't give what its definition says.</summary>
    internal const string NoSource = "a definition the source doesn't give";

    private readonly DatabaseModel model;
    private readonly ITable table;
    private readonly ObjectName name;
    private readonly TableCreation creation;
    private readonly TableFacts facts;

    private SurelyCreatedTable(DatabaseModel model, ITable table, ObjectName name, IReadOnlyList<ColumnDefault> defaults, TableCreation creation, Func<SchemaObject, bool> created)
    {
        this.model = model;
        this.table = table;
        this.name = name;
        this.creation = creation;
        facts = new TableFacts(model, model.Names, table, name.Name, defaults, creation, created);
    }

    /// <summary>
    /// Why the server may not create <paramref name="table"/>, in a few words; null where it surely does, as far as what this reads goes.
    /// </summary>
    /// <param name="model">The project's model.</param>
    /// <param name="table">One of its tables.</param>
    /// <param name="created">Whether SQL Server surely creates a table this one references, before it.</param>
    public static string? Doubt(DatabaseModel model, Table table, Func<SchemaObject, bool> created)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(created);
        return table.Creation is { } creation ? new SurelyCreatedTable(model, table, table.Name, table.Defaults, creation, created).Doubt() : NoSource;
    }

    /// <summary>Why the server may not create a table type, as <see cref="Doubt(DatabaseModel, Table, Func{SchemaObject, bool})"/> says of a table.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="type">One of its table types.</param>
    /// <param name="created">Whether SQL Server surely creates a type this one's columns are of, before it.</param>
    public static string? Doubt(DatabaseModel model, TableType type, Func<SchemaObject, bool> created)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(created);
        if (!SurelyCreatedType.HasAName(type))
            return "its name";
        return type.Creation is { } creation ? new SurelyCreatedTable(model, type, type.Name, type.Defaults, creation, created).Doubt() : NoSource;
    }

    /// <summary>Why the server may refuse a temporal table's period or history, in a few words; null where it surely takes them, or the table has none.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="table">One of its tables, whose definition is given.</param>
    internal static string? PeriodDoubt(DatabaseModel model, Table table) =>
        table.Creation is { } creation ? new SurelyCreatedTable(model, table, table.Name, table.Defaults, creation, _ => true).OfPeriod() : NoSource;

    /// <summary>Whether the names a table takes in its schema are free.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="table">One of its tables, whose definition is given.</param>
    internal static bool HasFreeNames(DatabaseModel model, Table table) =>
        table.Creation is { } creation && new SurelyCreatedTable(model, table, table.Name, table.Defaults, creation, _ => true).OfNames() is null;

    /// <summary>
    /// Whether the schema <paramref name="named"/> is in is surely there when <paramref name="reader"/>, which names it, is created: it is
    /// <c>dbo</c>, one the project creates, or the reader's own, without which the reader is refused too (2760).
    /// </summary>
    /// <param name="model">The project's model.</param>
    /// <param name="named">An object of the project.</param>
    /// <param name="reader">The module or table that names it; null for a query file, which is in no schema.</param>
    public static bool IsInASchemaThatIsThere(DatabaseModel model, SchemaObject named, SchemaObject? reader)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(named);
        return SchemaIsThere(model, named.Name.Schema, reader?.Name.Schema, named.Span.File);
    }

    private static bool SchemaIsThere(DatabaseModel model, string schema, string? own, string file) =>
        model.Schemas.Where(s => s.OnlyIn is null || s.OnlyIn == file).Select(s => s.Name).Append("dbo").Append(own).OfType<string>().Any(s => model.Names.Compare(s, schema) == NameMatch.Same);

    private string? Doubt() => creation.NotRead ?? (creation.Repeated.Count > 0 ? "a clause written twice" : null) ?? OfColumns() ?? OfIdentity() ?? OfPeriod() ?? OfKeys() ?? OfForeignKeys() ?? OfNames();

    private string? OfColumns()
    {
        if (table.Columns.Count > MostColumns || table.Columns.All(c => c.IsComputed))
            return "its number of columns";
        if (!model.Names.AllDiffer([.. table.Columns.Select(c => c.Name)]))
            return "two columns' names";

        var bytes = RowHeaderBytes + ((table.Columns.Count + 7) / 8);
        var hasLarge = false;
        foreach (var column in table.Columns.Where(c => !c.IsComputed))
        {
            if (column.Type is not { Kind: SqlTypeKind.BuiltIn or SqlTypeKind.Named or SqlTypeKind.Xml, Collection: null } || facts.TypeOf(column) is not { } type)
                return "a column's type";
            if (!facts.TakesItsCollation(column, type))
                return "a column's collation";
            bytes += TableFacts.FixedBytes(type);
            hasLarge |= type.IsMax || type.Family is TypeFamily.LargeObject or TypeFamily.Xml;
        }

        if (bytes > MostRowBytes)
            return "its row's size";
        if (creation.PlacesLargeValues && !hasLarge)
            return "TEXTIMAGE_ON without a large column";
        var versions = table.Columns.Where(c => facts.TypeOf(c)?.Family == TypeFamily.RowVersion).ToList();
        return versions.Count > 1 || versions.Any(c => facts.HasDefault(c.Name)) ? "its rowversion columns" : null;
    }

    private string? OfIdentity()
    {
        var identities = table.Columns.Where(c => c.IsIdentity).ToList();
        if (identities.Count == 0)
            return null;
        if (identities is not [{ Nullability: not DeclaredNullability.Null } column] || creation.Identity is not { } numbers || facts.HasDefault(column.Name))
            return "its identity column";
        return facts.TypeOf(column) is { } type && Fits(numbers, type) ? null : "its identity column";
    }

    /// <summary>Whether an identity column of a type may start and go up by the numbers it says: each within the type's range, and a step other than 0 (2752, 2753).</summary>
    /// <param name="numbers">The numbers.</param>
    /// <param name="type">The column's type.</param>
    internal static bool Fits(IdentityNumbers numbers, ScalarType type)
    {
        return numbers.Increment != 0 && Fits(numbers.Seed) && Fits(numbers.Increment);

        bool Fits(decimal value) => type switch
        {
            { IsInteger: true, Type: { Least: { } least, Greatest: { } greatest } } => ExactDecimal.Of(new BigInteger(value), 0) is var exact && exact >= least && exact <= greatest,
            { IsDecimal: true, Scale: 0, Precision: var digits } => BigInteger.Abs(new BigInteger(value)) < BigInteger.Pow(10, digits),
            _ => false,
        };
    }

    /// <summary>
    /// A temporal table's period and history. The history table is made with it, so its name mustn't be taken, nor its schema missing;
    /// one the project defines itself must match the table column for column, which isn't checked.
    /// </summary>
    private string? OfPeriod()
    {
        if (creation.Period is not { } period)
            return null;
        if (facts.Find(period.Start) is not { } start || facts.Find(period.End) is not { } end || !IsPeriodColumn(start) || !IsPeriodColumn(end) || facts.TypeOf(start) != facts.TypeOf(end))
            return "its period's columns";
        if (creation.Keys.Any(k => k.Columns.Concat(k.Included).Any(c => facts.Find(c) is { } column && (ReferenceEquals(column, start) || ReferenceEquals(column, end)))))
            return "a key over its period's columns";
        if (!period.IsVersioned)
            return null;
        if (!creation.Keys.Any(k => k.Kind == DeclaredKeyKind.PrimaryKey) || creation.ForeignKeys.Any(Acts) || table.Columns.Any(c => facts.TypeOf(c)?.Family is TypeFamily.LargeObject or TypeFamily.RowVersion))
            return "its system versioning";
        return period.History is { } history && (!SchemaIsThere(model, history.Schema, name.Schema, ((Table)table).Span.File) || !IsFree(history) || facts.OwnNames().Any(own => model.Names.Compare(own, history.Name) != NameMatch.Different)) ? "its history table" : null;
    }

    private bool IsPeriodColumn(Column column) => column is { Nullability: not DeclaredNullability.Null, IsComputed: false } && facts.TypeOf(column)?.Type == BuiltInType.DateTime2;

    private string? OfKeys()
    {
        if (creation.Keys.Count > MostKeys || creation.Keys.Count(k => k.Kind == DeclaredKeyKind.PrimaryKey) > 1 || creation.Keys.Count(k => k.Clustered == true) > 1)
            return "two of its keys";

        // Two constraints on one column, or two over the same columns, may be refused as one written twice (8148, 8151).
        var constraints = creation.Keys.Where(k => k.Kind != DeclaredKeyKind.Index).ToList();
        for (var i = 0; i < constraints.Count; i++)
        {
            if (constraints.Skip(i + 1).Any(other => other.Columns.Count == constraints[i].Columns.Count && other.Columns.All(c => constraints[i].Columns.Any(d => model.Names.Compare(c, d) != NameMatch.Different))))
                return "two of its keys";
        }

        return creation.Keys.All(IsTaken) ? null : "a key's columns";
    }

    private bool IsTaken(DeclaredKey key)
    {
        var columns = key.Columns.Select(facts.Find).ToList();
        var included = key.Included.Select(facts.Find).ToList();
        if (columns.Count is 0 or > MostKeyColumns || !model.Names.AllDiffer([.. key.Columns, .. key.Included]))
            return false;
        var bytes = 0;
        foreach (var column in columns)
        {
            if (column is not { IsComputed: false } || facts.TypeOf(column) is not { } type || !TableFacts.IsKeyType(type))
                return false;
            if (key.Kind == DeclaredKeyKind.PrimaryKey && column.Nullability == DeclaredNullability.Null)
                return false;
            bytes += TableFacts.FixedBytes(type);
        }

        // A primary key that says neither is clustered, where the table has no other clustered key.
        var clustered = key.Clustered ?? (key.Kind == DeclaredKeyKind.PrimaryKey);
        return bytes <= (clustered ? MostClusteredKeyBytes : MostKeyBytes)
            && included.All(c => c is { IsComputed: false } && facts.TypeOf(c) is { } type && (TableFacts.IsKeyType(type) || type is { IsMax: true }));
    }

    private static bool Acts(ForeignKey key) => key.OnDelete != ForeignKeyAction.None || key.OnUpdate != ForeignKeyAction.None;

    private string? OfForeignKeys()
    {
        if (creation.ForeignKeys.Count > MostKeys || !HaveSeparatePaths([.. creation.ForeignKeys.Where(Acts)]))
            return "a foreign key's actions";
        return creation.ForeignKeys.All(IsTaken) ? null : "a foreign key";
    }

    /// <summary>
    /// Whether no table's rows reach this one's through two of its foreign keys' actions, which the server refuses (1785): the tables each
    /// reaches back through the project's actions, an <c>ALTER TABLE</c>'s too, share none. A name counts whatever its schema, since it may
    /// be written without one.
    /// </summary>
    private bool HaveSeparatePaths(IReadOnlyList<ForeignKey> acting)
    {
        if (acting.Count < 2)
            return true;
        var reached = new List<string>();
        foreach (var key in acting)
        {
            var path = new List<string> { key.Referenced.Name };
            for (var i = 0; i < path.Count; i++)
            {
                foreach (var next in model.CascadingKeys.Where(c => facts.MayBe(c.Referencing.Name, path[i])).Select(c => c.Referenced.Name).Where(n => !path.Any(p => facts.MayBe(p, n))).ToList())
                    path.Add(next);
            }

            if (path.Any(p => reached.Any(r => facts.MayBe(r, p)) || facts.MayBe(p, name.Name)))
                return false;
            reached.AddRange(path);
        }

        return true;
    }

    /// <summary>
    /// Whether a foreign key is one the server takes: to a key its table declares in its own <c>CREATE TABLE</c>, over the same columns in
    /// the same order, each of its own column's type, length and collation. A key an <c>ALTER TABLE</c> or <c>CREATE INDEX</c> adds may
    /// not be there yet.
    /// </summary>
    private bool IsTaken(ForeignKey key)
    {
        if (facts.Referenced(key) is not { Creation: { } declared } referenced)
            return false;
        var primary = declared.Keys.FirstOrDefault(k => k.Kind == DeclaredKeyKind.PrimaryKey);
        var target = key.ReferencedColumns.Count == 0 ? primary : declared.Keys.FirstOrDefault(k => k.IsUnique && facts.AreSame(k.Columns, key.ReferencedColumns));
        if (target is null || target.Columns.Count != key.Columns.Count || !model.Names.AllDiffer(key.Columns))
            return false;

        // A key whose index is disabled or dropped can't be referenced (1776), and which runs first isn't known. A package that doesn't say whether
        // its index is enabled gives the key's own place, and creates it enabled.
        if (referenced.UniqueKeys.Any(k => k.DisabledAt is { } disabled && disabled != k.At))
            return false;
        if (Acts(key) && (ReferenceEquals(referenced, table) || key.Columns.Any(c => facts.Find(c) is { IsIdentity: true })))
            return false;

        for (var i = 0; i < key.Columns.Count; i++)
        {
            if (facts.Find(key.Columns[i]) is not { IsComputed: false } own || facts.Find(referenced, target.Columns[i]) is not { IsComputed: false } other)
                return false;
            if (facts.TypeOf(own) is not { } type || type != facts.TypeOf(other) || type.Family == TypeFamily.RowVersion || (type.IsString && !facts.HaveOneCollation(own, other)))
                return false;
            if (!new[] { key.OnDelete, key.OnUpdate }.All(a => a is ForeignKeyAction.None or ForeignKeyAction.Cascade || (a == ForeignKeyAction.SetNull && own.Nullability == DeclaredNullability.Null)))
                return false;
        }

        return true;
    }

    /// <summary>
    /// A schema's tables, constraints and other objects share one set of names, which the table's own and its constraints' must not be in
    /// already; its indexes' names must differ from its constraints' and each other's, and from any object's of the schema.
    /// </summary>
    private string? OfNames()
    {
        var indexes = creation.Keys.Where(k => k.Kind == DeclaredKeyKind.Index).Select(k => k.Name).OfType<string>().ToList();
        if (facts.HasNameInDoubt())
            return "one of its names";
        if (table is not Table)
            return model.Names.AllDiffer(indexes) ? null : "two of its names";
        string[] own = [.. facts.OwnNames(), .. indexes];
        if (own.Any(n => n.StartsWith('#')) || !model.Names.AllDiffer(own))
            return "two of its names";
        return own.All(n => IsFree(new ObjectName(name.Schema, n))) ? null : "a name something else has";
    }

    private bool IsFree(ObjectName wanted) => IsFree(model, wanted, table as Table);

    /// <summary>Whether no object of the project but <paramref name="itself"/>, nor a constraint of another table, has the name.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="wanted">The name.</param>
    /// <param name="itself">The object that has it.</param>
    public static bool IsFree(DatabaseModel model, ObjectName wanted, SchemaObject? itself)
    {
        ArgumentNullException.ThrowIfNull(model);
        var others = model.Tables.Where(t => !ReferenceEquals(t, itself)).ToList();
        return Objects().Concat(others.SelectMany(Names)).Concat(model.OtherNames)
            .All(o => model.Names.Compare(o.Name, wanted.Name) == NameMatch.Different || model.Names.Compare(o.Schema, wanted.Schema) == NameMatch.Different);

        IEnumerable<ObjectName> Objects() =>
            others.Concat<SchemaObject>(model.Views).Concat(model.Procedures).Concat(model.Functions).Concat(model.Synonyms).Concat(model.Sequences).Concat(model.Triggers).Where(o => !ReferenceEquals(o, itself)).Select(o => o.Name);
    }

    /// <summary>The names <paramref name="other"/>'s definition gives its constraints, and its history table's.</summary>
    private static IEnumerable<ObjectName> Names(Table other)
    {
        var constraints = other.Checks.Select(c => c.Name).Concat(other.UniqueKeys.Select(k => k.Name));
        if (other.Creation is { } declared)
        {
            constraints = constraints.Concat(declared.ConstraintNames.Select(n => n.Name)).Concat(declared.ForeignKeys.Select(k => k.Name));
            if (declared.Period?.History is { } history)
                yield return history;
        }

        foreach (var name in constraints.OfType<string>())
            yield return new ObjectName(other.Name.Schema, name);
    }

    /// <summary>Whether a type's length, precision and scale are ones the server takes.</summary>
    /// <param name="type">A type, as declared.</param>
    public static bool HasValidArguments(ScalarType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Type.Arguments switch
        {
            TypeArgumentKind.Length => type.IsMax || (type.Length >= 1 && type.Length <= type.Type.MostLength),
            TypeArgumentKind.PrecisionAndScale => type.Precision is >= 1 and <= MostDecimalDigits && type.Scale >= 0 && type.Scale <= type.Precision,
            TypeArgumentKind.FractionalSeconds => type.Precision is >= 0 and <= MostFractionalSeconds,
            TypeArgumentKind.Dimensions => type.Precision is >= 1 and <= MostVectorDimensions,
            _ => true,
        };
    }
}

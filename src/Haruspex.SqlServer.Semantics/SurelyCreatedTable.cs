using System.Numerics;
using Haruspex.Collections;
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
    private readonly IReadOnlyList<ColumnDefault> defaults;
    private readonly TableCreation creation;
    private readonly Func<SchemaObject, bool> created;

    private SurelyCreatedTable(DatabaseModel model, ITable table, ObjectName name, IReadOnlyList<ColumnDefault> defaults, TableCreation creation, Func<SchemaObject, bool> created)
    {
        this.model = model;
        this.table = table;
        this.name = name;
        this.defaults = defaults;
        this.creation = creation;
        this.created = created;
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

    private string? Doubt() => creation.NotRead ?? OfColumns() ?? OfIdentity() ?? OfPeriod() ?? OfKeys() ?? OfForeignKeys() ?? OfNames();

    private string? OfColumns()
    {
        if (table.Columns.Count > MostColumns || table.Columns.All(c => c.IsComputed))
            return "its number of columns";
        if (!AllDiffer([.. table.Columns.Select(c => c.Name)]))
            return "two columns' names";

        var bytes = RowHeaderBytes + ((table.Columns.Count + 7) / 8);
        var hasLarge = false;
        foreach (var column in table.Columns.Where(c => !c.IsComputed))
        {
            if (column.Type is not { Kind: SqlTypeKind.BuiltIn or SqlTypeKind.Named or SqlTypeKind.Xml, Collection: null } || TypeOf(column) is not { } type)
                return "a column's type";
            if (!TakesItsCollation(column, type))
                return "a column's collation";
            bytes += FixedBytes(type);
            hasLarge |= type.IsMax || type.Family is TypeFamily.LargeObject or TypeFamily.Xml;
        }

        if (bytes > MostRowBytes)
            return "its row's size";
        if (creation.PlacesLargeValues && !hasLarge)
            return "TEXTIMAGE_ON without a large column";
        var versions = table.Columns.Where(c => TypeOf(c)?.Family == TypeFamily.RowVersion).ToList();
        return versions.Count > 1 || versions.Any(c => HasDefault(c.Name)) ? "its rowversion columns" : null;
    }

    private string? OfIdentity()
    {
        var identities = table.Columns.Where(c => c.IsIdentity).ToList();
        if (identities.Count == 0)
            return null;
        if (identities is not [{ Nullability: not DeclaredNullability.Null } column] || creation.Identity is not { } numbers || HasDefault(column.Name) || numbers.Increment == 0)
            return "its identity column";
        bool Fits(decimal value) => TypeOf(column) switch
        {
            { IsInteger: true, Type: { Least: { } least, Greatest: { } greatest } } => ExactDecimal.Of(new BigInteger(value), 0) is var exact && exact >= least && exact <= greatest,
            { IsDecimal: true, Scale: 0, Precision: var digits } => BigInteger.Abs(new BigInteger(value)) < BigInteger.Pow(10, digits),
            _ => false,
        };
        return Fits(numbers.Seed) && Fits(numbers.Increment) ? null : "its identity column";
    }

    /// <summary>
    /// A temporal table's period and history. The history table is made with it, so its name mustn't be taken, nor its schema missing;
    /// one the project defines itself must match the table column for column, which isn't checked.
    /// </summary>
    private string? OfPeriod()
    {
        if (creation.Period is not { } period)
            return null;
        if (Find(period.Start) is not { } start || Find(period.End) is not { } end || !IsPeriodColumn(start) || !IsPeriodColumn(end) || TypeOf(start) != TypeOf(end))
            return "its period's columns";
        if (creation.Keys.Any(k => k.Columns.Concat(k.Included).Any(c => Find(c) is { } column && (ReferenceEquals(column, start) || ReferenceEquals(column, end)))))
            return "a key over its period's columns";
        if (!period.IsVersioned)
            return null;
        if (!creation.Keys.Any(k => k.Kind == DeclaredKeyKind.PrimaryKey) || creation.ForeignKeys.Any(Acts) || table.Columns.Any(c => TypeOf(c)?.Family is TypeFamily.LargeObject or TypeFamily.RowVersion))
            return "its system versioning";
        return period.History is { } history && (!SchemaIsThere(model, history.Schema, name.Schema, ((Table)table).Span.File) || !IsFree(history) || OwnNames().Any(own => model.Names.Compare(own, history.Name) != NameMatch.Different)) ? "its history table" : null;
    }

    private bool IsPeriodColumn(Column column) => column is { Nullability: not DeclaredNullability.Null, IsComputed: false } && TypeOf(column)?.Type == BuiltInType.DateTime2;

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
        var columns = key.Columns.Select(Find).ToList();
        var included = key.Included.Select(Find).ToList();
        if (columns.Count is 0 or > MostKeyColumns || !AllDiffer([.. key.Columns, .. key.Included]))
            return false;
        var bytes = 0;
        foreach (var column in columns)
        {
            if (column is not { IsComputed: false } || TypeOf(column) is not { } type || !IsKeyType(type))
                return false;
            if (key.Kind == DeclaredKeyKind.PrimaryKey && column.Nullability == DeclaredNullability.Null)
                return false;
            bytes += FixedBytes(type);
        }

        // A primary key that says neither is clustered, where the table has no other clustered key.
        var clustered = key.Clustered ?? (key.Kind == DeclaredKeyKind.PrimaryKey);
        return bytes <= (clustered ? MostClusteredKeyBytes : MostKeyBytes)
            && included.All(c => c is { IsComputed: false } && TypeOf(c) is { } type && (IsKeyType(type) || type is { IsMax: true }));
    }

    private static bool IsKeyType(ScalarType type) =>
        !type.IsMax && (type.Type == BuiltInType.HierarchyId || type.Family is not (TypeFamily.LargeObject or TypeFamily.Xml or TypeFamily.Json or TypeFamily.Vector or TypeFamily.Clr));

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
                foreach (var next in model.CascadingKeys.Where(c => MayBe(c.Referencing.Name, path[i])).Select(c => c.Referenced.Name).Where(n => !path.Any(p => MayBe(p, n))).ToList())
                    path.Add(next);
            }

            if (path.Any(p => reached.Any(r => MayBe(r, p)) || MayBe(p, name.Name)))
                return false;
            reached.AddRange(path);
        }

        return true;
    }

    private bool MayBe(string one, string other) => model.Names.Compare(one, other) != NameMatch.Different;

    /// <summary>
    /// Whether a foreign key is one the server takes: to a key its table declares in its own <c>CREATE TABLE</c>, over the same columns in
    /// the same order, each of its own column's type, length and collation. A key an <c>ALTER TABLE</c> or <c>CREATE INDEX</c> adds may
    /// not be there yet.
    /// </summary>
    private bool IsTaken(ForeignKey key)
    {
        if (Referenced(key) is not { Creation: { } declared } referenced)
            return false;
        var primary = declared.Keys.FirstOrDefault(k => k.Kind == DeclaredKeyKind.PrimaryKey);
        var target = key.ReferencedColumns.Count == 0 ? primary : declared.Keys.FirstOrDefault(k => k.IsUnique && AreSame(k.Columns, key.ReferencedColumns));
        if (target is null || target.Columns.Count != key.Columns.Count || !AllDiffer(key.Columns))
            return false;

        // A key whose index is disabled or dropped can't be referenced (1776), and which runs first isn't known. A package that doesn't say whether
        // its index is enabled gives the key's own place, and creates it enabled.
        if (referenced.UniqueKeys.Any(k => k.DisabledAt is { } disabled && disabled != k.At))
            return false;
        if (Acts(key) && (ReferenceEquals(referenced, table) || key.Columns.Any(c => Find(c) is { IsIdentity: true })))
            return false;

        for (var i = 0; i < key.Columns.Count; i++)
        {
            if (Find(key.Columns[i]) is not { IsComputed: false } own || Find(referenced, target.Columns[i]) is not { IsComputed: false } other)
                return false;
            if (TypeOf(own) is not { } type || type != TypeOf(other) || type.Family == TypeFamily.RowVersion || (type.IsString && !HaveOneCollation(own, other)))
                return false;
            if (!new[] { key.OnDelete, key.OnUpdate }.All(a => a is ForeignKeyAction.None or ForeignKeyAction.Cascade || (a == ForeignKeyAction.SetNull && own.Nullability == DeclaredNullability.Null)))
                return false;
        }

        return true;
    }

    /// <summary>The project's table a foreign key references, where it is surely that one and there before this one; or this one itself.</summary>
    private Table? Referenced(ForeignKey key)
    {
        if (model.FindTable(key.Referenced) is not { } referenced)
            return null;
        if (!key.IsQualified && model.Tables.Any(t => !ReferenceEquals(t, referenced) && model.Names.Compare(t.Name.Name, referenced.Name.Name) != NameMatch.Different))
            return null;
        if (ReferenceEquals(referenced, table))
            return referenced;
        return model.FindTableRedefinition(referenced.Name) is null && model.FindReadable(referenced.Name) is null && model.Replaced(NameSet.Objects, referenced.Name) is null && created(referenced)
            ? referenced
            : null;
    }

    private bool AreSame(EquatableArray<string> one, EquatableArray<string> other) =>
        one.Count == other.Count && one.Zip(other).All(p => model.Names.Compare(p.First, p.Second) == NameMatch.Same);

    /// <summary>
    /// A schema's tables, constraints and other objects share one set of names, which the table's own and its constraints' must not be in
    /// already; its indexes' names must differ from its constraints' and each other's, and from any object's of the schema.
    /// </summary>
    private string? OfNames()
    {
        var indexes = creation.Keys.Where(k => k.Kind == DeclaredKeyKind.Index).Select(k => k.Name).OfType<string>().ToList();
        if (table is not Table)
            return AllDiffer(indexes) ? null : "two of its names";
        string[] own = [.. OwnNames(), .. indexes];
        if (own.Any(n => n.StartsWith('#')) || !AllDiffer(own))
            return "two of its names";
        return own.All(n => IsFree(new ObjectName(name.Schema, n))) ? null : "a name something else has";
    }

    /// <summary>The names the table takes in its schema: its own and its constraints'.</summary>
    private IEnumerable<string> OwnNames() =>
        creation.ConstraintNames
            .Concat(creation.Keys.Where(k => k.Kind != DeclaredKeyKind.Index).Select(k => k.Name))
            .Concat(creation.ForeignKeys.Select(k => k.Name))
            .OfType<string>()
            .Prepend(name.Name);

    private bool IsFree(ObjectName wanted) => IsFree(model, wanted, table as Table);

    /// <summary>Whether no object of the project but <paramref name="itself"/>, nor a constraint of another table, has the name.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="wanted">The name.</param>
    /// <param name="itself">The object that has it.</param>
    internal static bool IsFree(DatabaseModel model, ObjectName wanted, SchemaObject? itself)
    {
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
            constraints = constraints.Concat(declared.ConstraintNames).Concat(declared.ForeignKeys.Select(k => k.Name));
            if (declared.Period?.History is { } history)
                yield return history;
        }

        foreach (var name in constraints.OfType<string>())
            yield return new ObjectName(other.Name.Schema, name);
    }

    private bool HasDefault(string column) => defaults.Any(d => NameComparison.Folds(d.Column, column));

    private Column? Find(string name) => Find(table, name);

    private Column? Find(ITable of, string name) => of.Columns.FirstOrDefault(c => model.Names.Compare(c.Name, name) == NameMatch.Same);

    private bool AllDiffer(IReadOnlyList<string> names)
    {
        // Names that fold together may be one, so they needn't be compared by the collation, which is slow for a wide table.
        if (names.Distinct(NameComparison.Folded).Count() != names.Count)
            return false;
        for (var i = 0; i < names.Count; i++)
        {
            for (var j = i + 1; j < names.Count; j++)
            {
                if (model.Names.Compare(names[i], names[j]) != NameMatch.Different)
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The built-in type a stored column has, with arguments the server takes; null for any other. An alias type named without its schema
    /// is looked for in the creator's default schema and then in <c>dbo</c>, so it is found only in <c>dbo</c>, and only where no other
    /// schema has one of its name.
    /// </summary>
    private ScalarType? TypeOf(Column column)
    {
        if (column.Type is not { } written || (written.Kind == SqlTypeKind.Named && written.Arguments.Count > 0))
            return null;
        if (BuiltInType.Of(written) is { Family: TypeFamily.Clr } system)
            return written.Schema is null && model.UserTypes.Any(t => model.Names.Compare(t.Name.Name, written.Name) != NameMatch.Different) ? null : ScalarType.Of(system);
        if (written is { Kind: SqlTypeKind.Named, Schema: null } && BuiltInType.SystemAlias(written) is null && model.FindUserType(new ObjectName("dbo", written.Name)) is null)
            return null;
        if (written.Kind == SqlTypeKind.Named && SchemaRules.FindUserType(model, written) is { } alias && !created(alias))
            return null;
        return SchemaRules.ResolveType(model, written)?.Scalar is { } type && HasValidArguments(type) ? type : null;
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

    private bool TakesItsCollation(Column column, ScalarType type)
    {
        if (type.Type == BuiltInType.Text || type.Type == BuiltInType.NText)
        {
            return (Named(column) ?? model.DefaultCollation) is { } own && CollationCatalogue.IsKnown(own)
                && CollationCatalogue.CodePage(own) is not (null or CollationCatalogue.Utf8 or CollationCatalogue.UnicodeOnly)
                && !CollationCatalogue.ReadsSupplementaryCharacters(own);
        }

        if (column.Collation is null)
            return true;

        // An alias type takes no COLLATE (452), and sysname, which is the system's own, does.
        if (column.Type is { Kind: SqlTypeKind.Named } alias && BuiltInType.SystemAlias(alias) is null)
            return false;

        // A collation of Unicode alone (Hindi_100_CI_AS) has no code page for char and varchar to be kept in (459).
        return type.IsString && (Named(column) is not { } named || (CollationCatalogue.IsKnown(named) && (type.IsNational || CollationCatalogue.CodePage(named) is not (null or CollationCatalogue.UnicodeOnly))));
    }

    /// <summary>The collation a column names; null where it takes the database's, which <c>COLLATE database_default</c> says too.</summary>
    private static string? Named(Column column) => string.Equals(column.Collation, "database_default", StringComparison.OrdinalIgnoreCase) ? null : column.Collation;

    private bool HaveOneCollation(Column one, Column other) =>
        string.Equals(Named(one) ?? model.DefaultCollation, Named(other) ?? model.DefaultCollation, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The bytes a type takes in every row, or none where they vary. A bit takes an eighth of what is counted here, and a vector may take
    /// less, which only doubts a table it needn't.
    /// </summary>
    private static int FixedBytes(ScalarType type) => type.Family switch
    {
        _ when type.IsVarying || type.IsMax => 0,
        TypeFamily.String => type.IsNational ? type.Length * 2 : type.Length,
        TypeFamily.Binary => type.Length,
        TypeFamily.Bit => 1,
        TypeFamily.Integer => type.Type == BuiltInType.TinyInt ? 1 : type.Type == BuiltInType.SmallInt ? 2 : type.Type == BuiltInType.Int ? 4 : 8,
        TypeFamily.Decimal => type.Precision <= 9 ? 5 : type.Precision <= 19 ? 9 : type.Precision <= 28 ? 13 : 17,
        TypeFamily.Money => type.Type == BuiltInType.SmallMoney ? 4 : 8,
        TypeFamily.Approximate => type.Type == BuiltInType.Real ? 4 : 8,
        TypeFamily.DateAndTime => type.Type == BuiltInType.DateTimeOffset ? 10 : 8,
        TypeFamily.Uuid => 16,
        TypeFamily.RowVersion => SchemaRules.RowVersionBytes,
        TypeFamily.Vector => 8 + (4 * type.Precision),
        _ => 0,
    };
}

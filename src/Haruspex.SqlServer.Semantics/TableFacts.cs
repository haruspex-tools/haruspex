using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// What a table's definition says, read by the project's rules: each column's built-in type, the column and the table a name is, and the sizes and
/// collations that decide whether SQL Server creates the table (<see cref="SurelyCreatedTable"/>) or refuses it (<see cref="RefusedTable"/>).
/// </summary>
/// <param name="model">The project's model.</param>
/// <param name="names">How the table's names are compared: a table variable's by the server's collation.</param>
/// <param name="table">The table, table type or table variable.</param>
/// <param name="name">Its name.</param>
/// <param name="defaults">Its columns' <c>DEFAULT</c>s.</param>
/// <param name="creation">What else its definition declares.</param>
/// <param name="created">Whether SQL Server surely creates a type or table this one names, before it.</param>
internal sealed class TableFacts(DatabaseModel model, NameComparison names, ITable table, string name, IReadOnlyList<ColumnDefault> defaults, TableCreation creation, Func<SchemaObject, bool> created)
{
    /// <summary>Whether a column is declared of a built-in type, whatever arguments it has.</summary>
    public static bool IsOf(Column column, BuiltInType type) => column.Type is { } written && BuiltInType.Of(written) == type;

    /// <summary>Whether a key may be over a column of the type (1919).</summary>
    public static bool IsKeyType(ScalarType type) =>
        !type.IsMax && (type.Type == BuiltInType.HierarchyId || type.Family is not (TypeFamily.LargeObject or TypeFamily.Xml or TypeFamily.Json or TypeFamily.Vector or TypeFamily.Clr));

    /// <summary>Whether two names may be one.</summary>
    public bool MayBe(string one, string other) => names.Compare(one, other) != NameMatch.Different;

    /// <summary>The project's table a foreign key references, where it is surely that one and there before this one; or this one itself.</summary>
    public Table? Referenced(ForeignKey key)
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

    /// <summary>Whether two lists name the same columns, in the same order.</summary>
    public bool AreSame(EquatableArray<string> one, EquatableArray<string> other) =>
        one.Count == other.Count && one.Zip(other).All(p => names.Compare(p.First, p.Second) == NameMatch.Same);

    /// <summary>Whether the table, a column, a constraint or an index has a name the server may not take as it is written (<see cref="NamesInDoubt"/>).</summary>
    public bool HasNameInDoubt() =>
        table.Columns.Select(c => c.Name).Concat(OwnNames()).Concat(creation.Keys.Select(k => k.Name).OfType<string>()).Any(NamesInDoubt.Holds);

    /// <summary>The names the table takes in its schema: its own and its constraints'.</summary>
    public IEnumerable<string> OwnNames() =>
        creation.ConstraintNames.Select(n => n.Name)
            .Concat(creation.Keys.Where(k => k.Kind != DeclaredKeyKind.Index).Select(k => k.Name))
            .Concat(creation.ForeignKeys.Select(k => k.Name))
            .OfType<string>()
            .Prepend(name);

    /// <summary>Whether a column has a <c>DEFAULT</c>.</summary>
    public bool HasDefault(string column) => defaults.Any(d => NameComparison.Folds(d.Column, column));

    /// <summary>The table's column that surely has the name, or null.</summary>
    public Column? Find(string name) => Find(table, name);

    /// <summary>The column of a table that surely has the name, or null.</summary>
    public Column? Find(ITable of, string name) => of.Columns.FirstOrDefault(c => names.Compare(c.Name, name) == NameMatch.Same);

    /// <summary>
    /// The built-in type a stored column has, with arguments the server takes; null for any other. An alias type named without its schema
    /// is looked for in the creator's default schema and then in <c>dbo</c>, so it is found only in <c>dbo</c>, and only where no other
    /// schema has one of its name.
    /// </summary>
    public ScalarType? TypeOf(Column column)
    {
        if (column.Type is not { } written || (written.Kind == SqlTypeKind.Named && written.Arguments.Count > 0))
            return null;
        if (BuiltInType.Of(written) is { Family: TypeFamily.Clr } system)
            return written.Schema is null && model.UserTypes.Any(t => model.Names.Compare(t.Name.Name, written.Name) != NameMatch.Different) ? null : ScalarType.Of(system);
        if (written is { Kind: SqlTypeKind.Named, Schema: null } && BuiltInType.SystemAlias(written) is null && model.FindUserType(new ObjectName("dbo", written.Name)) is null)
            return null;
        if (written.Kind == SqlTypeKind.Named && SchemaRules.FindUserType(model, written) is { } alias && !created(alias))
            return null;
        return SchemaRules.ResolveType(model, written)?.Scalar is { } type && SurelyCreatedTable.HasValidArguments(type) ? type : null;
    }

    /// <summary>Whether the server takes the <c>COLLATE</c> a column of the type has, or none.</summary>
    public bool TakesItsCollation(Column column, ScalarType type)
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

    /// <summary>Whether two columns' strings have one collation.</summary>
    public bool HaveOneCollation(Column one, Column other) =>
        string.Equals(Named(one) ?? model.DefaultCollation, Named(other) ?? model.DefaultCollation, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The bytes a type takes in every row, or none where they vary (observed at the edge of what a key and a row may hold). A bit takes an
    /// eighth of what is counted here, and a vector may take less, which only doubts a table it needn't.
    /// </summary>
    public static int FixedBytes(ScalarType type) => type.Family switch
    {
        _ when type.IsVarying || type.IsMax => 0,
        TypeFamily.String => type.IsNational ? type.Length * 2 : type.Length,
        TypeFamily.Binary => type.Length,
        TypeFamily.Bit => 1,
        TypeFamily.Integer => type.Type == BuiltInType.TinyInt ? 1 : type.Type == BuiltInType.SmallInt ? 2 : type.Type == BuiltInType.Int ? 4 : 8,
        TypeFamily.Decimal => type.Precision <= 9 ? 5 : type.Precision <= 19 ? 9 : type.Precision <= 28 ? 13 : 17,
        TypeFamily.Money => type.Type == BuiltInType.SmallMoney ? 4 : 8,
        TypeFamily.Approximate => type.Type == BuiltInType.Real ? 4 : 8,
        TypeFamily.DateAndTime => DateBytes(type),
        TypeFamily.Uuid => 16,
        TypeFamily.RowVersion => SchemaRules.RowVersionBytes,
        TypeFamily.Vector => 8 + (4 * type.Precision),
        _ => 0,
    };

    private static int DateBytes(ScalarType type)
    {
        var ofFraction = type.Precision <= 2 ? 0 : type.Precision <= 4 ? 1 : 2;
        if (type.Type == BuiltInType.Date)
            return 3;
        if (type.Type == BuiltInType.SmallDateTime)
            return 4;
        if (type.Type == BuiltInType.DateTime)
            return 8;
        return ofFraction + (type.Type == BuiltInType.Time ? 3 : type.Type == BuiltInType.DateTime2 ? 6 : 8);
    }
}

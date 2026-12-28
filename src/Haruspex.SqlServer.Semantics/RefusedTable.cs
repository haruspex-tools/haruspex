using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Why SQL Server surely refuses a table, table type or table variable, by what its definition declares: the error it gives first
/// (observed: <c>RefusedTableObservationTests</c>, over each fault alone and beside each other one).
/// </summary>
/// <remarks>
/// <para>
/// <b>The order.</b> The server goes through a definition in stages, and a fault of an earlier one is reported whatever stands before it in the
/// text: a column that says <c>NULL</c> or <c>NOT NULL</c> twice; constraints written twice, clustered twice or of one name, and a foreign key's
/// number of columns; each column's name and type; the computed columns; each key's columns; the <c>CHECK</c>s, <c>DEFAULT</c>s and foreign keys' own
/// columns; the row's size; for each key, the columns it only includes and then its size; and the foreign keys against the tables they reference. Within a stage the first in the text
/// is reported, but for keys: the clustered one, and then the last.
/// </para>
/// <para>
/// <b>What is said.</b> Only a fault that is sure. Where a stage may hold one that isn't modelled (a clause haruspex doesn't read, a type or a
/// referenced table the project doesn't surely create), the stages after it are not looked at, since the server may report that one. A
/// computed column, <c>CHECK</c> or <c>DEFAULT</c> that isn't surely accepted and has no refusal known may be refused as the text is parsed, before every stage, so then nothing but another expression's fault is said. An
/// expression's own fault, which the caller finds, is given even so: the table is refused for it all the same.
/// </para>
/// </remarks>
public sealed class RefusedTable
{
    private const int MostColumns = 1024;
    private const int MostRowBytes = 8060;
    private const int RowHeaderBytes = 6;
    private const int MostKeyColumns = 32;
    private const int MostClusteredKeyBytes = 900;
    private const int MostKeyBytes = 1700;
    private const int MostDecimalDigits = 38;
    private const int MostMantissaBits = 53;

    /// <summary>The greatest precision the error was observed for. One far past it is no precision to the server (131).</summary>
    internal const int MostObservedPrecision = 1000;

    private readonly DatabaseModel model;
    private readonly NameComparison names;
    private readonly ITable table;
    private readonly string shown;
    private readonly TableCreation creation;
    private readonly TableFacts facts;
    private readonly IReadOnlyList<ColumnDefault> defaults;
    private readonly PlacedRefusal? expression;
    private readonly bool ofComputed;

    private RefusedTable(DatabaseModel model, NameComparison names, ITable table, string shown, TableCreation creation, PlacedRefusal? expression, bool ofComputed, Func<SchemaObject, bool> created)
    {
        this.model = model;
        this.names = names;
        this.table = table;
        this.shown = shown;
        this.creation = creation;
        this.expression = expression;
        this.ofComputed = ofComputed;
        defaults = table switch
        {
            Table permanent => permanent.Defaults,
            TableType type => type.Defaults,
            _ => [.. table.Columns.SelectMany(c => c.Default is { } value ? [new ColumnDefault(c.Name, value)] : Array.Empty<ColumnDefault>())],
        };
        facts = new TableFacts(model, names, table, (table as SchemaObject)?.Name.Name ?? "", defaults, creation, created);
    }

    /// <summary>What a stage finds: a refusal, or, with none, a fault the server may give there that isn't modelled.</summary>
    private readonly record struct Fault(ModuleRefusal? Why)
    {
        /// <summary>Whether the server gives another error than an expression's own, so that isn't said either.</summary>
        public bool IsOther { get; init; }
    }

    private static readonly Fault Unsaid = new(null);

    /// <summary>The first refusal of <paramref name="table"/>, or null.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="names">How the table's names are compared: a table variable's by the server's collation.</param>
    /// <param name="table">A table or table type of the project, or a table variable.</param>
    /// <param name="shown">What the refusal calls it: <c>it</c>, or <c>the table variable @t</c>.</param>
    /// <param name="expression">The first refusal of what its computed columns, <c>CHECK</c>s and <c>DEFAULT</c>s say, or null.</param>
    /// <param name="ofComputed">Whether that is a computed column's.</param>
    /// <param name="mayHoldAnother">Whether another expression may be refused for what isn't modelled: many such are refused as the text is parsed, before every fault here.</param>
    /// <param name="created">Whether SQL Server surely creates a type or table it names, before it.</param>
    public static ModuleRefusal? Of(DatabaseModel model, NameComparison names, ITable table, string shown, PlacedRefusal? expression, bool ofComputed, Func<bool> mayHoldAnother, Func<SchemaObject, bool> created)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(mayHoldAnother);
        ArgumentNullException.ThrowIfNull(created);
        var creation = table switch
        {
            Table permanent => permanent.Creation,
            TableType type => type.Creation,
            DeclaredTable { Type: null } declared => declared.Creation,
            _ => null,
        };
        if (creation is null || !ModuleRefusal.ObservedAt(model.CompatibilityLevel))
            return expression?.Why;
        var first = new RefusedTable(model, names, table, shown, creation, expression, ofComputed, created).First();
        if (first is { IsOther: true })
            return null;
        if (first?.Why is not { } why)
            return expression?.Why;
        return why != expression?.Why && mayHoldAnother() ? null : why;
    }

    private Fault? First() =>
        BeforeAll() ?? Unread() ?? Nullability() ?? Constraints() ?? Columns() ?? Expression(computed: true) ?? Keys(OfColumns) ?? Contents() ?? Names() ?? Row() ?? Keys(OfSize) ?? ForeignKeys();

    private Fault Refused(string what, int error, string remedy) =>
        new(new ModuleRefusal(string.Create(CultureInfo.InvariantCulture, $"{shown} {what}, which SQL Server refuses (error {error})"), remedy));

    /// <summary>
    /// What is refused before anything else and isn't named here: a length or number of digits past its range (131, 183, 2717), a <c>DEFAULT</c> that reads a
    /// column (128), a collation the server doesn't have (448), one of a <c>decimal</c> with two arguments (156), and a name or a
    /// call it doesn't read as written (102, 156, 4145).
    /// </summary>
    private Fault? BeforeAll() =>
        table.Columns.Any(c => c is { IsComputed: false, Type.Kind: SqlTypeKind.BuiltIn } && facts.TypeOf(c) is null && !IsPastItsPrecision(c.Type)) || defaults.Any(d => Reads.AColumn(d.Expression))
        || Written().Any(Reads.AQuotedCall) || facts.HasNameInDoubt()
        || table.Columns.Any(c => c is { Collation: not null, Type.Arguments.Count: 2 })
        || table.Columns.Any(c => c.Collation is { } name && !name.Equals("database_default", StringComparison.OrdinalIgnoreCase) && !CollationCatalogue.IsKnown(name))
            ? Unsaid with { IsOther = true }
            : null;

    /// <summary>Every expression of the definition.</summary>
    private IEnumerable<TSqlFragment> Written() =>
        table.Columns.Select(c => c.ComputedExpression).OfType<TSqlFragment>().Concat(defaults.Select(d => d.Expression)).Concat(table.Checks.Select(c => c.Expression));

    /// <summary>Finds what is no part of the expression it stands in to the server.</summary>
    private sealed class Reads : TSqlFragmentVisitor
    {
        private bool column;
        private bool quotedCall;

        public static bool AColumn(TSqlFragment expression) => In(expression).column;

        /// <summary>Whether it calls a built-in function by a name in brackets or quotes.</summary>
        public static bool AQuotedCall(TSqlFragment expression) => In(expression).quotedCall;

        private static Reads In(TSqlFragment expression)
        {
            var finder = new Reads();
            expression.Accept(finder);
            return finder;
        }

        public override void Visit(ColumnReferenceExpression node) => column = true;

        public override void Visit(FunctionCall node) => quotedCall |= node is { CallTarget: null, FunctionName.QuoteType: not QuoteType.NotQuoted };
    }

    /// <summary>What may be refused before anything else is looked at: a clause that isn't read, and the like.</summary>
    private Fault? Unread() =>
        creation.NotRead is not null || creation.PlacesLargeValues || table.Columns.Count > MostColumns || table.Columns.All(c => c.IsComputed)
        || creation.Keys.Any(k => k.Columns.Count is 0 or > MostKeyColumns)
        || (creation.Period is not null && (table is not Table temporal || SurelyCreatedTable.PeriodDoubt(model, temporal) is not null))
            ? Unsaid
            : null;

    private Fault? Nullability() =>
        creation.Repeated.FirstOrDefault(r => r.Clause == RepeatedClause.Nullability) is { } twice
            ? Refused($"says NULL or NOT NULL twice of the column {twice.Column}", 8150, "keep one")
            : null;

    // ---- constraints ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the constraints and indexes are refused for before their columns are looked at, each where the server meets it: at the second of a
    /// pair, and at one place its name first.
    /// </summary>
    private Fault? Constraints()
    {
        var found = new List<(SourceLocation? At, int Order, Fault Fault)>();
        List<DeclaredName> named =
        [
            .. creation.ConstraintNames,
            .. creation.Keys.Select(k => k.Name is { } name ? new DeclaredName(name, k.At) : null).OfType<DeclaredName>(),
            .. creation.ForeignKeys.Select(k => k.Name is { } name ? new DeclaredName(name, k.At) : null).OfType<DeclaredName>(),
        ];
        named = [.. InOrder(named, n => n.At)];
        for (var i = 1; i < named.Count; i++)
        {
            var before = named.Take(i).Select(n => names.Compare(n.Name, named[i].Name)).ToList();
            if (before.Contains(NameMatch.Same))
                found.Add((named[i].At, 0, Refused($"gives two of its constraints or indexes the name {named[i].Name}", 8168, "give one of the two another")));
            else if (!before.All(m => m == NameMatch.Different))
                found.Add((named[i].At, 0, Unsaid));
        }

        foreach (var column in table.Columns.Where(c => c is { IsIdentity: true, Nullability: DeclaredNullability.Null }))
            found.Add((column.At, 0, Refused($"declares its identity column {column.Name} NULL", 8147, "make it NOT NULL")));
        foreach (var twice in creation.Repeated.Where(r => r.Clause != RepeatedClause.Nullability))
            found.Add((twice.At, 1, Refused($"gives the column {twice.Column} two {twice.Clause} constraints", 8148, "keep one, or write the other after the columns")));
        if (InOrder(creation.Keys.Where(k => k.Kind == DeclaredKeyKind.PrimaryKey), k => k.At).Skip(1).FirstOrDefault() is { } primary)
            found.Add((primary.At, 2, Refused("has two primary keys", 8110, "keep one, and make the other a unique constraint")));
        if (InOrder(creation.Keys.Where(k => k.Clustered == true), k => k.At).Skip(1).FirstOrDefault() is { } clustered)
            found.Add((clustered.At, 3, Refused("has two clustered keys or indexes", 8112, "make one of them nonclustered")));
        foreach (var key in creation.ForeignKeys)
        {
            // A column named twice is refused for that (8136).
            if (!names.AllDiffer(key.Columns) || !names.AllDiffer(key.ReferencedColumns))
                found.Add((key.At, 4, Unsaid));
            else if (key.ReferencedColumns.Count > 0 && key.ReferencedColumns.Count != key.Columns.Count)
                found.Add((key.At, 4, Refused($"has a foreign key of {Counted(key.Columns.Count)} that references {Counted(key.ReferencedColumns.Count)} of {key.Referenced}", 8139, "give it as many columns as it references")));
        }

        return found.Count == 0 ? null : InOrder(found, f => f.At).ThenBy(f => f.Order).First().Fault;

        static string Counted(int columns) => columns == 1 ? "1 column" : string.Create(CultureInfo.InvariantCulture, $"{columns} columns");
    }

    // ---- columns -------------------------------------------------------------------------------------------------------------

    /// <summary>What each column's name, type, collation and place in the table are refused for, in that order, a column at a time.</summary>
    private Fault? Columns()
    {
        Column? identity = null, version = null;
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            var before = table.Columns.Take(i).Select(c => names.Compare(c.Name, column.Name)).ToList();
            if (before.Contains(NameMatch.Same))
                return Refused($"names the column {column.Name} twice", 2705, "give one of the two another name");
            if (!before.All(m => m == NameMatch.Different))
                return Unsaid;
            if (column.IsComputed)
                continue;
            if (IsPastItsPrecision(column.Type))
                return Refused($"declares the column {column.Name} of type {column.Type}, whose precision is past the greatest", 2750, $"give it at most {(TableFacts.IsOf(column, BuiltInType.Float) ? MostMantissaBits : MostDecimalDigits)}");
            if (facts.TypeOf(column) is not { } type || column.Type is not { Collection: null })
                return Unsaid;
            if (!facts.TakesItsCollation(column, type))
            {
                // A string that doesn't take it, as one of an alias type (452) or of a collation without a code page (459).
                return type.IsString || type.Family == TypeFamily.LargeObject
                    ? Unsaid
                    : Refused($"gives the column {column.Name}, of type {column.Type}, a collation", 447, "remove the COLLATE, which only a string takes");
            }

            if (column.IsIdentity)
            {
                if (!type.IsInteger && type is not { IsDecimal: true, Scale: 0 })
                    return Refused($"declares the identity column {column.Name} of type {column.Type}", 2749, "make it an integer, or a decimal without a fraction");
                if (identity is not null)
                    return Refused($"has two identity columns, {identity.Name} and {column.Name}", 2744, "keep one");
                if (creation.Identity is not { } numbers)
                    return Unsaid;
                if (numbers.Increment == 0)
                    return Refused($"declares the identity column {column.Name} with an increment of 0", 2753, "give it another");
                if (!SurelyCreatedTable.Fits(numbers, type))
                    return Unsaid;
                identity = column;
            }

            if (type.Family == TypeFamily.RowVersion)
            {
                if (version is not null)
                    return Refused($"has two rowversion columns, {version.Name} and {column.Name}", 2738, "keep one");
                version = column;
            }
        }

        return null;
    }

    /// <summary>Whether a type is a <c>decimal</c> of more than 38 digits, or a <c>float</c> of more than 53 bits; a scale past its precision is refused before it (183).</summary>
    /// <param name="type">The type, as written.</param>
    internal static bool IsPastItsPrecision(SqlType? type)
    {
        if (type is not { Kind: SqlTypeKind.BuiltIn, Arguments: [var precision, ..] } || !int.TryParse(precision, NumberStyles.None, CultureInfo.InvariantCulture, out var digits) || digits > MostObservedPrecision)
            return false;
        if (BuiltInType.Of(type) == BuiltInType.Float)
            return digits > MostMantissaBits && type.Arguments.Count == 1;
        return ScalarType.Of(type) is { IsDecimal: true } scalar && scalar.Precision > MostDecimalDigits && scalar.Scale <= scalar.Precision;
    }

    private Fault? Expression(bool computed) => expression is { } refused && ofComputed == computed ? new Fault(refused.Why) : null;

    // ---- keys ----------------------------------------------------------------------------------------------------------------

    /// <summary>What <paramref name="of"/> finds of the first key the server makes: the clustered one, and then the others from the last to the first.</summary>
    private Fault? Keys(Func<DeclaredKey, Fault?> of) =>
        InOrder(creation.Keys, k => k.At).Reverse().OrderByDescending(IsClustered).Select(of).FirstOrDefault(f => f is not null);

    /// <summary>Whether a key is clustered: one that says so, or a primary key that says neither where no other says so.</summary>
    private bool IsClustered(DeclaredKey key) =>
        key.Clustered ?? (key.Kind == DeclaredKeyKind.PrimaryKey && !creation.Keys.Any(k => k.Clustered == true));

    private Fault? OfColumns(DeclaredKey key)
    {
        List<string> all = [.. key.Columns, .. key.Included];
        for (var i = 1; i < all.Count; i++)
        {
            if (all.Take(i).Any(c => names.Is(c, all[i])))
                return Refused($"has a key or index that names the column {all[i]} twice", 1909, "name it once");
        }

        if (!names.AllDiffer(all))
            return Unsaid;
        foreach (var name in key.Columns)
        {
            if (Missing(name) is { } missing)
                return missing;
            if (facts.Find(name) is not { IsComputed: false } column || facts.TypeOf(column) is not { } type)
                return Unsaid;
            if (!TableFacts.IsKeyType(type))
                return Refused($"has a key or index over the column {column.Name}, of type {column.Type}, which no key takes", 1919, "leave it out of the key");
            if (key.Kind == DeclaredKeyKind.PrimaryKey && column.Nullability == DeclaredNullability.Null)
                return Refused($"declares the column {column.Name} of its primary key NULL", 8111, "make it NOT NULL");
        }

        // One the table doesn't have is refused only as the key is made, with its size.
        return key.Included.Select(facts.Find).OfType<Column>().All(c => !c.IsComputed && facts.TypeOf(c) is { } type && (TableFacts.IsKeyType(type) || type.IsMax)) ? null : Unsaid;
    }

    /// <summary>The refusal of a key or index over a column the table doesn't have; null where it has it.</summary>
    /// <param name="name">The column. A pseudo column of a graph table is read as one without a name.</param>
    private Fault? Missing(string name) =>
        facts.Find(name) is not null ? null
        : name.Length == 0 || table.Columns.Any(c => facts.MayBe(c.Name, name)) ? Unsaid
        : Refused($"has a key or index over the column {name}, which it doesn't have", 1911, "name one of its columns");

    private Fault? OfSize(DeclaredKey key)
    {
        if (key.Included.Select(Missing).FirstOrDefault(f => f is not null) is { } missing)
            return missing;
        var most = IsClustered(key) ? MostClusteredKeyBytes : MostKeyBytes;
        var bytes = key.Columns.Select(facts.Find).OfType<Column>().Select(facts.TypeOf).OfType<ScalarType>().Sum(t => Bytes(t, ofAKey: true));
        return bytes <= most ? null
            : Refused(string.Create(CultureInfo.InvariantCulture, $"has a {(most == MostKeyBytes ? "nonclustered" : "clustered")} key or index of {bytes} bytes, over the {most} it may have"), 1944, "leave a column out of it, or make one shorter");
    }

    // ---- the rest ------------------------------------------------------------------------------------------------------------

    /// <summary>What the <c>CHECK</c>s and <c>DEFAULT</c>s say, and each foreign key's own columns, in the text's order.</summary>
    private Fault? Contents()
    {
        var found = new List<(SourceLocation? At, Fault Fault)>();
        foreach (var key in creation.ForeignKeys)
        {
            if (key.Columns.FirstOrDefault(c => facts.Find(c) is null) is { } name)
                found.Add((key.At, table.Columns.Any(c => facts.MayBe(c.Name, name)) ? Unsaid : Refused($"has a foreign key over the column {name}, which it doesn't have", 1769, "name one of its columns")));
        }

        foreach (var (column, value) in defaults)
        {
            var at = table.Span.At(value);
            if (facts.Find(column) is not { } given)
                found.Add((at, Unsaid));
            else if (facts.TypeOf(given)?.Family == TypeFamily.RowVersion)
                found.Add((at, Refused($"gives its rowversion column {column} a DEFAULT", 1755, "remove the DEFAULT")));
            else if (given.IsIdentity)
                found.Add((at, Refused($"gives its identity column {column} a DEFAULT", 1754, "remove the DEFAULT")));
            else if (facts.TypeOf(given)?.Family == TypeFamily.Vector)
                found.Add((at, Refused($"gives its vector column {column} a DEFAULT", 1752, "remove the DEFAULT")));
        }

        if (expression is { } faulty && Expression(computed: false) is { } said)
            found.Add((table.Span.At(faulty.At), said));
        return found.Count == 0 ? null : InOrder(found, f => f.At).First().Fault;
    }

    /// <summary>
    /// A schema that may not be there (2760), and a name of the table's that something else has, or may have (2714): the table's own is refused before a row or key too long, and a key's as that key is made. Which
    /// comes first isn't worked out, so nothing is said of what follows.
    /// </summary>
    private Fault? Names() =>
        (table is SchemaObject own && !SurelyCreatedTable.IsInASchemaThatIsThere(model, own, null)) || (table is Table permanent && !SurelyCreatedTable.HasFreeNames(model, permanent)) ? Unsaid : null;

    /// <summary>
    /// The least a row takes, over which the server refuses the table (1701), or the clustered key where a constraint makes one (1975). An index that is clustered is none
    /// (observed).
    /// </summary>
    private Fault? Row()
    {
        var stored = table.Columns.Where(c => !c.IsComputed).Select(facts.TypeOf).OfType<ScalarType>().ToList();
        var bits = stored.Count(t => t.Family == TypeFamily.Bit);
        var bytes = RowHeaderBytes + ((stored.Count + 7) / 8) + ((bits + 7) / 8) + stored.Sum(t => Bytes(t, ofAKey: false));

        // A history table's pages are compressed, whose rows must fit in fewer bytes.
        return bytes <= MostRowBytes ? null
            : creation.Period is not null ? Unsaid
            : Refused(string.Create(CultureInfo.InvariantCulture, $"has rows of at least {bytes} bytes, over the {MostRowBytes} a row may have"), creation.Keys.Any(k => k.Kind != DeclaredKeyKind.Index && IsClustered(k)) ? 1975 : 1701, "make a column shorter, or one of varying length");
    }

    /// <summary>
    /// The bytes every value of a type surely takes, or none where that varies. A bit takes one in a key, and shares one with seven others in a row, where the
    /// caller counts them; a vector may be kept outside its row.
    /// </summary>
    private static int Bytes(ScalarType type, bool ofAKey) => type.Family switch
    {
        TypeFamily.Bit when !ofAKey => 0,
        TypeFamily.Vector => 0,
        _ => TableFacts.FixedBytes(type),
    };

    // ---- foreign keys --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the foreign keys are refused for against the tables they reference. A name something else has is refused before them (2714; <see cref="Names"/>).
    /// </summary>
    private Fault? ForeignKeys()
    {
        if (table is not Table)
            return null;
        return InOrder(creation.ForeignKeys, k => k.At).Select(OfForeignKey).FirstOrDefault(f => f is not null);
    }

    private Fault? OfForeignKey(ForeignKey key)
    {
        var acts = key.OnDelete != ForeignKeyAction.None || key.OnUpdate != ForeignKeyAction.None;
        if (facts.Referenced(key) is not { Creation: { } declared } referenced || (acts && key.Columns.Any(c => facts.Find(c) is { IsIdentity: true })))
            return Unsaid;
        if (key.ReferencedColumns.FirstOrDefault(c => facts.Find(referenced, c) is null) is { } name)
        {
            return referenced.Columns.Any(c => facts.MayBe(c.Name, name))
                ? Unsaid
                : Refused($"has a foreign key to the column {name} of {key.Referenced}, which that table doesn't have", 1770, "name one of its columns");
        }

        // A key a later statement gives the other table may be there or not; its own can't be, in the statement that creates it.
        var mayHaveMore = !ReferenceEquals(referenced, table) && model.GivenKeys.Any(t => facts.MayBe(t.Name, referenced.Name.Name));
        if (referenced.UniqueKeys.Any(k => k.DisabledAt is not null))
            return Unsaid;
        var primary = declared.Keys.FirstOrDefault(k => k.Kind == DeclaredKeyKind.PrimaryKey);
        if (key.ReferencedColumns.Count == 0 && primary is null)
            return mayHaveMore ? Unsaid : Refused($"has a foreign key to {key.Referenced}, which has no primary key", 1773, "name the columns of a unique key of that table, or give it a primary key");
        var isKnown = key.ReferencedColumns.Count == 0 || declared.Keys.Any(k => k.IsUnique && facts.AreSame(k.Columns, key.ReferencedColumns));
        if (!isKnown && !mayHaveMore)
        {
            return Refused(
                $"has a foreign key to {string.Join(", ", key.ReferencedColumns)} of {key.Referenced}, over which that table has no primary key, unique constraint or unique index in that order",
                1776,
                "give that table one, or reference the columns of one it has");
        }

        var targets = key.ReferencedColumns.Count > 0 || primary is null ? key.ReferencedColumns : primary.Columns;
        if (targets.Count != key.Columns.Count)
            return Unsaid;
        for (var i = 0; i < key.Columns.Count; i++)
        {
            if (Pair(key, facts.Find(key.Columns[i]), facts.Find(referenced, targets[i])) is { } fault)
                return fault;
        }

        // What an action may be refused for isn't looked at (1761, 1785).
        return acts || !isKnown ? Unsaid : null;
    }

    /// <summary>What a column of a foreign key is refused for beside the one it references: its type, then its collation, then its length.</summary>
    private Fault? Pair(ForeignKey key, Column? own, Column? other)
    {
        if (own is not { IsComputed: false } || other is not { IsComputed: false } || facts.TypeOf(own) is not { } type || facts.TypeOf(other) is not { } referenced)
            return Unsaid;
        var pair = $"has a foreign key from {own.Name} ({own.Type}) to {other.Name} ({other.Type}) of {key.Referenced}";
        const string Remedy = "declare the two columns alike";
        if (type.Type != referenced.Type)
            return Refused($"{pair}, which is of another type", 1778, Remedy);
        if (type.Family == TypeFamily.RowVersion)
            return Unsaid;
        if (type.IsString && !facts.HaveOneCollation(own, other))
            return model.DefaultCollation is null ? Unsaid : Refused($"{pair}, which has another collation", 1757, Remedy);
        return type == referenced ? null : Refused($"{pair}, which is of another length, precision or scale", 1753, Remedy);
    }

    private static IOrderedEnumerable<T> InOrder<T>(IEnumerable<T> all, Func<T, SourceLocation?> at) => all.OrderBy(a => at(a)?.Line ?? 0).ThenBy(a => at(a)?.Column ?? 0);
}

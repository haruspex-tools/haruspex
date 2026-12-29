using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// Reads what a <c>CREATE TABLE</c> declares that decides whether SQL Server creates the table (<see cref="TableCreation"/>). It reads the
/// clauses it knows and names the first it doesn't (<see cref="TableCreation.NotRead"/>), so that a clause left out here is a doubt and
/// never a claim. <c>TableCreationReaderTests</c> lists every property of ScriptDom's definitions, so that one a new version adds is met.
/// </summary>
public static class TableCreationReader
{
    /// <summary>The doubt of a table with a <c>CHECK</c> written before a <c>DEFAULT</c> that is a sequence's next number.</summary>
    public const string CheckBeforeSequence = "a CHECK before a DEFAULT of NEXT VALUE FOR";

    /// <summary>What <paramref name="statement"/> declares.</summary>
    /// <param name="statement">The <c>CREATE TABLE</c>.</param>
    /// <param name="span">Where it is.</param>
    /// <param name="names">How the database compares names.</param>
    public static TableCreation Read(CreateTableStatement statement, SourceSpan span, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(names);
        var definition = statement.Definition ?? new TableDefinition();
        var versioning = statement.Options.OfType<SystemVersioningTableOption>().FirstOrDefault();
        var notRead = new Doubts();
        notRead.Where(statement.SchemaObjectName is { DatabaseIdentifier: not null } or { ServerIdentifier: not null }, "a database's name");
        notRead.Where(statement.AsNode || statement.AsEdge, "AS NODE or AS EDGE");
        notRead.Where(
            statement.AsFileTable || statement.SelectStatement is not null || statement.CtasColumns.Count > 0 || statement.CloneSource is not null || statement.ClonePointInTime is not null || statement.FederationScheme is not null,
            "AS");
        notRead.Where(statement.FileStreamOn is not null, "FILESTREAM_ON");
        notRead.Where(statement.OnFileGroupOrPartitionScheme is { } on && !IsAlwaysThere(on), "ON");
        notRead.Where(statement.TextImageOn is { } large && !IsAlwaysThere(large), "TEXTIMAGE_ON");
        notRead.Where(statement.Options.Any(o => o is not SystemVersioningTableOption) || statement.Options.Count > 1, "WITH");
        notRead.Where(versioning is not (null or { OptionState: OptionState.On, ConsistencyCheckEnabled: OptionState.NotSet, RetentionPeriod: null }), "SYSTEM_VERSIONING");
        notRead.Where(versioning is { HistoryTable: { } history } && history is not { SchemaIdentifier: not null, DatabaseIdentifier: null, ServerIdentifier: null }, "HISTORY_TABLE");
        notRead.Where(versioning is not null && definition.SystemTimePeriod is null, "SYSTEM_VERSIONING");
        return Read(definition, span, notRead, names) with
        {
            PlacesLargeValues = statement.TextImageOn is not null,
            Period = definition.SystemTimePeriod is { StartTimeColumn.Value: var start, EndTimeColumn.Value: var end }
                ? new SystemPeriod(start, end, versioning is not null, versioning?.HistoryTable is { } named ? SyntaxReader.Name(named) : null)
                : null,
        };
    }

    /// <summary>
    /// What a <c>CREATE TYPE … AS TABLE</c> declares. It takes less than a table does: no foreign key, constraint's name, filegroup or index
    /// option but <c>IGNORE_DUP_KEY</c> (observed: <c>RefusedTypeObservationTests</c>). A <c>CHECK</c> before its first column ends the session
    /// (596), so any constraint before a column is a doubt.
    /// </summary>
    /// <param name="statement">The <c>CREATE TYPE</c>.</param>
    /// <param name="span">Where it is.</param>
    public static TableCreation Read(CreateTypeTableStatement statement, SourceSpan span)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var notRead = new Doubts();
        notRead.Where(statement.Options.Count > 0, "WITH");
        return OfType(statement.Definition, span, notRead);
    }

    /// <summary>What the definition of a table variable, or of the table a function returns, declares: it takes what a table type's does.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="span">Where the statement that holds it is.</param>
    public static TableCreation OfVariable(TableDefinition definition, SourceSpan span)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return OfType(definition, span, new Doubts());
    }

    private static TableCreation OfType(TableDefinition definition, SourceSpan span, Doubts notRead)
    {
        List<ConstraintDefinition> constraints = [.. definition.ColumnDefinitions.SelectMany(c => c.Constraints.Append(c.DefaultConstraint)).OfType<ConstraintDefinition>(), .. definition.TableConstraints];
        List<IndexDefinition> indexes = [.. definition.ColumnDefinitions.Select(c => c.Index).OfType<IndexDefinition>(), .. definition.Indexes];
        notRead.Where(constraints.Any(c => c.ConstraintIdentifier is not null), "a constraint's name");
        notRead.Where(constraints.Any(c => c is ForeignKeyConstraintDefinition), "REFERENCES");
        notRead.Where(constraints.OfType<CheckConstraintDefinition>().Any(c => c.NotForReplication) || definition.ColumnDefinitions.Any(c => c.IdentityOptions is { IsIdentityNotForReplication: true }), "NOT FOR REPLICATION");
        notRead.Where(constraints.OfType<UniqueConstraintDefinition>().Any(k => k.OnFileGroupOrPartitionScheme is not null) || indexes.Any(i => i.OnFileGroupOrPartitionScheme is not null), "ON");
        notRead.Where(constraints.OfType<UniqueConstraintDefinition>().SelectMany(k => k.IndexOptions).Concat(indexes.SelectMany(i => i.IndexOptions)).Any(o => o is not IgnoreDupKeyIndexOption), "a key's WITH");
        notRead.Where(definition.SystemTimePeriod is not null || definition.ColumnDefinitions.Any(c => c.GeneratedAlways is not null), "PERIOD FOR SYSTEM_TIME");
        notRead.Where(definition.TableConstraints.Any(c => definition.ColumnDefinitions.Any(d => c.StartOffset < d.StartOffset)), "a constraint before a column");
        return Read(definition, span, notRead, NameComparison.For(null));
    }

    /// <summary>What a <c>CREATE SEQUENCE</c> says of its numbers.</summary>
    /// <param name="statement">The <c>CREATE SEQUENCE</c>.</param>
    public static SequenceCreation Read(CreateSequenceStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var notRead = new Doubts();
        notRead.Where(statement.Name is { DatabaseIdentifier: not null } or { ServerIdentifier: not null }, "a database's name");
        notRead.Where(statement.SequenceOptions.GroupBy(o => o.OptionKind).Any(kind => kind.Count() > 1), "a clause written twice");
        return new SequenceCreation(Number(SequenceOptionKind.Start), Number(SequenceOptionKind.Increment), Number(SequenceOptionKind.MinValue), Number(SequenceOptionKind.MaxValue))
        {
            NotRead = notRead.First ?? (statement.SequenceOptions.All(IsRead) ? null : "a sequence's clause"),
        };

        decimal? Number(SequenceOptionKind kind) =>
            statement.SequenceOptions.FirstOrDefault(o => o.OptionKind == kind) is ScalarExpressionSequenceOption { OptionValue: { } value } ? Whole(value) : null;

        static bool IsRead(SequenceOption option) => option switch
        {
            { OptionKind: SequenceOptionKind.As } => option is DataTypeSequenceOption,
            { OptionKind: SequenceOptionKind.Restart } => false,
            ScalarExpressionSequenceOption { OptionKind: SequenceOptionKind.Cache, OptionValue: { } size } => Whole(size) is >= 1 and <= int.MaxValue,

            // A number with a point is refused, 1.0 included (11708).
            ScalarExpressionSequenceOption given => given.OptionValue is IntegerLiteral or UnaryExpression { Expression: IntegerLiteral } && Whole(given.OptionValue) is not null,
            _ => true,
        };
    }

    /// <summary>The names <paramref name="definition"/> gives its constraints of every kind.</summary>
    /// <param name="definition">A table's definition, or what an <c>ALTER TABLE</c> adds to one.</param>
    public static IEnumerable<string> ConstraintNames(TableDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.ColumnDefinitions.SelectMany(c => c.Constraints.Append(c.DefaultConstraint))
            .Concat(definition.TableConstraints)
            .Select(c => c?.ConstraintIdentifier?.Value)
            .OfType<string>();
    }

    private static TableCreation Read(TableDefinition definition, SourceSpan span, Doubts notRead, NameComparison comparison)
    {
        var keys = new List<DeclaredKey>();
        var foreign = new List<ForeignKey>();
        var names = new List<DeclaredName>();
        var repeated = new List<RepeatedClause>();
        IdentityNumbers? identity = null;
        foreach (var column in definition.ColumnDefinitions)
        {
            Read(column, notRead);
            repeated.AddRange(Repeated(column, span));
            if (column.IdentityOptions is { } declared)
            {
                var seed = declared.IdentitySeed is null ? 1 : Whole(declared.IdentitySeed);
                var increment = declared.IdentityIncrement is null ? 1 : Whole(declared.IdentityIncrement);
                notRead.Where(seed is null || increment is null, "IDENTITY");
                identity ??= new IdentityNumbers(seed ?? 1, increment ?? 1);
            }

            if (column.Index is { } index)
                keys.Add(Index(index, column.ColumnIdentifier.Value, span, notRead));
            if (column.DefaultConstraint is { ConstraintIdentifier.Value: { } defaultName } given)
                names.Add(new DeclaredName(defaultName, span.At(given)));
            foreach (var constraint in column.Constraints)
                Read(constraint, column.ColumnIdentifier.Value, span, keys, foreign, names, notRead, comparison);
        }

        notRead.Where(definition.ColumnDefinitions.Count(c => c.IsRowGuidCol) > 1, "a second ROWGUIDCOL");
        var starts = definition.ColumnDefinitions.Where(c => c.GeneratedAlways == GeneratedAlwaysType.RowStart).Select(c => c.ColumnIdentifier.Value).ToList();
        var ends = definition.ColumnDefinitions.Where(c => c.GeneratedAlways == GeneratedAlwaysType.RowEnd).Select(c => c.ColumnIdentifier.Value).ToList();
        notRead.Where(
            definition.SystemTimePeriod is { } period
                ? starts is not [var start] || ends is not [var end] || !Same(start, period.StartTimeColumn) || !Same(end, period.EndTimeColumn)
                : starts.Count + ends.Count > 0,
            "PERIOD FOR SYSTEM_TIME");

        foreach (var constraint in definition.TableConstraints)
            Read(constraint, null, span, keys, foreign, names, notRead, comparison);
        foreach (var index in definition.Indexes)
            keys.Add(Index(index, null, span, notRead));

        // Refused (11719), though the same CHECK is taken after the DEFAULT.
        var checks = definition.ColumnDefinitions.SelectMany(c => c.Constraints).Concat(definition.TableConstraints).OfType<CheckConstraintDefinition>().ToList();
        notRead.Where(
            definition.ColumnDefinitions.Select(c => c.DefaultConstraint).Any(d => d is not null && DrawsFromASequence(d.Expression) && checks.Any(c => c.StartOffset < d.StartOffset)),
            CheckBeforeSequence);
        return new TableCreation([.. keys], [.. foreign], [.. names]) { NotRead = notRead.First, Identity = identity, Repeated = [.. repeated] };
    }

    /// <summary>Whether a <c>DEFAULT</c> is a sequence's next number.</summary>
    /// <param name="value">What the <c>DEFAULT</c> says.</param>
    public static bool DrawsFromASequence(ScalarExpression value) =>
        value is NextValueForExpression || (value is ParenthesisExpression { Expression: var inner } && DrawsFromASequence(inner));

    private static bool Same(string name, Identifier written) => string.Equals(name, written.Value, StringComparison.Ordinal);

    private static void Read(ColumnDefinition column, Doubts notRead)
    {
        notRead.Where(column.DataType is null && column.ComputedColumnExpression is null, "a column without a type");
        notRead.Where(column.StorageOptions is { } storage && (storage.IsFileStream || storage.SparseOption != SparseColumnOption.None), "SPARSE, COLUMN_SET or FILESTREAM");
        notRead.Where(column.Encryption is not null, "ENCRYPTED WITH");
        notRead.Where(column.IsPersisted, "PERSISTED");
        notRead.Where(column.IsMasked || column.MaskingFunction is not null, "MASKED WITH");
        notRead.Where(column.GeneratedAlways is not (null or GeneratedAlwaysType.RowStart or GeneratedAlwaysType.RowEnd), "GENERATED ALWAYS");
        notRead.Where(column.GeneratedAlways is not null && column.IdentityOptions is not null, "GENERATED ALWAYS");
        notRead.Where(column.IsHidden && column.GeneratedAlways is null, "HIDDEN");
        notRead.Where(column.IsRowGuidCol && column.DataType is not SqlDataTypeReference { SqlDataTypeOption: SqlDataTypeOption.UniqueIdentifier }, "ROWGUIDCOL");
        notRead.Where(column.DefaultConstraint is { WithValues: true } or { Column: not null }, "DEFAULT");
        var nulls = column.Constraints.OfType<NullableConstraintDefinition>().ToList();
        notRead.Where(nulls.Any(n => n.ConstraintIdentifier is not null), "a name for NULL or NOT NULL");
        notRead.Where(column.Constraints.OfType<UniqueConstraintDefinition>().Select(k => k.IsPrimaryKey).Distinct().Count() > 1, "both PRIMARY KEY and UNIQUE on a column");
        notRead.Where(column.Index is not null && column.Constraints.OfType<UniqueConstraintDefinition>().Any(), "a key and an index on a column");
        notRead.Where(
            column.ComputedColumnExpression is not null && (nulls.Count > 0 || column.DefaultConstraint is not null || column.IdentityOptions is not null || column.GeneratedAlways is not null || column.IsRowGuidCol || column.Collation is not null),
            "a clause of a computed column");
    }

    /// <summary>The clauses a column's definition has twice, each where its second is.</summary>
    private static IEnumerable<RepeatedClause> Repeated(ColumnDefinition column, SourceSpan span) =>
        column.Constraints.Select(c => (Constraint: c, Clause: Clause(c))).GroupBy(c => c.Clause).Where(g => g.Count() > 1)
            .Select(g => new RepeatedClause(column.ColumnIdentifier.Value, g.Key, span.At(g.ElementAt(1).Constraint)));

    private static string Clause(ConstraintDefinition constraint) => constraint switch
    {
        NullableConstraintDefinition => RepeatedClause.Nullability,
        UniqueConstraintDefinition { IsPrimaryKey: true } => "PRIMARY KEY",
        UniqueConstraintDefinition => "UNIQUE",
        ForeignKeyConstraintDefinition => "REFERENCES",
        CheckConstraintDefinition => "CHECK",
        _ => constraint.GetType().Name,
    };

    private static void Read(ConstraintDefinition constraint, string? column, SourceSpan span, List<DeclaredKey> keys, List<ForeignKey> foreign, List<DeclaredName> names, Doubts notRead, NameComparison comparison)
    {
        switch (constraint)
        {
            case NullableConstraintDefinition when column is not null:
                break;
            case CheckConstraintDefinition check:
                if (check.ConstraintIdentifier?.Value is { } name)
                    names.Add(new DeclaredName(name, span.At(check)));
                break;
            case UniqueConstraintDefinition key:
                notRead.Where(key.IsEnforced is not null, "NOT ENFORCED");
                notRead.Where(key.FileStreamOn is not null || (key.OnFileGroupOrPartitionScheme is { } on && !IsAlwaysThere(on)), "a key's ON");
                notRead.Where(!key.IndexOptions.All(o => IsRead(o, unique: true)), "a key's WITH");
                notRead.Where(column is not null && key.Columns.Count > 0, "a column's key that lists columns");
                keys.Add(new DeclaredKey(
                    key.ConstraintIdentifier?.Value,
                    column is null ? [.. key.Columns.Select(c => Named(c.Column))] : [column],
                    key.IsPrimaryKey ? DeclaredKeyKind.PrimaryKey : DeclaredKeyKind.UniqueConstraint,
                    IsUnique: true,
                    Clustered(key.IndexType, notRead) ?? key.Clustered)
                {
                    At = span.At(key),
                });
                break;
            case ForeignKeyConstraintDefinition reference:
                notRead.Where(reference.IsEnforced is not null, "NOT ENFORCED");
                notRead.Where(reference.ReferenceTableName is { DatabaseIdentifier: not null } or { ServerIdentifier: not null }, "a foreign key to another database");
                var meant = ReferencedName.Meant(reference.ReferenceTableName, comparison);
                notRead.Where(meant.Count > 1, "a foreign key to a table that the collation decides");
                foreign.Add(new ForeignKey(
                    reference.ConstraintIdentifier?.Value,
                    reference.Columns.Count == 0 && column is not null ? [column] : [.. reference.Columns.Select(c => c.Value)],
                    meant[0],
                    [.. reference.ReferencedTableColumns.Select(c => c.Value)])
                {
                    IsQualified = reference.ReferenceTableName.SchemaIdentifier is not null || meant[0] != SyntaxReader.Name(reference.ReferenceTableName),
                    OnDelete = Action(reference.DeleteAction),
                    OnUpdate = Action(reference.UpdateAction),
                    At = span.At(reference),
                });
                break;
            default:
                notRead.Where(true, "a constraint of another kind");
                break;
        }
    }

    private static DeclaredKey Index(IndexDefinition index, string? column, SourceSpan span, Doubts notRead)
    {
        notRead.Where(index.Name is null, "an index without a name");
        notRead.Where(index.FilterPredicate is not null, "an index's WHERE");
        notRead.Where(index.FileStreamOn is not null || (index.OnFileGroupOrPartitionScheme is { } on && !IsAlwaysThere(on)), "an index's ON");
        notRead.Where(!index.IndexOptions.All(o => IsRead(o, index.Unique)), "an index's WITH");
        notRead.Where(column is not null && index.Columns.Count > 0, "a column's index that lists columns");
        var clustered = Clustered(index.IndexType, notRead);
        notRead.Where(clustered == true && index.IncludeColumns.Count > 0, "a clustered index's INCLUDE");
        return new DeclaredKey(index.Name?.Value, column is null ? [.. index.Columns.Select(c => Named(c.Column))] : [column], DeclaredKeyKind.Index, index.Unique, clustered)
        {
            Included = [.. index.IncludeColumns.Select(Named)],
            At = span.At(index),
        };
    }

    private static bool? Clustered(IndexType? type, Doubts notRead)
    {
        notRead.Where(type?.IndexTypeKind is not (null or IndexTypeKind.Clustered or IndexTypeKind.NonClustered), "a hash or columnstore index");
        return type?.IndexTypeKind switch
        {
            IndexTypeKind.Clustered => true,
            IndexTypeKind.NonClustered => false,
            _ => null,
        };
    }

    /// <summary>A key column's name; a pseudo column's (<c>$from_id</c>) is empty, which no column has.</summary>
    private static string Named(ColumnReferenceExpression column) =>
        column is { ColumnType: ColumnType.Regular, MultiPartIdentifier.Identifiers: [var only] } ? only.Value : "";

    private static ForeignKeyAction Action(DeleteUpdateAction action) => action switch
    {
        DeleteUpdateAction.Cascade => ForeignKeyAction.Cascade,
        DeleteUpdateAction.SetNull => ForeignKeyAction.SetNull,
        DeleteUpdateAction.SetDefault => ForeignKeyAction.SetDefault,
        _ => ForeignKeyAction.None,
    };

    /// <summary>Whether an index option is one a key of a new table surely takes; one that ignores duplicate keys, only where it is unique.</summary>
    private static bool IsRead(IndexOption option, bool unique) => option switch
    {
        IgnoreDupKeyIndexOption ignore => ignore.OptionState == OptionState.Off || (unique && ignore.SuppressMessagesOption is null),
        IndexStateOption { OptionKind: IndexOptionKind.PadIndex or IndexOptionKind.StatisticsNoRecompute or IndexOptionKind.AllowRowLocks or IndexOptionKind.AllowPageLocks or IndexOptionKind.OptimizeForSequentialKey } => true,
        IndexExpressionOption { OptionKind: IndexOptionKind.FillFactor, Expression: IntegerLiteral fill } => Whole(fill) is >= 1 and <= 100,
        _ => false,
    };

    /// <summary>Whether a filegroup is one every database has: <c>PRIMARY</c>, or the default one, whichever it is.</summary>
    private static bool IsAlwaysThere(FileGroupOrPartitionScheme on) => on.PartitionSchemeColumns.Count == 0 && IsAlwaysThere(on.Name);

    private static bool IsAlwaysThere(IdentifierOrValueExpression name) =>
        name.Value is { } value && (value.Equals("PRIMARY", StringComparison.OrdinalIgnoreCase) || value.Equals("DEFAULT", StringComparison.OrdinalIgnoreCase));

    /// <summary>The whole number a literal writes, with its sign; null for any other expression, or one too large to hold.</summary>
    private static decimal? Whole(ScalarExpression expression) => expression switch
    {
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: Literal inner } => -Whole(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive, Expression: Literal inner } => Whole(inner),
        IntegerLiteral or NumericLiteral when decimal.TryParse(((Literal)expression).Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) => value,
        _ => null,
    };

    /// <summary>The first clause that isn't read.</summary>
    private sealed class Doubts
    {
        public string? First { get; private set; }

        public void Where(bool doubted, string clause)
        {
            if (doubted)
                First ??= clause;
        }
    }
}

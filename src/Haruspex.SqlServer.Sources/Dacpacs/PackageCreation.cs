using System.Globalization;
using System.Xml.Linq;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources.Dacpacs;

/// <summary>
/// Reads from <c>model.xml</c> what a table's, table type's or sequence's definition says that decides whether SQL Server creates it, as
/// <see cref="Syntax.TableCreationReader"/> reads it from a script. It lists the properties and relationships it knows, and any other is a
/// clause it doesn't read (<see cref="TableCreation.NotRead"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>What a package says.</b> DacFx writes a clause's property only where the script has the clause, a zero included
/// (<c>INCREMENT BY 0</c> is <c>Increment</c> 0), so one that isn't there wasn't written (observed: a project with each clause, built with
/// Microsoft.Build.Sql 2.3.0).
/// </para>
/// <para>
/// <b>Which parts are the table's own.</b> A constraint or index declared in its <c>CREATE TABLE</c> shares a <c>Disambiguator</c> with the
/// table or a column. One added after it doesn't, and the table is there without it. A table that shares one with no part this reads
/// declares something else.
/// </para>
/// </remarks>
internal static class PackageCreation
{
    private static readonly Dictionary<string, string[]> Known = new(StringComparer.Ordinal)
    {
        [ModelXml.SqlTable] = [ModelXml.IsAnsiNullsOn, ModelXml.IsQuotedIdentifierOn, ModelXml.Columns, ModelXml.Schema, ModelXml.Filegroup, ModelXml.FilegroupForTextImage],
        [ModelXml.SqlTableType] = [ModelXml.Columns, ModelXml.Constraints, ModelXml.Indexes, ModelXml.Schema],
        [ModelXml.SqlSimpleColumn] = Column,
        [ModelXml.SqlTableTypeSimpleColumn] = Column,
        [ModelXml.SqlComputedColumn] = [ModelXml.ExpressionScript, ModelXml.ExpressionDependencies],
        [ModelXml.SqlTableTypeComputedColumn] = [ModelXml.ExpressionScript, ModelXml.ExpressionDependencies],
        [ModelXml.SqlTypeSpecifier] = [ModelXml.IsMax, ModelXml.Length, ModelXml.Precision, ModelXml.Scale, ModelXml.Type],
        [ModelXml.SqlXmlTypeSpecifier] = [ModelXml.Type, ModelXml.XmlSchemaCollection, ModelXml.XmlStyle],
        [ModelXml.SqlCheckConstraint] = [ModelXml.CheckExpressionScript, ModelXml.IsNotForReplication, ModelXml.CheckExpressionDependencies, ModelXml.DefiningTable],
        [ModelXml.SqlTableTypeCheckConstraint] = [ModelXml.CheckExpressionScript, ModelXml.CheckExpressionDependencies],
        [ModelXml.SqlDefaultConstraint] = [ModelXml.DefaultExpressionScript, ModelXml.ExpressionDependencies, ModelXml.DefiningTable, ModelXml.ForColumn],
        [ModelXml.SqlTableTypeDefaultConstraint] = [ModelXml.DefaultExpressionScript, ModelXml.ExpressionDependencies, ModelXml.ForColumn],
        [ModelXml.SqlPrimaryKeyConstraint] = [.. Key, ModelXml.DefiningTable],
        [ModelXml.SqlUniqueConstraint] = [.. Key, ModelXml.DefiningTable],
        [ModelXml.SqlTableTypePrimaryKeyConstraint] = Key,
        [ModelXml.SqlTableTypeUniqueConstraint] = Key,
        [ModelXml.SqlIndex] = [.. Key, ModelXml.IsUnique, ModelXml.IncludedColumns, ModelXml.IndexedObject],
        [ModelXml.SqlTableTypeIndex] = [ModelXml.IsClustered, ModelXml.IsUnique, ModelXml.ColumnSpecifications, ModelXml.IncludedColumns],
        [ModelXml.SqlIndexedColumnSpecification] = [ModelXml.IsAscending, ModelXml.Column],
        [ModelXml.SqlTableTypeIndexedColumnSpecification] = [ModelXml.IsAscending, ModelXml.Column],
        [ModelXml.SqlForeignKeyConstraint] =
            [ModelXml.OnDeleteAction, ModelXml.OnUpdateAction, ModelXml.IsNotForReplication, ModelXml.Columns, ModelXml.ForeignColumns, ModelXml.ForeignTable, ModelXml.DefiningTable],
        [ModelXml.SqlSequence] =
        [
            ModelXml.StartValue, ModelXml.Increment, ModelXml.MinValue, ModelXml.MaxValue, ModelXml.HasNoMinValue, ModelXml.HasNoMaxValue, ModelXml.IsCycling, ModelXml.IsCached, ModelXml.CacheSize,
            ModelXml.TypeSpecifier, ModelXml.Schema,
        ],
    };

    private static string[] Column => [ModelXml.IsNullable, ModelXml.IsIdentity, ModelXml.IdentitySeed, ModelXml.IdentityIncrement, ModelXml.IsRowGuidColumn, ModelXml.Collation, ModelXml.TypeSpecifier];

    private static string[] Key =>
        [ModelXml.IsClustered, ModelXml.FillFactor, ModelXml.IsPadded, ModelXml.DoIgnoreDuplicateKey, ModelXml.DoRecomputeStatistics, ModelXml.DoAllowRowLocks, ModelXml.DoAllowPageLocks, ModelXml.ColumnSpecifications];

    /// <summary>What a table's element and the parts that name it say of its <c>CREATE TABLE</c>.</summary>
    /// <param name="table">The table's element.</param>
    /// <param name="parts">Its constraints and indexes, declared in it or added after.</param>
    public static TableCreation Of(XElement table, IEnumerable<XElement> parts) => Of(table, parts, isType: false);

    /// <summary>What a table type's element says of its <c>CREATE TYPE</c>, which declares every part of it.</summary>
    /// <param name="type">The type's element.</param>
    public static TableCreation OfType(XElement type) =>
        Of(type, ModelXml.Elements(type, ModelXml.Constraints).Concat(ModelXml.Elements(type, ModelXml.Indexes)), isType: true);

    /// <summary>The constraints among <paramref name="parts"/> that an <c>ALTER TABLE</c> adds, by name, in the table's schema.</summary>
    /// <param name="table">The table's element.</param>
    /// <param name="parts">Its constraints and indexes.</param>
    public static IEnumerable<ObjectName> Added(XElement table, IEnumerable<XElement> parts)
    {
        var owners = Owners(table);

        // An index has no name in the schema, and a package gives a full-text index its table's.
        return parts.Where(p => ModelXml.TypeOf(p) is not (ModelXml.SqlIndex or ModelXml.SqlFullTextIndex) && !ModelXml.Disambiguators(p).Any(owners.ContainsKey))
            .Select(ModelXml.NameOf)
            .OfType<string>()
            .Select(ElementName.Object);
    }

    /// <summary>What a sequence's element says of its numbers.</summary>
    /// <param name="sequence">The sequence's element.</param>
    public static SequenceCreation OfSequence(XElement sequence)
    {
        var notRead = NotRead(sequence);
        return new SequenceCreation(Number(ModelXml.StartValue), Number(ModelXml.Increment), Number(ModelXml.MinValue), Number(ModelXml.MaxValue))
        {
            NotRead = notRead ?? (Number(ModelXml.CacheSize) is < 1 ? ModelXml.CacheSize : null),
        };

        decimal? Number(string property)
        {
            if (ModelXml.Property(sequence, property) is not { } written)
                return null;
            if (Whole(written) is { } number)
                return number;
            notRead ??= property;
            return null;
        }
    }

    private static TableCreation Of(XElement table, IEnumerable<XElement> parts, bool isType)
    {
        var owners = Owners(table);
        var own = parts.Select(p => (Part: p, On: ModelXml.Disambiguators(p).Where(owners.ContainsKey).ToList())).Where(p => isType || p.On.Count > 0).ToList();
        var columns = ModelXml.Elements(table, ModelXml.Columns).ToList();
        var identities = columns.Where(c => ModelXml.IsTrue(c, ModelXml.IsIdentity)).ToList();
        var seed = Numbered(ModelXml.IdentitySeed);
        var increment = Numbered(ModelXml.IdentityIncrement);
        var keys = new List<DeclaredKey>();
        var foreign = new List<ForeignKey>();
        var names = new List<DeclaredName>();
        var notRead = NotRead(table)
            ?? own.Select(p => NotRead(p.Part)).FirstOrDefault(n => n is not null)
            ?? (owners.Keys.Except(own.SelectMany(p => p.On), StringComparer.Ordinal).Any() ? "a part of another kind" : null)
            ?? (identities.Count > 1 || seed is null || increment is null ? "IDENTITY" : null)
            ?? (columns.Where(c => ModelXml.IsTrue(c, ModelXml.IsRowGuidColumn)).ToList() is { Count: > 0 } guids && (guids.Count > 1 || TypeSpecifier.Of(guids[0], ModelXml.TypeSpecifier)?.Name != "uniqueidentifier") ? "ROWGUIDCOL" : null)
            ?? (HasTwoOnOneColumn() ? "two constraints of one kind on a column" : null);
        foreach (var (part, _) in own)
        {
            var name = ModelXml.NameOf(part) is { } named ? ElementName.Last(named) : null;
            var on = KeyColumns(part) ?? [];
            switch (ModelXml.TypeOf(part))
            {
                case ModelXml.SqlPrimaryKeyConstraint or ModelXml.SqlTableTypePrimaryKeyConstraint or ModelXml.SqlUniqueConstraint or ModelXml.SqlTableTypeUniqueConstraint
                    or ModelXml.SqlIndex or ModelXml.SqlTableTypeIndex when on.Count == 0:
                    notRead ??= "a key without all its columns";
                    break;
                case ModelXml.SqlPrimaryKeyConstraint or ModelXml.SqlTableTypePrimaryKeyConstraint:
                    // A primary key is clustered unless it says it isn't, which a table's says; a table type's says when it is.
                    keys.Add(new DeclaredKey(name, on, DeclaredKeyKind.PrimaryKey, IsUnique: true, ModelXml.Property(part, ModelXml.IsClustered) is not { } clustered ? !isType : clustered == "True"));
                    break;
                case ModelXml.SqlUniqueConstraint or ModelXml.SqlTableTypeUniqueConstraint:
                    keys.Add(new DeclaredKey(name, on, DeclaredKeyKind.UniqueConstraint, IsUnique: true, ModelXml.IsTrue(part, ModelXml.IsClustered)));
                    break;
                case ModelXml.SqlIndex or ModelXml.SqlTableTypeIndex:
                    var isUnique = ModelXml.IsTrue(part, ModelXml.IsUnique);
                    var included = Names(part, ModelXml.IncludedColumns);
                    if (name is null || (included.Count > 0 && ModelXml.IsTrue(part, ModelXml.IsClustered)) || (!isUnique && ModelXml.IsTrue(part, ModelXml.DoIgnoreDuplicateKey)))
                        notRead ??= "an index's clause";
                    keys.Add(new DeclaredKey(name, on, DeclaredKeyKind.Index, isUnique, ModelXml.IsTrue(part, ModelXml.IsClustered)) { Included = included });
                    break;
                case ModelXml.SqlForeignKeyConstraint when ModelXml.References(part, ModelXml.ForeignTable).FirstOrDefault() is { } referenced && referenced.Attribute("ExternalSource") is null:
                    if (Action(part, ModelXml.OnDeleteAction) is not { } onDelete || Action(part, ModelXml.OnUpdateAction) is not { } onUpdate)
                    {
                        notRead ??= "a foreign key's action";
                        break;
                    }

                    foreign.Add(new ForeignKey(name, Names(part, ModelXml.Columns), ElementName.Object(ModelXml.Named(referenced)), Names(part, ModelXml.ForeignColumns))
                    {
                        IsQualified = true,
                        OnDelete = onDelete,
                        OnUpdate = onUpdate,
                    });
                    break;
                case ModelXml.SqlCheckConstraint or ModelXml.SqlTableTypeCheckConstraint or ModelXml.SqlDefaultConstraint or ModelXml.SqlTableTypeDefaultConstraint:
                    if (name is not null)
                        names.Add(new DeclaredName(name));
                    break;
                default:
                    notRead ??= "a part of another kind";
                    break;
            }
        }

        return new TableCreation([.. keys], [.. foreign], [.. names])
        {
            NotRead = notRead,
            Identity = identities.Count == 0 ? null : new IdentityNumbers(seed ?? 1, increment ?? 1),
            PlacesLargeValues = ModelXml.References(table, ModelXml.FilegroupForTextImage).Any(),
        };

        decimal? Numbered(string property) => identities.Count == 0 || ModelXml.Property(identities[0], property) is not { } written ? 1 : Whole(written);

        // As a folder's: two of one kind on a column may be refused as one written twice, and so may a key and an index.
        bool HasTwoOnOneColumn() => own.SelectMany(p => p.On.Select(d => owners[d]).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).Select(c => (Column: c, Kind: Kind(p.Part)))).GroupBy(p => p).Any(g => g.Count() > 1);

        static string Kind(XElement part) => ModelXml.TypeOf(part) switch
        {
            ModelXml.SqlPrimaryKeyConstraint or ModelXml.SqlUniqueConstraint or ModelXml.SqlIndex => "key",
            ModelXml.SqlTableTypePrimaryKeyConstraint or ModelXml.SqlTableTypeUniqueConstraint or ModelXml.SqlTableTypeIndex => "key",
            var other => other,
        };
    }

    /// <summary>What each inline part was written in, by its <c>Disambiguator</c>: a column, by name, or the table itself, as the empty name.</summary>
    /// <param name="table">A table's or table type's element.</param>
    public static Dictionary<string, string> Owners(XElement table)
    {
        var owners = ModelXml.Disambiguators(table).Distinct(StringComparer.Ordinal).ToDictionary(d => d, _ => "", StringComparer.Ordinal);
        foreach (var column in ModelXml.Elements(table, ModelXml.Columns))
        {
            foreach (var disambiguator in ModelXml.Disambiguators(column))
                owners[disambiguator] = ElementName.Last(ModelXml.Named(column));
        }

        return owners;
    }

    /// <summary>The first property, relationship or element that isn't known, in <paramref name="element"/> or what it holds.</summary>
    private static string? NotRead(XElement element)
    {
        if (!Known.TryGetValue(ModelXml.TypeOf(element), out var known))
            return ModelXml.TypeOf(element);
        foreach (var child in element.Elements())
        {
            if (child.Name != ModelXml.Name("Property") && child.Name != ModelXml.Name("Relationship"))
                continue;
            var name = (string?)child.Attribute("Name") ?? "";
            if (!known.Contains(name, StringComparer.Ordinal))
                return name;
            if ((name is ModelXml.Filegroup or ModelXml.FilegroupForTextImage) && ModelXml.References(element, name).Any(f => ModelXml.NameOf(f) != "[PRIMARY]"))
                return name;
        }

        return element.Elements(ModelXml.Name("Relationship")).SelectMany(r => r.Elements(ModelXml.Name("Entry"))).SelectMany(e => e.Elements(ModelXml.Name("Element")))
            .Select(NotRead)
            .FirstOrDefault(n => n is not null);
    }

    /// <summary>What a foreign key does, by the number of its <c>SqlForeignKeyAction</c> (observed); null for one it doesn't know.</summary>
    private static ForeignKeyAction? Action(XElement key, string property) => ModelXml.Property(key, property) switch
    {
        null or "0" => ForeignKeyAction.None,
        "1" => ForeignKeyAction.Cascade,
        "2" => ForeignKeyAction.SetNull,
        "3" => ForeignKeyAction.SetDefault,
        _ => null,
    };

    private static decimal? Whole(string written) => decimal.TryParse(written, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static Collections.EquatableArray<string> Names(XElement part, string relationship) => [.. ModelXml.References(part, relationship).Select(c => ElementName.Last(ModelXml.Named(c)))];

    /// <summary>
    /// The columns of a key or index, in key order; null where the package leaves one empty, as one of Microsoft's <c>msdb</c> does, or lists none. By the columns that are left
    /// it would be a key of fewer, which holds of fewer tables, and by none the table would have one row.
    /// </summary>
    /// <param name="part">The key's or index's element.</param>
    public static Collections.EquatableArray<string>? KeyColumns(XElement part)
    {
        var columns = ModelXml.Elements(part, ModelXml.ColumnSpecifications)
            .Select(spec => ModelXml.References(spec, ModelXml.Column).Select(ModelXml.NameOf).FirstOrDefault())
            .ToList();
        return columns.Count == 0 || columns.Contains(null) ? null : [.. columns.OfType<string>().Select(ElementName.Last)];
    }
}

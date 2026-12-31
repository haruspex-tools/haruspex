using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// How a name written without a schema is resolved among the project's objects, by where it is written
/// (<see cref="SchemaSearch"/>). In a module's definition SQL Server looks in the module's schema and then in <c>dbo</c>, so
/// the name means the one object it finds there, or none. Anywhere else it looks in the caller's default schema and then in
/// <c>dbo</c>, and the source can't say who calls; so when exactly one schema of the project has an object of that name, a
/// statement that runs at all has read that one, and when more do, which it reads depends on the caller. A name that SQL Server
/// keeps for an object of its own is none of the project's, and is asked about first (<see cref="ServerNames"/>).
/// </summary>
public static class SchemaNames
{
    /// <summary>
    /// What a name without a schema means among <paramref name="objects"/>, compared as the collation compares names: the one object of that
    /// name the search finds; several, in the order of their full names and then their kinds, so a message that lists them is
    /// stable; or none, when it means <c>dbo</c>'s, the last schema looked in.
    /// </summary>
    /// <param name="objects">The objects of the kinds the name may be.</param>
    /// <param name="name">The name as written, without a schema.</param>
    /// <param name="search">Where the name is written, which says where SQL Server looks for it.</param>
    /// <param name="names">How the database's collation compares names (<see cref="DatabaseModel.Names"/>).</param>
    /// <param name="changes">
    /// The statements that may make a name appear or take one away in the set of names the objects are in
    /// (<see cref="DatabaseModel.NameChangesIn"/>): where one may affect the name, it is a <see cref="ChangedName"/>.
    /// </param>
    /// <remarks>
    /// A statement may affect the name when it names it in a schema the search may look in up to the one where it finds it: in a
    /// module's definition, the module's schema, and <c>dbo</c> too when the module's has none of that name; where the caller decides,
    /// any schema. One written without a schema may be in any. So the name means what the model says only until the statement runs,
    /// or only after, and no claim rests on either (observed: NameChangeObservationTests). One that may take away any object affects only
    /// a name that finds one.
    /// </remarks>
    public static SchemaNameResolution Resolve(IEnumerable<SchemaObject> objects, string name, SchemaSearch search, IEnumerable<NameChange> changes, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(names);

        // Every object the collation may take for the name, with whether it surely does (observed:
        // A_name_the_database_decides_is_compared_by_its_collations_rules).
        List<(SchemaObject Named, NameMatch Match)> candidates =
        [
            .. objects
                .Select(o => (Named: o, Match: names.Compare(o.Name.Name, name)))
                .Where(c => c.Match != NameMatch.Different)
                .OrderBy(c => c.Named.Name.ToString(), StringComparer.Ordinal)
                .ThenBy(c => Kind(c.Named), StringComparer.Ordinal),
        ];

        // In a module's definition, its own schema's object if it has one, and otherwise dbo's: no other schema's is read,
        // whoever calls (observed: A_name_the_procedures_schema_lacks_is_dbos_and_never_another_schemas). An object of its schema
        // the collation may or may not take for the name is read only where dbo has none it may take: otherwise either may be.
        string[]? searched = null;
        if (search.Own is { } own)
        {
            var mine = InSchema(candidates, own, names);
            var sure = mine.Where(c => c.Match == NameMatch.Same).ToList();
            var dbo = InSchema(candidates, "dbo", names);
            searched = mine.Count > 0 && (sure.Count > 0 || dbo.Count == 0) ? [own] : [own, "dbo"];
            if (sure.Count > 0)
                candidates = sure;
            else if (mine.Count > 0 && dbo.Count > 0 && !NameComparison.Folds(own, "dbo"))
                return Unsure([.. mine, .. dbo]);
            else
                candidates = mine.Count > 0 ? mine : dbo;
        }

        // An object of a schema that surely has the name is the one there: another of that schema that only may have it is another name's.
        candidates = [.. candidates.Where(c => c.Match == NameMatch.Same || !candidates.Any(o => o.Match == NameMatch.Same && NameComparison.Folds(o.Named.Name.Schema, c.Named.Name.Schema)))];

        List<NameChange> affecting = [.. changes.Where(c => (searched is null ? c.MayName(name, names) : searched.Any(s => c.MayName(s, name, names))) && !(c is { Name: null, Appears: false } && candidates.Count == 0))];
        if (affecting.Count > 0)
            return new ChangedName([.. affecting], [.. candidates.Select(c => c.Named)]);

        return candidates switch
        {
            [] => new NoObject(new ObjectName("dbo", name)),
            [var one] => new OneObject(one.Named),
            _ => new SeveralObjects([.. candidates.Select(c => c.Named)]),
        };

        UnsureObjects Unsure(List<(SchemaObject Named, NameMatch Match)> either) => new([.. either.Select(c => c.Named)], names.Describe);
    }

    /// <summary>
    /// The candidates in <paramref name="schema"/>, each with the lesser of its name's match and its schema's: an object of a
    /// schema the collation may or may not take for the one written may or may not be the one meant.
    /// </summary>
    private static List<(SchemaObject Named, NameMatch Match)> InSchema(List<(SchemaObject Named, NameMatch Match)> candidates, string schema, NameComparison names) =>
        [
            .. candidates
                .Select(c => (c.Named, Match: (NameMatch)Math.Min((int)c.Match, (int)names.Compare(c.Named.Name.Schema, schema))))
                .Where(c => c.Match != NameMatch.Different),
        ];

    /// <summary>What an object of the schema is, in a word for messages: <c>table</c>, <c>view</c>, <c>function</c> and the rest.</summary>
    /// <param name="named">The object.</param>
    public static string Kind(SchemaObject named) => named switch
    {
        Table => "table",
        View => "view",
        Synonym => "synonym",
        Function => "function",
        Procedure => "procedure",
        Trigger => "trigger",
        UserType => "type",
        XmlSchemaCollection => "XML schema collection",
        Sequence => "sequence",
        OtherObject { Kind: var other } => other switch
        {
            OtherObjectKind.Aggregate => "aggregate",
            OtherObjectKind.Queue => "queue",
            OtherObjectKind.Rule => "rule",
            OtherObjectKind.Default => "default",
            OtherObjectKind.SecurityPolicy => "security policy",
        },
    };
}

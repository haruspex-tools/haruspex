using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// The table that a foreign key in a <c>CREATE SCHEMA</c> names without a schema: one that the statement itself makes in its schema, where the database takes the name for that
/// table's, and otherwise one of <c>dbo</c> (observed: <c>NameClaimObservationTests</c>, SQL Server 2025). The text alone doesn't say which, as the collation compares the names, so
/// the name stays as written, beside the tables it may be, and is settled by <see cref="Meant"/> where the collation is known.
/// </summary>
public sealed class ReferencedName : SchemaObjectName
{
    private readonly string schema;
    private readonly IReadOnlyList<SchemaObjectName> own;

    /// <summary>Such a name.</summary>
    /// <param name="written">The name as the key writes it.</param>
    /// <param name="schema">The schema the statement makes.</param>
    /// <param name="own">The names of the tables the statement makes, as it writes them.</param>
    internal ReferencedName(SchemaObjectName written, string schema, IReadOnlyList<SchemaObjectName> own)
    {
        this.schema = schema;
        this.own = own;
        foreach (var part in written.Identifiers)
            Identifiers.Add(part);
        ScriptTokenStream = written.ScriptTokenStream;
        FirstTokenIndex = written.FirstTokenIndex;
        LastTokenIndex = written.LastTokenIndex;
    }

    /// <summary>
    /// The tables that a foreign key's name may mean: one, or several where the collation doesn't say which. A name that no <c>CREATE SCHEMA</c> holds is what
    /// <see cref="SyntaxReader.Name"/> gives.
    /// </summary>
    /// <param name="name">The name as the tree holds it.</param>
    /// <param name="names">How the database compares names.</param>
    public static IReadOnlyList<ObjectName> Meant(SchemaObjectName name, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(names);
        if (name is not ReferencedName referenced)
            return [SyntaxReader.Name(name)];
        var written = name.BaseIdentifier.Value;
        List<(ObjectName Name, NameMatch Match)> may = [.. referenced.own
            .Select(o => (Name: new ObjectName(o.SchemaIdentifier?.Value ?? referenced.schema, o.BaseIdentifier.Value), Match: Both(names, o, written, referenced.schema)))
            .Where(o => o.Match != NameMatch.Different)];
        return may.Find(o => o.Match == NameMatch.Same) is { Name: { Name: not null } surely } ? [surely] : [.. may.Select(o => o.Name), SyntaxReader.Name(name)];
    }

    private static NameMatch Both(NameComparison names, SchemaObjectName own, string written, string schema)
    {
        var there = own.SchemaIdentifier is { Value: var given } ? names.Compare(given, schema) : NameMatch.Same;
        var named = names.Compare(own.BaseIdentifier.Value, written);
        return there == NameMatch.Different || named == NameMatch.Different ? NameMatch.Different : there == NameMatch.Same ? named : there;
    }
}

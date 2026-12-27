using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A table source in a FROM clause, bound.</summary>
/// <param name="Alias">The name columns are qualified by: the alias, or the table's name without one; null for a source that has neither.</param>
/// <param name="Target">What it reads.</param>
/// <param name="Optional">Set when it is on an outer join's or an <c>OUTER APPLY</c>'s optional side.</param>
/// <param name="Syntax">The table reference it was bound from.</param>
public sealed record BoundSource(string? Alias, SourceTarget Target, OptionalSide? Optional, TableReference Syntax)
{
    /// <summary>
    /// Whether it is read <c>FOR SYSTEM_TIME</c>, in any form, which returns a system-versioned table's history rows too. On a view it
    /// applies to every table under it. No constraint of the table judged such a row, so none proves anything of it, and no key holds:
    /// <c>ALL</c> and its kind return one row per version of a key, and <c>AS OF</c> can meet a row in both the table and its history.
    /// </summary>
    public bool History { get; init; }

    /// <summary>Whether that is in a form other than <c>AS OF</c>, which returns a row for each version of a key, so that a lookup by a whole key is a list.</summary>
    public bool HasVersions { get; init; }

    /// <summary>
    /// Whether it is read with a <c>NOLOCK</c> or <c>READUNCOMMITTED</c> hint, which on a view applies to every table under it. A
    /// scan under read-uncommitted can return a row twice, or miss one, while pages split, so no key of it holds; and it can return a
    /// row that a <c>CHECK</c> is about to refuse, so none proves anything of it.
    /// </summary>
    public bool Uncommitted { get; init; }

    /// <summary>How a hint of its own, or of a join in its FROM clause, has it scanned; null when none does.</summary>
    public ScanHint? Scan { get; init; }

    /// <summary>
    /// Whether only the session that reads it can write it, a temporary table or a table variable, so that no other moves its rows while a
    /// scan reads them. A global temporary table (<c>##t</c>) is anyone's.
    /// </summary>
    public bool IsTheSessionsOwn => Target is RelationTarget { Relation: TableVariable or TemporaryTable { Name: ['#', not '#', ..] } };

    /// <summary>
    /// The full name it is known by, when it has no alias and names an object of this database, a temporary table or a
    /// table-valued function: what a column of three parts names it by. Null for a source with an alias, which hides the name
    /// (observed: An_alias_hides_a_tables_full_name), for a CTE (observed: A_cte_has_no_full_name), a derived table and the
    /// other relations a body makes, and for a name whose schema can't be told.
    /// </summary>
    public ExposedName? Exposed { get; init; }

    /// <summary>
    /// Whether it names a synonym without an alias, so that what it is known by outside its query (the key <c>FOR JSON AUTO</c>
    /// gives its array) is the synonym's target as <c>CREATE SYNONYM</c> wrote it, not the name the FROM writes (observed:
    /// A_synonym_without_an_alias_is_keyed_by_its_target_as_the_synonym_writes_it).
    /// </summary>
    public bool NamesSynonym { get; init; }

    /// <summary>Whether it is written as one of the system's views (<c>sys.objects</c>, <c>INFORMATION_SCHEMA.TABLES</c>), which the project may not hold and no column of which is masked.</summary>
    /// <param name="model">The project's model.</param>
    public bool IsSystemView(DatabaseModel model) =>
        Syntax is NamedTableReference { SchemaObject: { ServerIdentifier: null, SchemaIdentifier.Value: { } schema } name }
        && SystemViews.IsSystemSchema(schema, SystemViews.NamesIn(model, name.DatabaseIdentifier?.Value));

    /// <summary>
    /// Whether it is read through a synonym, with an alias or without. SQL Server checks a column against the synonym's target
    /// when the module is created, if the target is there then (207 at CREATE for one it lacks), and defers the statement if it
    /// isn't. The target it checks against is whatever the synonym names in the database the module is created in, which a
    /// synonym can change on its own (<c>DROP SYNONYM</c>, then <c>CREATE SYNONYM</c> for another object), so the columns the model
    /// gives the target may not be those the server sees. HAR2110 says nothing of a column read through one: only cautious, as
    /// the server refuses such a column whenever the target it finds lacks it.
    /// </summary>
    public bool ThroughSynonym { get; init; }

    /// <summary>
    /// The name the FROM writes it by: its alias, or else its name's parts as written, joined by dots, without brackets and in
    /// the FROM's case (<c>dbo.Orders</c>, <c>#t</c>, <c>@t</c>); what <c>FOR JSON AUTO</c> keys a table's array by (observed:
    /// A_source_without_an_alias_is_keyed_by_its_name_as_the_from_clause_writes_it). Null for a source that writes none, for a
    /// name with an empty part (<c>db..t</c>), and for a synonym without an alias (<see cref="NamesSynonym"/>), none of which
    /// was observed to key by the name written.
    /// </summary>
    public string? WrittenName => Syntax switch
    {
        TableReferenceWithAlias { Alias: { } alias } => alias.Value,
        _ when NamesSynonym => null,
        NamedTableReference named => Joined(named.SchemaObject),
        SchemaObjectFunctionTableReference function => Joined(function.SchemaObject),
        VariableTableReference variable => variable.Variable.Name,
        _ => null,
    };

    private static string? Joined(SchemaObjectName name) =>
        name.Identifiers.Any(i => string.IsNullOrEmpty(i?.Value)) ? null : string.Join('.', name.Identifiers.Select(i => i.Value));
}

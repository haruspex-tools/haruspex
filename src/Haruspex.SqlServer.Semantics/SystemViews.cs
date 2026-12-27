using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The system's views, which every database has and <c>master.dacpac</c> lists: a two-part name in <c>sys</c> or
/// <c>INFORMATION_SCHEMA</c> that the project doesn't define is looked for in the <c>master</c> database the source holds. That
/// package lists each view's columns by name but types none of them (observed: every column of its 616 <c>sys</c> views is an
/// untyped <c>SqlComputedColumn</c>), so a column read from one is unknown, for that reason.
/// </summary>
public static class SystemViews
{
    /// <summary>The name a reference gives the master database (<c>DatabaseVariableLiteralValue="master"</c>).</summary>
    public const string Master = "master";

    /// <summary>
    /// Whether a schema is surely one of the system's, whose views every database has. Where case tells names apart, <c>SYS</c> and
    /// <c>Information_Schema</c> are schemas a project may make (observed: <c>A_schema_named_as_the_systems_in_another_case_is_a_projects_own</c>).
    /// </summary>
    /// <param name="schema">The schema's name, as written.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool IsSystemSchema(string schema, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(names);
        return names.Compare("sys", schema) == NameMatch.Same || names.Compare("INFORMATION_SCHEMA", schema) == NameMatch.Same;
    }

    /// <summary>
    /// How the database a name writes compares names, which says what its schemas are: this one's where none is written, another's own, and unknown where the
    /// source doesn't hold it (observed: <c>Another_databases_schemas_are_told_apart_by_its_own_collation</c>).
    /// </summary>
    /// <param name="model">The project's model.</param>
    /// <param name="database">The database's name, as written; null for this one.</param>
    public static NameComparison NamesIn(DatabaseModel model, string? database)
    {
        ArgumentNullException.ThrowIfNull(model);
        return database is null ? model.Names : model.Databases.TryGetValue(database, out var other) ? other.Names : NameComparison.For(null);
    }
}

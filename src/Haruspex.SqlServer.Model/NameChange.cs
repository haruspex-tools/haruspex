using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A statement that may make an object of a name appear in a schema, or take one away, after the definitions the model holds: a
/// <c>DROP</c>, a <c>CREATE</c> that isn't a definition of the model's, <c>ALTER SCHEMA … TRANSFER</c> or <c>sp_rename</c>, in a
/// module's body, a query file or a deployment script. Each may run at any time, so a name it may affect means what the model says
/// only until it runs, or only after.
/// </summary>
/// <remarks>
/// <para>
/// A name written without a schema finds the first schema that has an object of that name (<c>SchemaNames</c> in
/// Haruspex.SqlServer.Semantics). So taking an object away from a schema searched first makes the name mean one of a schema searched
/// later, and making one there makes the name mean it (observed: A_name_a_body_takes_away_is_read_from_dbo_afterwards and
/// A_name_a_body_makes_is_read_in_place_of_dbos). The kind of object doesn't matter (<see cref="NameSet.Objects"/>), so it isn't
/// recorded.
/// </para>
/// <para>
/// A target written without a schema is the executing user's default schema's, never the module's (observed:
/// A_name_a_body_makes_or_drops_without_a_schema_is_the_callers), so its <see cref="Schema"/> is null: it may be in any schema.
/// </para>
/// </remarks>
/// <param name="Space">The set of names it is in.</param>
/// <param name="Schema">The schema it names; null when written without one.</param>
/// <param name="Name">The name, without its schema.</param>
/// <param name="Appears">Whether it may make an object of the name; otherwise it may take one away.</param>
/// <param name="Statement">The statement as T-SQL writes it, in capitals: <c>DROP VIEW</c>, <c>ALTER SCHEMA … TRANSFER</c>.</param>
/// <param name="At">Where the statement is.</param>
/// <param name="From">
/// For a name that appears by a move or a rename, the object it was: its triggers and its rows come with it. For a synonym, what it stands for. Written without a
/// schema in a body, it is the caller's, and <paramref name="FromAnySchema"/> is set: the object may be that of any schema, and
/// <c>dbo</c>'s is given here.
/// </param>
/// <param name="FromAnySchema">Whether <paramref name="From"/> was written without a schema in a body, so may be of any schema.</param>
public sealed record NameChange(
    NameSet Space, string? Schema, string Name, bool Appears, string Statement, SourceLocation At, ObjectName? From = null, bool FromAnySchema = false)
{
    /// <summary>Whether it may be of <paramref name="name"/> in <paramref name="schema"/>: its name, in that schema or written without one.</summary>
    public bool Names(string schema, string name) =>
        NameComparison.Folds(Name, name) && (Schema is null || NameComparison.Folds(Schema, schema));

    /// <summary>
    /// Whether what the name then stands for isn't known, so that a write through it can't be followed to the triggers it fires: a view, whose tables aren't
    /// read, or what a statement that can't be read makes.
    /// </summary>
    public bool IsUnfollowed { get; init; }

    /// <summary>
    /// Whether the statement makes nothing and needs the object, which the source doesn't define: <c>ALTER TABLE arch.stock</c> says that the
    /// database has one, so a name without a schema in a module of <c>arch</c> means it.
    /// </summary>
    public bool IsNeeded { get; init; }

    /// <summary>
    /// Whether it may be of <paramref name="name"/> in <paramref name="schema"/> where names compare as <paramref name="names"/> does:
    /// unless the collation tells its name or its schema from them.
    /// </summary>
    public bool MayName(string schema, string name, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Compare(Name, name) != NameMatch.Different && (Schema is null || names.Compare(Schema, schema) != NameMatch.Different);
    }
}

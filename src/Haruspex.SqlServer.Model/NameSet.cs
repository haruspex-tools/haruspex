namespace Haruspex.SqlServer.Model;

/// <summary>
/// The sets of names a schema keeps apart: one object of a name in a schema per set. A name that a statement makes or takes away in
/// one set changes nothing a name of another set means (<see cref="NameChange"/>).
/// </summary>
public enum NameSet
{
    /// <summary>
    /// What <c>sys.objects</c> lists: tables, views, synonyms, functions, procedures, sequences, constraints and the rest. Every kind
    /// takes the name in its schema: with a procedure <c>loft.ant</c>, a module of <c>loft</c> that reads <c>ant</c> fails rather
    /// than read <c>dbo.ant</c> (observed: A_procedure_takes_its_name_in_its_schema_from_a_table_of_dbo).
    /// </summary>
    Objects,

    /// <summary>Alias, CLR and table types (<c>sys.types</c>).</summary>
    Types,

    /// <summary>XML schema collections.</summary>
    XmlSchemaCollections,
}

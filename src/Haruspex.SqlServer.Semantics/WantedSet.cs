namespace Haruspex.SqlServer.Semantics;

/// <summary>The sets of names SQL Server keeps apart.</summary>
public enum WantedSet
{
    /// <summary>Tables, views, procedures, functions, synonyms, sequences, DML triggers and the rest of <c>sys.objects</c>.</summary>
    Objects,

    /// <summary>Alias, table and CLR types.</summary>
    Types,

    /// <summary>XML schema collections.</summary>
    XmlSchemaCollections,

    /// <summary>Assemblies.</summary>
    Assemblies,

    /// <summary>Triggers on the database.</summary>
    DatabaseTriggers,

    /// <summary>Triggers on the server.</summary>
    ServerTriggers,
}

namespace Haruspex.SqlServer.Sources;

/// <summary>The kinds of module that a script's statements may run.</summary>
internal enum ModuleKind
{
    /// <summary>A procedure.</summary>
    Procedure,

    /// <summary>A trigger on a table or a view.</summary>
    TableTrigger,

    /// <summary>A trigger on the database or the server.</summary>
    DatabaseTrigger,
}

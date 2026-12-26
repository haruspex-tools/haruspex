namespace Haruspex.SqlServer.Sources;

/// <summary>What a script ran that may run a procedure or fire a trigger.</summary>
[Flags]
internal enum ModuleRuns
{
    /// <summary>Nothing that may.</summary>
    None = 0,

    /// <summary>An <c>EXEC</c>, of a procedure or of a string, which may run one.</summary>
    Procedure = 1,

    /// <summary>An <c>EXEC</c> inside <c>TRY</c>, which keeps from the script's caller the error the procedure raises.</summary>
    TriedProcedure = 2,

    /// <summary>A statement that writes rows, which may fire a trigger on a table or a view.</summary>
    Write = 4,

    /// <summary>
    /// The validation itself, an <c>ALTER TABLE</c>, which may fire a trigger on the database or the server. Every other statement that may fire one adds nothing to that,
    /// so none is looked for.
    /// </summary>
    Validation = 8,
}

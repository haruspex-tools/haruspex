namespace Haruspex.Emit.Types.Model;

/// <summary>
/// Every global type the module may name, each member's own name being the type's. A procedure or type of the same name would
/// silently take its place in the module's own fields (<c>export type Date = …</c>), so the printer writes such a one through
/// <c>globalThis</c>. The closed list is what makes that certain: the model can name no global outside it, and the tests run over
/// its every member.
/// </summary>
internal enum GlobalType
{
    /// <summary>A rowset's date and time, as the mssql driver hands it over.</summary>
    Date,

    /// <summary>A binary value, in a rowset and as a parameter: a global of Node's, as the driver is.</summary>
    Buffer,

    /// <summary>An object whose keys are data.</summary>
    Record,
}

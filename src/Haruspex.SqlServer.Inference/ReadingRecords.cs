using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a reading of a table-valued function says beside what it returns: the warnings it gives, and the unknowns it assigns to variables and columns of a declared type (<see cref="AssignedUnknowns"/>), which may
/// name a place in the call's arguments. Each is kept with the reading and given again for each call, with the call's own places.
/// </summary>
/// <remarks>A reading inside another adds to the other's, a kept one too, so a call that finds the outer one kept is given all of it.</remarks>
internal sealed class ReadingRecords
{
    private readonly HashSet<WarningLog.Held> warned = [];
    private readonly HashSet<(string Place, IrUnknownReason Reason, string Detail)> assigned = [];

    /// <summary>The warnings of its reading that settled (<see cref="WarningLog"/>), each once, in the order they were given.</summary>
    public List<WarningLog.Held> Warnings { get; } = [];

    /// <summary>The unknowns assigned, each once, in the order they were.</summary>
    public List<(string Place, IrUnknownReason Reason, string Detail)> Assigned { get; } = [];

    /// <summary>Keeps a warning.</summary>
    public void Add(WarningLog.Held warning)
    {
        if (warned.Add(warning))
            Warnings.Add(warning);
    }

    /// <summary>Keeps an unknown.</summary>
    public void Add((string Place, IrUnknownReason Reason, string Detail) unknown)
    {
        if (assigned.Add(unknown))
            Assigned.Add(unknown);
    }
}

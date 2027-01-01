using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// What a read keeps of a source beside what the model says, for a graph of its objects: its statements as they were parsed, and where each came from
/// (<see cref="DatabaseModel.Kept"/>).
/// </summary>
/// <param name="Statements">
/// Each script's statements in the order read, but those that define a module; and for each element of a package but a module, the statement that would declare it.
/// </param>
/// <param name="NotRead">Each element of a package that may name an object and can't be given as a statement.</param>
public sealed record KeptSource(EquatableArray<KeptStatement> Statements, EquatableArray<UnkeptElement> NotRead)
{
    /// <summary>
    /// Every definition of a procedure, a function or a view that a script holds, deployment scripts included, in the order read: the model holds one of each name
    /// (<see cref="Redefinition"/>).
    /// </summary>
    public EquatableArray<Module> Definitions { get; init; } = [];

    /// <summary>Each script's statements that define a procedure, a function, a view or a trigger, in the order read: what creating the module sets off is the script's.</summary>
    public EquatableArray<KeptStatement> Modules { get; init; } = [];

    /// <summary>The objects of the kinds the model doesn't hold, in the order read.</summary>
    public EquatableArray<OtherObject> Others { get; init; } = [];

    /// <summary>
    /// The scripts and the packages of the other projects and packages of the same database, as a location names them: what they define is only referred to by the source read.
    /// </summary>
    public EquatableArray<string> References { get; init; } = [];

    /// <summary>
    /// Whether the variable <c>$(DatabaseName)</c> surely is this database: it is in a project whose scripts never set it, since a deployment gives it the name of the
    /// database it deploys to (observed: a build resolves <c>[$(DatabaseName)].dbo.t</c> to the project's own <c>dbo.t</c>).
    /// </summary>
    public bool NamesItsDatabase { get; init; }

    /// <summary>Whether what is at <paramref name="at"/> is another project's or package's of the same database.</summary>
    /// <param name="at">Where it is defined.</param>
    public bool IsReferred(SourceSpan at)
    {
        ArgumentNullException.ThrowIfNull(at);
        var package = at.File.Split('/')[0];
        return References.Any(r => r == at.File || r == package);
    }
}

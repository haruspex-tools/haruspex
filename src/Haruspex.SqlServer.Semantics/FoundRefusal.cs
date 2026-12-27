namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The first refusal of a definition, in the order SQL Server reports them, and whether it is the error the server surely gives.
/// Where it isn't, the definition names something that may not exist when it is created: a view or inline function is refused for that name
/// first, and any other module may be created and fail when it runs (decision 0232).
/// </summary>
/// <param name="Why">The refusal.</param>
/// <param name="Sure">Whether everything the definition names is the project's, so that this is the error SQL Server gives.</param>
public sealed record FoundRefusal(ModuleRefusal Why, bool Sure)
{
    /// <summary>Whether it is only for another object of the project that the server refuses, which has the warning: correcting that one creates both.</summary>
    public bool IsForAnother { get; init; }
}

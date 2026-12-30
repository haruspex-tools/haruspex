namespace Haruspex.SqlServer.Semantics;

/// <summary>The project has no function of the name the call gives, or the name is, or may be, the server's own (<see cref="Model.ServerNames"/>).</summary>
public sealed record MissingCallee : Callee
{
    /// <summary>Why the call means no function of the project's though it may have one of the name; null where it has none.</summary>
    public string? Why { get; init; }
}

using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A statement may change which function the call's name means (<see cref="ChangedName"/>).</summary>
/// <param name="Change">The first such statement.</param>
public sealed record ChangedCallee(NameChange Change) : Callee;

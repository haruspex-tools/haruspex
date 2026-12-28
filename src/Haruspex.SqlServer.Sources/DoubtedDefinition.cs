using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>A definition, or a drop, that a script leaves in a transaction, or after something that may leave one open.</summary>
/// <param name="Space">The set of names it is in; null for an assembly, whose names are the database's.</param>
/// <param name="Name">What it defines; an assembly's schema is empty.</param>
/// <param name="Runs">What the script says of the transaction.</param>
internal sealed record DoubtedDefinition(NameSet? Space, ObjectName Name, DefinitionRuns Runs);

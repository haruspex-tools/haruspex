using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A chain that is too deep: its objects, from the one that reads the others.</summary>
/// <param name="Objects">The objects, in order.</param>
/// <param name="Levels">Their depths added up.</param>
public sealed record ObjectChain(EquatableArray<SchemaObject> Objects, int Levels)
{
    /// <summary>What a message says of it.</summary>
    public string Message
    {
        get
        {
            var names = Objects.Count <= 4
                ? string.Join(", which uses ", Objects.Select(o => o.Name))
                : $"{Objects[0].Name}, which uses {Objects[1].Name}, which uses {Objects[2].Name}, and so on to {Objects[^1].Name}, {Objects.Count} objects in all";
            return $"These objects use each other in too deep a chain: {names}. Their SQL is {Levels} levels deep added up, and haruspex reads {SqlDepth.Most}. That is a limit of haruspex's own, so that it doesn't run out of stack; SQL Server may accept them. Shorten the chain, or leave its objects out of the source.";
        }
    }
}

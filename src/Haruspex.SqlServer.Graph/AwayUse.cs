using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>A name of another database or server that a body uses.</summary>
/// <param name="Body">The body.</param>
/// <param name="Name">The name; where the body reaches it by a synonym or a view, what is done to that.</param>
/// <param name="Through">The id of what the body names.</param>
internal sealed record AwayUse(ReadBody Body, WrittenName Name, string Through);

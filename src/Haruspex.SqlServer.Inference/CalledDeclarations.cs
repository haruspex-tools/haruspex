using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The procedures with declared results that the bodies read call, for the config file's check that a declaration is used. One called only under
/// <c>WITH RESULT SETS</c> or <c>INSERT … EXEC</c> has no effect, since declared results say what a direct call returns
/// (docs/decisions/0287-declared-results-say-what-a-direct-call-returns.md).
/// </summary>
public sealed class CalledDeclarations
{
    private readonly HashSet<ObjectName> direct = [];
    private readonly HashSet<ObjectName> otherwise = [];

    /// <summary>Those called with neither, by a body no such call runs.</summary>
    public IReadOnlyCollection<ObjectName> Direct => direct;

    /// <summary>Those called under either, here or in a caller.</summary>
    public IReadOnlyCollection<ObjectName> Otherwise => otherwise;

    internal void Add(ObjectName name, bool direct) => (direct ? this.direct : otherwise).Add(name);
}

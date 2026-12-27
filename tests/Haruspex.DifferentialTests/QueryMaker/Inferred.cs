using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>What haruspex makes of one generated procedure: its IR, or why it refused the text.</summary>
internal sealed record Inferred(IrDocument? Ir, string? Refusal)
{
    /// <summary>The messages of the warnings that say SQL Server refuses to create the procedure (<see cref="RefusalCheck.Says"/>).</summary>
    public IReadOnlyList<string> Refusals { get; init; } = [];

    /// <summary>Whether haruspex warns that JSON without its array wrapper may be several objects (HAR2111, decision 0240).</summary>
    public bool SeveralObjects { get; init; }

    /// <summary>What haruspex threw instead of an answer, by its signature and its message, which is always a bug; otherwise null.</summary>
    public (string Signature, string Message)? Crash { get; init; }

    /// <summary>Whether the results are listed and nothing in the procedure is unknown.</summary>
    public bool Typed => Object is { Results: not null } target && !Ir!.Unknowns.Any(u => u.Object == target.Id);

    /// <summary>The procedure's object in the IR.</summary>
    public IrObject? Object => Ir?.Objects.SingleOrDefault();
}

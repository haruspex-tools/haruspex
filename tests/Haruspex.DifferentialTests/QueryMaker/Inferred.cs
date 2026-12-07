using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>What haruspex makes of one generated procedure: its IR, or why it refused the text.</summary>
internal sealed record Inferred(IrDocument? Ir, string? Refusal)
{
    /// <summary>The procedure's object in the IR.</summary>
    public IrObject? Object => Ir?.Objects.SingleOrDefault();
}

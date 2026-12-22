using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>IRs made to claim too much, on purpose, to show that the query maker's checks object to a wrong claim.</summary>
internal static class Falsified
{
    /// <summary>The IR with every reason a field may be NULL taken out.</summary>
    public static IrDocument NeverNull(IrDocument ir) =>
        ir with { Types = ir.Types.ToDictionary(t => t.Key, t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f with { NullableBecause = [] })] }, StringComparer.Ordinal) };
}

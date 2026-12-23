using Haruspex.Ir;
using Haruspex.Tests.Snapshotting;

namespace Haruspex.Tests.Inference;

/// <summary>
/// What haruspex claims of a value it has no scalar type for, through everything that takes a value (<see cref="OpaqueSweep"/>).
/// The differential tests' <c>OpaqueSweepGridTests</c> runs every claim on SQL Server.
/// </summary>
public class OpaqueSweepTests
{
    private static readonly Lazy<IReadOnlyList<OpaqueSweep.Said>> Said = new(OpaqueSweep.Infer);

    [Fact]
    public void Every_claim_over_a_value_of_no_scalar_type_is_in_the_snapshot()
    {
        var claims = Said.Value.Where(s => !s.IsNothing).GroupBy(s => s.Use.Taker)
            .Select(g => $"{g.Key}\n" + string.Concat(g.Select(s => $"    {s.Use.Operand} -> {s.Claim}\n")));
        Snapshot.Match(string.Concat(claims), "OpaqueSweepTests.claims", "txt");
    }

    [Fact]
    public void Only_what_gives_json_back_as_it_is_or_builds_it_claims_json_text() =>
        Assert.Equal(OpaqueSweep.KeepJson.Order(StringComparer.Ordinal), Said.Value.Where(s => s.Field?.Type is IrJsonText).Select(s => s.Use.Taker).Distinct().Order(StringComparer.Ordinal));

    [Fact]
    public void Every_unknown_is_listed_with_its_reason() =>
        Assert.Empty(Said.Value.Where(s => s.Field is { Type: IrUnknownType } && s.Unknowns == 0).Select(s => $"{s.Use.Taker} over {s.Use.Operand}"));
}

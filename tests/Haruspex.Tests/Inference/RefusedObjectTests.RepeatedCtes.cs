using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// A WITH that names a CTE twice (239) makes the results unknown for a reason that never asks for a declaration, in a module that may
// fail otherwise too and in one refused only if the collation takes two names for one.
// Why: docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md.
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("procedure", "a", "a", "SELECT * FROM a")]
    [InlineData("procedure", "a", "a", "SELECT a.* FROM a CROSS JOIN dbo.nowhere AS n")]
    [InlineData("procedure", "a", "\u00E1", "SELECT * FROM a")]
    [InlineData("file", "a", "a", "SELECT * FROM a")]
    public void The_results_after_a_with_that_repeats_a_cte_are_unknown_since_the_server_refuses_it(string kind, string first, string second, string read)
    {
        // Whether the second letter is the first under this collation isn't modelled, so the refusal is only possible there.
        var (outcome, reader) = InKind(kind, $"WITH {first} AS (SELECT 1 AS id), {second} AS (SELECT 2 AS qty)", read, "Icelandic_100_CI_AI", null);

        var unknown = Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader && u.Path == "results");
        Assert.Equal(IrUnknownReason.Refused, unknown.Reason);
        Assert.Contains("names the CTE", unknown.Detail, StringComparison.Ordinal);
    }
}

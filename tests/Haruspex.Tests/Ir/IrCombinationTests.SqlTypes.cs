using System.Globalization;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Two parameters only their SQL types tell apart: the combined one is the type both procedures keep every value of, whichever database has it, and
/// where there is none the procedure is left out (docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md).
/// </summary>
public partial class IrCombinationTests
{
    [Theory]
    [InlineData("real", "float", "real")]
    [InlineData("varchar(max)", "nvarchar(max)", "varchar(max)")]
    [InlineData("varchar(50)", "nvarchar(max)", "varchar(50)")]
    [InlineData("nvarchar(50)", "nvarchar(max)", "nvarchar(50)")]
    [InlineData("varchar(max)", "nvarchar(50)", null)]
    public void A_parameter_keeps_the_type_both_procedures_keep_every_value_of(string one, string other, string? kept)
    {
        const string Find = "CREATE PROCEDURE shop.find_orders @at {0} AS SELECT o.order_id FROM shop.orders AS o;";
        static IrDocument Taking(string type) => Infer(string.Format(CultureInfo.InvariantCulture, Find, type));

        foreach (var (baseline, candidate) in new[] { (Taking(one), Taking(other)), (Taking(other), Taking(one)) })
        {
            var combined = Combine(baseline, candidate);
            if (kept is null)
            {
                Assert.Contains("a character outside a code page is changed without an error", Assert.Single(combined.Findings).ToString(), StringComparison.Ordinal);
                continue;
            }

            Assert.Empty(combined.Findings);
            Assert.Equal(kept, ((IrScalar)Parameter(combined.Document, "shop.find_orders", "@at").Type).Sql);
            FitsBoth(combined, baseline, candidate);
        }
    }
}

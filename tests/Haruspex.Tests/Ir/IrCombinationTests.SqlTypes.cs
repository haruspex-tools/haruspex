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

    [Theory]
    [InlineData("datetime2(7)", "datetime2(3)", "datetime2(3) or datetime2(7)")]
    [InlineData("datetime", "datetime2(3)", "datetime2(3)")]
    [InlineData("datetime2(0)", "datetime2(7)", "datetime2(7)")]
    [InlineData("time(3)", "time(7)", "time(7) or time(3)")]
    public void A_date_in_json_takes_either_form_and_one_in_a_row_stays_one_type(string one, string other, string written)
    {
        const string Json = "CREATE PROCEDURE shop.get_order @order_id int AS SELECT TRY_CAST('2026-11-16' AS {0}) AS at FOR JSON PATH;";
        const string Text = "CREATE PROCEDURE shop.get_order @order_id int AS SELECT (SELECT TRY_CAST('2026-11-16' AS {0}) AS at FOR JSON PATH) AS at;";
        const string Row = "CREATE PROCEDURE shop.get_order @order_id int AS SELECT TRY_CAST('2026-11-16' AS {0}) AS at;";
        static IrDocument Getting(string procedure, string type) => Infer(string.Format(CultureInfo.InvariantCulture, procedure.Replace("'2026-11-16'", $"'{(type.StartsWith("time", StringComparison.Ordinal) ? "10:00" : "2026-11-16")}'", StringComparison.Ordinal), type));
        static string Sql(IrType type) => type switch
        {
            IrUnion union => string.Join(" or ", union.Variants.Select(Sql)),
            IrScalar scalar => scalar.Sql!,
            _ => type.ToString(),
        };

        foreach (var procedure in new[] { Json, Text, Row })
        {
            var (baseline, candidate) = (Getting(procedure, one), Getting(procedure, other));
            var combined = Combine(baseline, candidate);

            Assert.Empty(combined.Findings);
            var types = combined.Document.Types.Values.SelectMany(t => t.Fields).Where(f => f.Name == "at" && f.Type is IrScalar or IrUnion).Select(f => Sql(f.Type));
            Assert.Equal([procedure == Row ? other : written], types);
            FitsBoth(combined, baseline, candidate);
        }
    }

    [Fact]
    public void A_key_only_one_lists_is_any_json_where_the_other_may_hold_any_key()
    {
        static IrDocument Holding(bool open, params string[] keys) => Infer(GetOrder) with
        {
            Objects = [new IrObject("shop.held", "held", IrObjectKind.Procedure, "procedures.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrRef("One"), [])])],
            Types = new Dictionary<string, IrObjectType> { ["One"] = new([.. keys.Select(k => new IrField(k, new IrScalar(IrScalarKind.String, null, null), IrPresence.Always, []))]) { Open = open } },
        };

        foreach (var (baseline, candidate) in new[] { (Holding(open: true, "a"), Holding(open: false, "a", "b")), (Holding(open: false, "a", "b"), Holding(open: true, "a")) })
        {
            var combined = Combine(baseline, candidate);

            Assert.Empty(combined.Findings);
            var type = combined.Document.Types["One"];
            Assert.True(type.Open);
            Assert.Equal([("a", typeof(IrScalar), IrPresence.Always), ("b", typeof(IrAnyJson), IrPresence.Optional)], type.Fields.Select(f => (f.Name, f.Type.GetType(), f.Presence)));
            FitsBoth(combined, baseline, candidate);
        }
    }
}

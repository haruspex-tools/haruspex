using System.Text.RegularExpressions;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// A parameter's declared bounds in the generated Zod: checked exactly on the caller's double where only the declared JSON reaches
/// the number, beside its format's own range, and as any bound read from JSON where a result reaches it too. The agreement of each
/// check with the declaration is <see cref="DeclaredBoundsAgreementTests"/>'s.
/// Why: docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md.
/// </summary>
public class ZodDeclaredBoundsTests
{
    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "s.p.@lines");

    private static IrScalar Number(IrFormat? format, IrBound? min, IrBound? max) => new(IrScalarKind.Number, format, null, new IrFacets(Min: min, Max: max));

    private static IrBound At(string value, bool inclusive = true) => new(value, inclusive, Declared);

    /// <summary>
    /// A procedure taking <c>@lines</c> declared to hold <c>Lines</c>, an object whose <c>v</c> is <paramref name="v"/>; and, when
    /// <paramref name="returned"/>, returning <c>Lines</c> as JSON too, as a body that hands the parameter back would.
    /// </summary>
    private static string Emitted(IrScalar v, bool returned = false) => ZodEmitter.Emit(new IrDocument(
        new IrSource("tsql"),
        [new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1",
            [new IrParameter("@lines", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), false, new IrPassedIn()) { Content = new IrRef("Lines") }],
            returned ? [new IrResult(IrEncoding.Json, new IrRef("Lines"), [])] : [])],
        new Dictionary<string, IrObjectType> { ["Lines"] = new([new IrField("v", v, IrPresence.Always, [])]) },
        [])).Expected();

    private static string Field(string ts) => Assert.Single(Regex.Matches(ts, @"\n  v: (?<zod>[^\n]*),\n"), m => m.Groups["zod"].Value is var z && !z.StartsWith('/')).Groups["zod"].Value;

    [Theory]
    [InlineData(null, "0", false, "256", false, "z.number().gt(0).lt(256)")]
    [InlineData(null, "-999.99", true, "-0.000001", true, "z.number().min(-999.99).max(-0.000001)")]
    [InlineData(IrFormat.Int32, "-1000000000000", true, "10", true, "z.int32().min(-1000000000000).max(10)")]
    [InlineData(IrFormat.Int32, "2.5", false, null, false, "z.int32().gt(2.5)")]
    [InlineData(IrFormat.Int64, "0", true, null, false, "z.number().min(0).refine((value) => Number.isInteger(value), { error: \"Not a whole number\" })")]
    public void A_declared_bound_is_checked_as_written_beside_its_format_s_range(IrFormat? format, string? min, bool minInclusive, string? max, bool maxInclusive, string zod) =>
        Assert.Equal(zod, Field(Emitted(Number(format, min is null ? null : At(min, minInclusive), max is null ? null : At(max, maxInclusive)))));

    [Fact]
    public void A_bound_whose_nearest_double_is_written_past_it_is_the_double_inside_it_and_says_so()
    {
        var ts = Emitted(Number(null, At("0.000001"), At("999999999999999868928")));

        Assert.Equal("z.number().min(0.000001).max(999999999999999700000)", Field(ts));
        Assert.Contains("Declared at most 999999999999999868928: 999999999999999700000 is the greatest number JSON.stringify writes as a number at most that.", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_a_result_shares_checks_a_declared_bound_as_any_bound_read_from_json()
    {
        // JSON.parse rounds what the server writes to the nearest double, so only the bound itself, inclusive, is sound there.
        Assert.Equal("z.number().min(0).max(256)", Field(Emitted(Number(null, At("0", inclusive: false), At("256", inclusive: false)), returned: true)));
        Assert.Equal("z.number().max(999999999999999900000)", Field(Emitted(Number(null, null, At("999999999999999868928")), returned: true)));
    }

    [Fact]
    public void A_bound_does_not_change_the_type_a_caller_passes()
    {
        var ts = Emitted(Number(null, At("0"), At("255")));

        Assert.Contains("export type PParams = z.input<typeof PParamsSchema>", ts, StringComparison.Ordinal);
        Assert.Contains("v: z.number().min(0).max(255),", ts, StringComparison.Ordinal);
    }
}

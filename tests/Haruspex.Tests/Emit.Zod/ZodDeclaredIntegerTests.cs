using System.Text.RegularExpressions;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// A whole number in the generated Zod: <c>.refine((value) =&gt; Number.isInteger(value))</c>, after the bounds, where the type
/// doesn't already check it; never <c>.int()</c>, which refuses a whole number past 2^53. The agreement of the check with the
/// declaration is <see cref="DeclaredIntegerAgreementTests"/>'s. Why:
/// docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
/// </summary>
public class ZodDeclaredIntegerTests
{
    private const string Refine = """.refine((value) => Number.isInteger(value), { error: "Not a whole number" })""";

    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "s.p.@lines");

    private static IrScalar Whole(IrFormat? format, IrBound? min = null, IrBound? max = null) =>
        new(IrScalarKind.Number, format, null, new IrFacets(Min: min, Max: max, Whole: new IrWhole(Declared)));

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

    [Fact]
    public void A_whole_number_is_refined_by_number_is_integer_never_int()
    {
        var ts = Emitted(Whole(null));

        Assert.Equal("z.number()" + Refine, Field(ts));
        Assert.DoesNotContain(".int()", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("z.int(", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void The_check_follows_the_declared_bounds() =>
        Assert.Equal("z.number().min(0).lt(256)" + Refine, Field(Emitted(Whole(null, new IrBound("0", true, Declared), new IrBound("256", false, Declared)))));

    /// <summary>
    /// A declared <c>int32</c> is <c>z.int32()</c>, which checks it. A declared <c>int64</c> is a bare number read from JSON, so the
    /// function refines it by its format, and so does a result that shares its type, as it does any bigint read from JSON.
    /// </summary>
    [Fact]
    public void An_int32_checks_it_already_and_a_declared_int64_is_refined_by_its_format()
    {
        Assert.Equal("z.int32()", Field(Emitted(new IrScalar(IrScalarKind.Number, IrFormat.Int32, null))));
        Assert.Equal("z.number()" + Refine, Field(Emitted(new IrScalar(IrScalarKind.Number, IrFormat.Int64, null))));
        Assert.Equal("z.number()" + Refine, Field(Emitted(new IrScalar(IrScalarKind.Number, IrFormat.Int64, null), returned: true)));
    }

    [Fact]
    public void The_check_follows_a_bound_s_note()
    {
        var ts = Emitted(Whole(null, max: new IrBound("999999999999999868928", true, Declared)));

        Assert.Equal("z.number().max(999999999999999700000)" + Refine, Field(ts));
        Assert.Contains("Declared at most 999999999999999868928", ts, StringComparison.Ordinal);
    }

    /// <summary>A whole number's text reads as a whole double, so the same check is sound where <c>JSON.parse</c> reads the number.</summary>
    [Fact]
    public void A_type_a_result_shares_is_refined_alike() =>
        Assert.Equal("z.number()" + Refine, Field(Emitted(Whole(null), returned: true)));

    [Fact]
    public void A_number_that_is_not_whole_is_not_refined() =>
        Assert.Equal("z.number()", Field(Emitted(new IrScalar(IrScalarKind.Number, null, null))));

    [Fact]
    public void The_check_does_not_change_the_type_a_caller_passes() =>
        Assert.Contains("export type PParams = z.input<typeof PParamsSchema>", Emitted(Whole(null)), StringComparison.Ordinal);
}

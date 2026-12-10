using System.Text.RegularExpressions;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// A declared step in the generated Zod: a refine calling the module's <c>isMultipleOf</c>, after the bounds and the whole check,
/// where the caller's number is sent; never Zod's <c>.multipleOf</c>, which takes 1.0500000000000003 as a multiple of 0.01. Where a
/// result shares the type, a note. The agreement of the check with the declaration is <see cref="DeclaredStepAgreementTests"/>'s.
/// Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
/// </summary>
public class ZodDeclaredStepTests
{
    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "s.p.@lines");

    private static IrScalar Stepped(string step, IrBound? min = null, bool whole = false) =>
        new(IrScalarKind.Number, null, null, new IrFacets(Min: min, Whole: whole ? new IrWhole(Declared) : null, Step: new IrStep(step, Declared)));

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
    [InlineData("0.01", "1n, -2")]
    [InlineData("250", "25n, 1")]
    [InlineData("0.3", "3n, -1")]
    [InlineData("1", "1n, 0")]
    public void A_step_is_refined_by_the_module_s_exact_check_never_multiple_of(string step, string arguments)
    {
        var ts = Emitted(Stepped(step));

        Assert.Equal($$"""z.number().refine((value) => isMultipleOf(value, {{arguments}}), { error: "Not a multiple of {{step}}" })""", Field(ts));
        Assert.DoesNotContain(".multipleOf(", ts, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(ts, @"const isMultipleOf = "));
    }

    [Fact]
    public void The_check_follows_the_bounds_and_a_whole_step_stands_for_the_whole_check()
    {
        Assert.Equal(
            """z.number().min(0).refine((value) => isMultipleOf(value, 1n, -2), { error: "Not a multiple of 0.01" })""",
            Field(Emitted(Stepped("0.01", new IrBound("0", true, Declared)))));
        Assert.Equal(
            """z.number().refine((value) => isMultipleOf(value, 5n, 0), { error: "Not a multiple of 5" })""",
            Field(Emitted(Stepped("5", whole: true))));
        Assert.Equal(
            """z.number().refine((value) => Number.isInteger(value), { error: "Not a whole number" }).refine((value) => isMultipleOf(value, 5n, -1), { error: "Not a multiple of 0.5" })""",
            Field(Emitted(Stepped("0.5", whole: true))));
    }

    /// <summary>
    /// Where a result shares the type, the number is one <c>JSON.parse</c> read, whose double may not write the server's text, so the
    /// step is a note and the whole check stays.
    /// </summary>
    [Fact]
    public void Where_a_result_shares_the_type_the_step_is_a_note()
    {
        var ts = Emitted(Stepped("3", whole: true), returned: true);

        Assert.Equal("""z.number().refine((value) => Number.isInteger(value), { error: "Not a whole number" })""", Field(ts));
        Assert.Contains("A multiple of 3, not checked here: JSON.parse rounds the number first", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("isMultipleOf", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_with_no_step_has_no_helper() =>
        Assert.DoesNotContain("isMultipleOf", Emitted(new IrScalar(IrScalarKind.Number, null, null)), StringComparison.Ordinal);
}

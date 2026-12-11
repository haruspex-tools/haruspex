using System.Globalization;
using Haruspex.Tests.Emit.Zod;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// A Valibot module's parameters schemas give each declaration's own verdict on every double the Zod modules' are asked about
/// (<see cref="DeclaredAgreement"/>): the same declared bounds, integers and steps, and the same <c>json</c> parameters, whose verdict
/// is the declaration's and the type's together, with the same seeds and the same variables to set them. Valibot's own checks
/// (<c>v.minValue</c>, <c>v.integer</c>) and the shared helpers (<c>isMultipleOf</c>, <c>jsonTypeChanges</c>) are run, against the
/// pinned Valibot, so a lowering that dropped one of them, or a check of Valibot's that decided otherwise than Zod's, fails here.
/// </summary>
public class ValibotNumberAgreementTests
{
    private static int Seed(string variable, int unset) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : unset;

    private static void None(int seed, List<string> wrong) =>
        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} verdicts differ, the first:\n{string.Join('\n', wrong.Take(20))}");

    [Fact]
    public void A_declared_bound_s_generated_check_gives_the_declaration_s_verdict_on_the_text_sent()
    {
        var seed = Seed("HARUSPEX_BOUNDS_SEED", 6189);
        None(seed, DeclaredAgreement.Differences(DeclaredBoundsAgreementTests.Numbers, DeclaredBoundsAgreementTests.Values(new Random(seed)), valibot: true));
    }

    [Fact]
    public void A_declared_integer_s_generated_check_gives_the_declaration_s_verdict_on_the_text_sent()
    {
        var seed = Seed("HARUSPEX_INTEGER_SEED", 6190);
        None(seed, DeclaredAgreement.Differences(DeclaredIntegerAgreementTests.Integers, DeclaredIntegerAgreementTests.Values(new Random(seed)), valibot: true));
    }

    [Fact]
    public void A_declared_step_s_generated_check_gives_the_declaration_s_verdict_on_the_text_sent()
    {
        var seed = Seed("HARUSPEX_STEP_SEED", 6194);
        None(seed, DeclaredAgreement.Differences(DeclaredStepAgreementTests.Declarations, DeclaredStepAgreementTests.Values(new Random(seed)), valibot: true));
    }

    [Fact]
    public void A_json_parameter_s_generated_check_refuses_exactly_what_the_json_type_changes_or_refuses()
    {
        var seed = Seed("HARUSPEX_JSON_NUMBER_SEED", 6195);
        None(seed, DeclaredAgreement.Differences(JsonTypeNumbersTests.Declarations, JsonTypeNumbersTests.Values(new Random(seed)), jsonType: true, valibot: true));
    }

    [Fact]
    public void A_json_parameter_s_inferred_json_is_checked_as_its_declared_json_is() =>
        None(6195, DeclaredAgreement.Differences([JsonTypeNumbersTests.Declarations[0]], JsonTypeNumbersTests.Values(new Random(6195)), jsonType: true, inferred: true, valibot: true));
}

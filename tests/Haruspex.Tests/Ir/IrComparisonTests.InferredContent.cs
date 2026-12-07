using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What <c>check</c> reports of a parameter's JSON inferred from the body's reads (0.49): a change to what a caller may send is a
/// change of the parameter's type at its JSON, and so is one that starts or stops inferring it. Why the use that stops it does is
/// for people, as a field's reasons are.
/// Why: docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
/// </summary>
public partial class IrComparisonTests
{
    private const string Place = "CREATE PROCEDURE shop.place_note @note nvarchar(max) AS\n";

    [Fact]
    public void A_read_that_comes_to_require_a_key_is_a_change_of_its_presence_in_the_parameter_s_json()
    {
        var lax = Infer(Place + "DECLARE @text nvarchar(40) = JSON_VALUE(@note, '$.text');\nSELECT @text AS text;");
        var strict = Infer(Place + "DECLARE @text nvarchar(40) = JSON_VALUE(@note, 'strict $.text');\nSELECT @text AS text;");

        var change = Assert.Single(IrComparison.Compare(lax, strict), c => c.Path.StartsWith("parameters", StringComparison.Ordinal));

        Assert.Equal(IrChangeKind.PresenceChanged, change.Kind);
        Assert.StartsWith("parameters[\"@note\"]<json>", change.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_whose_json_stops_being_inferred_is_a_change_and_another_use_that_stops_it_is_none()
    {
        var read = Infer(Place + "SELECT JSON_VALUE(@note, '$.text') AS text;");
        var passed = Infer(Place + "SELECT JSON_VALUE(@note, '$.text') AS text;\nEXEC shop.place_note @note;");
        var printed = Infer(Place + "SELECT JSON_VALUE(@note, '$.text') AS text;\nPRINT @note;");

        var stopped = Assert.Single(IrComparison.Compare(read, passed), c => c.Path.StartsWith("parameters", StringComparison.Ordinal));
        Assert.Equal(IrChangeKind.TypeChanged, stopped.Kind);
        Assert.Equal("no JSON inferred", stopped.After);
        Assert.DoesNotContain(IrComparison.Compare(passed, printed), c => c.Path.StartsWith("parameters", StringComparison.Ordinal));
    }
}

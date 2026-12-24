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
        var passed = Infer(Place + "SELECT JSON_VALUE(@note, '$.text') AS text;\nEXEC shop.not_built @note;");
        var printed = Infer(Place + "SELECT JSON_VALUE(@note, '$.text') AS text;\nPRINT @note;");

        var stopped = Assert.Single(IrComparison.Compare(read, passed), c => c.Path.StartsWith("parameters", StringComparison.Ordinal));
        Assert.Equal(IrChangeKind.TypeChanged, stopped.Kind);
        Assert.Equal("no JSON inferred", stopped.After);
        Assert.DoesNotContain(IrComparison.Compare(passed, printed), c => c.Path.StartsWith("parameters", StringComparison.Ordinal));
    }

    /// <summary>
    /// A strict read under an <c>IF</c> isn't certain to run, so the key may still be left out, and the IR says only that the read may require it. That is what a
    /// later <c>check --baseline</c> judges by, so it is a claim that changed: said nowhere, <c>check</c> would call the files up to date.
    /// </summary>
    [Theory]
    [InlineData("JSON_VALUE(@note, 'strict $.text')", "parameters[\"@note\"]<json>.text: a strict read that may run now requires the key", "parameters[\"@note\"]<json>.text: no strict read that may run requires the key any more")]
    [InlineData("(SELECT MAX(n) FROM OPENJSON(@note) WITH (n int 'strict $.n'))", "parameters[\"@note\"]<json>[]: a strict read that may run now fails on a null item", "parameters[\"@note\"]<json>[]: no strict read that may run fails on a null item any more")]
    public void A_strict_read_that_may_run_is_a_change_though_the_key_may_still_be_left_out(string read, string added, string removed)
    {
        static string Body(string value) => Place + $"DECLARE @text nvarchar(40);\nIF DATEPART(hour, SYSDATETIME()) > 12 SELECT @text = {value};\nSELECT @text AS text;";
        var (lax, strict) = (Infer(Body(read.Replace("strict ", "", StringComparison.Ordinal))), Infer(Body(read)));

        static List<string> Said(IrDocument was, IrDocument now) => [.. IrComparison.Compare(was, now).Select(c => $"{c.Path}: {c.Description}")];
        Assert.Contains(added, Said(lax, strict));
        Assert.Contains(removed, Said(strict, lax));
        Assert.Empty(Said(strict, strict));
    }
}

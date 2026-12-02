using Haruspex.Schemas;

namespace Haruspex.Tests.Schemas;

/// <summary>
/// What the tests ask of a document against one of haruspex's schemas: the validator the writers use (<see cref="HaruspexSchema"/>,
/// Corvus.Text.Json's, which implements the whole of draft 2020-12), so the tests and the writers agree by construction. Ajv,
/// a validator a consumer would use, checks the same documents (<see cref="AjvVerdicts"/>), so two validators written apart must
/// agree for a test to pass.
/// </summary>
internal static class SchemaErrors
{
    /// <summary>
    /// The rule <paramref name="document"/> breaks in <paramref name="schema"/>, as "where: what (the rule)", or none when it conforms.
    /// The validator gives the first it finds, which is all a test asks: whether the document passes. A check that can't finish
    /// fails the test, since it says nothing either way.
    /// </summary>
    public static List<string> Of(HaruspexSchema schema, string document) => schema.Check(document) switch
    {
        Conformant => [],
        RuleBroken broken => [$"{(broken.At.Length == 0 ? "/" : broken.At)}: {broken.Message} ({broken.Rule})"],
        CheckUnfinished unfinished => throw new Xunit.Sdk.XunitException($"The check against {schema.Path} couldn't finish: {unfinished.Why}"),
    };
}

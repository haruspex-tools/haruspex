namespace Haruspex.Schemas;

/// <summary>The document breaks a rule of the schema.</summary>
/// <param name="At">Where in the document, as a JSON pointer (<c>/source/dialect</c>); empty for the whole document.</param>
/// <param name="Rule">The rule broken, as a JSON pointer into the schema (<c>/properties/source/properties/dialect/type</c>).</param>
/// <param name="Message">What the validator says of it.</param>
public sealed record RuleBroken(string At, string Rule, string Message) : Conformance;

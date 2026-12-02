namespace Haruspex.Schemas;

/// <summary>
/// The check couldn't finish: the document isn't JSON, the schema doesn't compile, or a pattern took longer than the time allowed.
/// Refused as a document that breaks a rule is.
/// </summary>
/// <param name="Why">What stopped it.</param>
public sealed record CheckUnfinished(string Why) : Conformance;

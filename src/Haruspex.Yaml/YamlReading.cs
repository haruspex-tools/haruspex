namespace Haruspex.Yaml;

/// <summary>What reading a YAML document gives: its JSON text, or why there is none.</summary>
/// <param name="Json">The document as JSON text; null when it is refused.</param>
/// <param name="Problem">Why it is refused, with the line and column where there is one; null when it is read.</param>
public sealed record YamlReading(string? Json, string? Problem);

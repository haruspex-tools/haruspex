namespace Haruspex.Config;

/// <summary>A schema that applies to a value, and where it is.</summary>
/// <param name="Schema">The schema.</param>
/// <param name="Place">Its place: what a reference in it is read from.</param>
internal readonly record struct Applied<TPlace>(JsonObjectValue Schema, TPlace Place);

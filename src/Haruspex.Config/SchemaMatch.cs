namespace Haruspex.Config;

/// <summary>What a reference names by the address of a schema that a file read holds (<see cref="SchemaAddressBook.Find"/>).</summary>
/// <param name="Held">The schema, in the reference's own file; null where it isn't sure that the reference means it.</param>
/// <param name="Doubt">Why it isn't sure, as a message says it after the reference.</param>
/// <param name="Remedy">What to do about that.</param>
internal sealed record SchemaMatch(SchemaHome? Held, string Doubt, string Remedy);
